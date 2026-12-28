using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Fm.Drawings;
using Fm.Ifc;

namespace Fm.App.Views;

internal enum PlanKind { Wall, Opening, Other }

/// <summary>An element on the floor plan: cut at the height of the plan, or lying below it.</summary>
internal sealed record PlanElement(ElementInfo Element, PlanKind Kind, PlanShape Shape);

internal sealed record PlanRoom(ElementInfo Element, PlanShape Shape, double Area, Point LabelAt)
{
    /// <summary>Its name, or else its number.</summary>
    public string Title => Element.RoomTitle;
    /// <summary>"Kitchen 101", as it is written in a work order.</summary>
    public string Label => Element.RoomLabel;
    /// <summary>"101 · 26 m²"; only the area when the title is the number.</summary>
    public string Below => (Element.RoomNumber is { } n && n != Title ? n + " · " : "") + $"{Area:0.#} m²";
}

/// <summary>
/// The floor plan of a level, made from the 3D model: what is cut at the height of the plan (walls dark, doors and
/// windows light), the lines of what is lower (furniture, stairs, sanitary equipment) and the rooms.
/// Coordinates are those of the 3D view (metres). Made on a background thread; everything in it is frozen.
/// </summary>
internal sealed class PlanData
{
    public required string Level { get; init; }
    /// <summary>Height of the floor in the 3D view.</summary>
    public required double Floor { get; init; }
    public required IReadOnlyList<PlanElement> Elements { get; init; }
    public required IReadOnlyList<PlanRoom> Rooms { get; init; }
    public required IReadOnlyList<PlanElement> Lower { get; init; }
    public required Rect Bounds { get; init; }

    public required Geometry Walls { get; init; }
    public required Geometry Openings { get; init; }
    public required Geometry Others { get; init; }
    public required Geometry LowerLines { get; init; }
    public required Geometry RoomFill { get; init; }

    private const int MaxLowerPoints = 160_000;

    public static PlanData Build(string level, double floor, double cut, IReadOnlyList<(ElementInfo Element, MeshGeometry3D Mesh, Rect3D Box)> parts)
    {
        // A little beside the round number: a face exactly at the height would be neither above nor below
        double z = floor + cut + 0.00037;
        var elements = new List<PlanElement>();
        var rooms = new List<PlanRoom>();
        var lower = new List<PlanElement>();
        int lowerPoints = 0;
        foreach (var g in parts.GroupBy(p => p.Element.Label))
        {
            var el = g.First().Element;
            if (el.IfcType is "IFCSITE" or "IFCGRID") continue;
            var cuts = new List<double>();
            foreach (var (_, mesh, box) in g)
                if (box.Z < z && box.Z + box.SizeZ > z) Slice(mesh, z, cuts);
            if (cuts.Count > 0)
            {
                var shape = PlanShape.FromSegments(cuts);
                if (!shape.IsEmpty)
                {
                    if (el.IfcType == "IFCSPACE")
                    {
                        var (x, y) = shape.LabelPoint();
                        rooms.Add(new PlanRoom(el, shape, shape.Area, new Point(x, y)));
                    }
                    else elements.Add(new PlanElement(el, KindOf(el.IfcType), shape));
                }
            }
            if (!DrawnBelow(el.IfcType) || lowerPoints > MaxLowerPoints) continue;
            var lines = new List<double[]>();
            foreach (var (_, mesh, box) in g)
            {
                if (box.Z < floor - 0.3 || box.Z > z || mesh.TriangleIndices.Count > 60_000) continue;
                var edges = EdgeFinder.Find(mesh);
                for (int i = 0; i + 1 < edges.Length; i += 2)
                {
                    var (a, b) = (edges[i], edges[i + 1]);
                    if (a.Z > z || b.Z > z || (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) < 1e-6) continue; // above, or upright
                    lines.Add(new[] { a.X, a.Y, b.X, b.Y });
                }
            }
            if (lines.Count == 0) continue;
            lowerPoints += lines.Count * 2;
            lower.Add(new PlanElement(el, PlanKind.Other, new PlanShape(Array.Empty<double[]>(), lines)));
        }

        var bounds = Rect.Empty;
        // The building decides the size of the picture, not what stands around it
        foreach (var s in elements.Where(e => e.Kind != PlanKind.Other).Select(e => e.Shape).Concat(rooms.Select(r => r.Shape))) bounds.Union(BoundsOf(s));
        if (bounds.IsEmpty) foreach (var e in elements.Concat(lower)) bounds.Union(BoundsOf(e.Shape));
        return new PlanData
        {
            Level = level, Floor = floor, Elements = elements, Rooms = rooms, Lower = lower,
            Bounds = bounds.IsEmpty ? new Rect(-5, -5, 10, 10) : bounds,
            Walls = ToGeometry(elements.Where(e => e.Kind == PlanKind.Wall).Select(e => e.Shape)),
            Openings = ToGeometry(elements.Where(e => e.Kind == PlanKind.Opening).Select(e => e.Shape)),
            Others = ToGeometry(elements.Where(e => e.Kind == PlanKind.Other).Select(e => e.Shape)),
            LowerLines = ToGeometry(lower.Select(e => e.Shape)),
            RoomFill = ToGeometry(rooms.Select(r => r.Shape)),
        };
    }

