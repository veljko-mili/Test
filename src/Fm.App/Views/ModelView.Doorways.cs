using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media.Media3D;

namespace Fm.App.Views;

/// <summary>
/// The room a door takes in the walls around it, seen from above: a rectangle turned like the door, a bit deeper than
/// the door to both sides. While walking, nothing inside it stops you: not the leaf, the frame or a glass panel, and
/// not the wall itself when the model has no opening there.
/// </summary>
internal sealed record Doorway(Point Center, Vector Along, double HalfWidth, double HalfDepth, double Bottom, double Top)
{
    /// <summary>How far to each side of the door the walls are open (thick walls, linings, facade layers).</summary>
    private const double Reach = 0.45;

    // "Door" in the languages of the models; not as the end of another word (Outdoor, Indoor)
    private static readonly Regex DoorName = new(@"(?<!\p{L})(doors?|vrata|врата|t[üu]e?ren?|portes?|porta|puerta|deur)(?!\p{L})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Exported as something else than a door (in-place families, curtain wall panels…): the name tells
    private static readonly HashSet<string> NamedDoorTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "IFCBUILDINGELEMENTPROXY", "IFCPLATE", "IFCPLATESTANDARDCASE", "IFCMEMBER", "IFCMEMBERSTANDARDCASE", "IFCCURTAINWALL",
        "IFCFURNISHINGELEMENT", "IFCELEMENTASSEMBLY", "IFCBUILDINGELEMENTPART", "IFCDISCRETEACCESSORY", "IFCTRANSPORTELEMENT",
    };

    public static bool IsDoor(string ifcType, string? name) =>
        ifcType.StartsWith("IFCDOOR", StringComparison.OrdinalIgnoreCase)
        || NamedDoorTypes.Contains(ifcType) && name is not null && DoorName.IsMatch(name);

    /// <summary>From the corners of the door's shape; null when it is not big enough to go through (e.g. a handle).</summary>
    public static Doorway? From(IReadOnlyCollection<Point3D> points)
    {
        if (points.Count < 3) return null;
        // The direction of the door in plan: where its points spread most
        double mx = points.Average(p => p.X), my = points.Average(p => p.Y), xx = 0, yy = 0, xy = 0;
        foreach (var p in points)
        {
            double x = p.X - mx, y = p.Y - my;
            xx += x * x; yy += y * y; xy += x * y;
        }
        var angle = 0.5 * Math.Atan2(2 * xy, xx - yy);
        var along = new Vector(Math.Cos(angle), Math.Sin(angle));
        var across = new Vector(-along.Y, along.X);
        double a0 = double.MaxValue, a1 = double.MinValue, c0 = double.MaxValue, c1 = double.MinValue, z0 = double.MaxValue, z1 = double.MinValue;
        foreach (var p in points)
        {
            var v = new Vector(p.X, p.Y);
            double a = v * along, c = v * across;
            a0 = Math.Min(a0, a); a1 = Math.Max(a1, a);
            c0 = Math.Min(c0, c); c1 = Math.Max(c1, c);
            z0 = Math.Min(z0, p.Z); z1 = Math.Max(z1, p.Z);
        }
        if (a1 - a0 < 0.4 || z1 - z0 < 1.2) return null;
        var center = (Point)(along * ((a0 + a1) / 2) + across * ((c0 + c1) / 2));
        return new Doorway(center, along, (a1 - a0) / 2 + 0.05, (c1 - c0) / 2 + Reach, z0, z1);
    }

    public bool Contains(double x, double y)
    {
        var v = new Point(x, y) - Center;
        return Math.Abs(v * Along) <= HalfWidth && Math.Abs(v.X * -Along.Y + v.Y * Along.X) <= HalfDepth;
    }

    /// <summary>Also a little above and below the door: your head and knees go through too.</summary>
    public bool Contains(Point3D p) => p.Z >= Bottom - 0.5 && p.Z <= Top + 0.3 && Contains(p.X, p.Y);
}

public partial class ModelView
{
    private List<Doorway>? _doorways;

    private List<Doorway> Doorways()
    {
        if (_doorways is not null) return _doorways;
        _doorways = new();
        if (_model is null) return _doorways;
        foreach (var (label, parts) in _parts)
        {
            if (!_model.Elements.TryGetValue(label, out var el) || !Doorway.IsDoor(el.IfcType, el.Name)) continue;
            var points = parts.Select(p => p.Item1.Geometry).OfType<MeshGeometry3D>().SelectMany(m => m.Positions).ToList();
            if (Doorway.From(points) is { } d) _doorways.Add(d);
        }
        return _doorways;
    }

    // For tests
    internal IReadOnlyList<Doorway> DoorwaysForTests => Doorways();

    /// <summary>The nearest thing that stops a person along a ray; what is in a doorway does not.</summary>
    private ModelHit? PickBlocking(Point3D from, Vector3D dir, double distance)
    {
        double gone = 0;
        for (int i = 0; i < 64 && gone < distance; i++)
        {
            if (Pick(from + dir * gone, dir, distance - gone, IsPassable) is not { } hit) return null;
            var total = gone + hit.Distance;
            if (!Doorways().Any(d => d.Contains(hit.Point))) return hit with { Distance = total };
            gone = total + 1e-3; // look on behind it
        }
        return null;
    }

    /// <summary>The bottom of the door you stand in, when you can step on it from this height.</summary>
    private double? DoorSill(double feet)
    {
        double? best = null;
        foreach (var d in Doorways())
            if (d.Bottom <= feet + MaxStep && d.Bottom > feet - MaxStep && d.Contains(_eye.X, _eye.Y) && (best is null || d.Bottom > best))
                best = d.Bottom;
        return best;
    }
}