    private static void Slice(MeshGeometry3D mesh, double z, List<double> into)
    {
        var pos = mesh.Positions;
        PlanShape.Slice(i => { var p = pos[i]; return (p.X, p.Y, p.Z); }, mesh.TriangleIndices, z, into);
    }

    private static PlanKind KindOf(string type) => type switch
    {
        "IFCDOOR" or "IFCWINDOW" or "IFCPLATE" or "IFCCURTAINWALL" or "IFCMEMBER" or "IFCDOORSTANDARDCASE" or "IFCWINDOWSTANDARDCASE" => PlanKind.Opening,
        "IFCCOLUMN" or "IFCCOLUMNSTANDARDCASE" => PlanKind.Wall,
        _ => type.StartsWith("IFCWALL", StringComparison.Ordinal) ? PlanKind.Wall : PlanKind.Other,
    };

    /// <summary>Things that stand on the floor and are worth seeing from above.</summary>
    private static bool DrawnBelow(string type) =>
        !type.StartsWith("IFCWALL", StringComparison.Ordinal) && !type.StartsWith("IFCSLAB", StringComparison.Ordinal)
        && !type.StartsWith("IFCBEAM", StringComparison.Ordinal) && !type.StartsWith("IFCDOOR", StringComparison.Ordinal)
        && !type.StartsWith("IFCWINDOW", StringComparison.Ordinal)
        && type is not ("IFCSPACE" or "IFCCOVERING" or "IFCROOF" or "IFCFOOTING" or "IFCPILE" or "IFCPLATE" or "IFCMEMBER" or "IFCCOLUMN");

    public static Rect BoundsOf(PlanShape s) => s.IsEmpty ? Rect.Empty : new Rect(s.MinX, s.MinY, s.MaxX - s.MinX, s.MaxY - s.MinY);

    public static Geometry ToGeometry(IEnumerable<PlanShape> shapes)
    {
        var g = new StreamGeometry { FillRule = FillRule.Nonzero }; // walls that overlap stay filled
        using (var c = g.Open())
            foreach (var s in shapes)
            {
                foreach (var l in s.Oriented()) Figure(c, l, closed: true);
                foreach (var l in s.Open) Figure(c, l, closed: false);
            }
        g.Freeze();
        return g;
    }

    private static void Figure(StreamGeometryContext c, double[] l, bool closed)
    {
        c.BeginFigure(new Point(l[0], l[1]), closed, closed);
        for (int i = 2; i + 1 < l.Length; i += 2) c.LineTo(new Point(l[i], l[i + 1]), true, false);
    }

    // ---------- What is at a place ----------

    public PlanRoom? RoomAt(Point p, double near = 0.6)
    {
        if (Rooms.FirstOrDefault(r => r.Shape.Contains(p.X, p.Y)) is { } inside) return inside;
        var best = Rooms.Select(r => (Room: r, D: r.Shape.Distance(p.X, p.Y))).OrderBy(x => x.D).FirstOrDefault();
        return best.Room is not null && best.D <= near ? best.Room : null;
    }

    /// <summary>The element at a place: a door or window before the wall it is in, then what stands on the floor.</summary>
    /// <param name="near">How far beside a thin element still counts (metres).</param>
    public PlanElement? ElementAt(Point p, double near)
    {
        static int Rank(PlanElement e) => e.Kind switch { PlanKind.Opening => 0, PlanKind.Other => 1, _ => 2 };
        var hit = Elements.Where(e => e.Shape.Contains(p.X, p.Y)).OrderBy(Rank).FirstOrDefault();
        if (hit is { Kind: PlanKind.Opening }) return hit;
        // A window is thin: a click beside it (in the opening of the wall) means the window
        var opening = Nearest(Elements.Where(e => e.Kind == PlanKind.Opening), Math.Max(near, 0.12));
        if (hit is not null) return hit;
        if (opening is not null) return opening;
        var low = Lower.Where(e => InBox(e, p, 0)).OrderBy(e => (e.Shape.MaxX - e.Shape.MinX) * (e.Shape.MaxY - e.Shape.MinY))
            .FirstOrDefault(e => (e.Shape.MaxX - e.Shape.MinX) * (e.Shape.MaxY - e.Shape.MinY) < 12);
        return low ?? Nearest(Elements, near);

        PlanElement? Nearest(IEnumerable<PlanElement> list, double limit) => list.Where(e => InBox(e, p, limit))
            .Select(e => (E: e, D: e.Shape.Distance(p.X, p.Y))).Where(x => x.D <= limit).OrderBy(x => x.D).Select(x => x.E).FirstOrDefault();
    }

    private static bool InBox(PlanElement e, Point p, double pad) =>
        p.X >= e.Shape.MinX - pad && p.X <= e.Shape.MaxX + pad && p.Y >= e.Shape.MinY - pad && p.Y <= e.Shape.MaxY + pad;
}
