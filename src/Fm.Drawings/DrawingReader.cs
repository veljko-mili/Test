using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;

namespace Fm.Drawings;

/// <summary>Reads the model-space line work of a DWG or DXF file (lines, polylines, arcs, circles, ellipses, splines and blocks).</summary>
public static class DrawingReader
{
    private const int MaxBlockDepth = 10;
    private const int ArcPrecision = 48;

    public static Drawing2D Read(string path)
    {
        var doc = Path.GetExtension(path).Equals(".dxf", StringComparison.OrdinalIgnoreCase)
            ? DxfReader.Read(path)
            : DwgReader.Read(path);
        return Convert(doc);
    }

    public static Drawing2D Convert(CadDocument doc)
    {
        var ctx = new Context();
        foreach (var e in doc.Entities) ctx.Add(e, null, null, 0);

        var (mpu, unitName) = Units(doc.Header.InsUnits);
        var drawing = new Drawing2D
        {
            Layers = ctx.Layers,
            Lines = ctx.Lines,
            MetersPerUnit = mpu,
            UnitsName = unitName,
        };
        drawing.ComputeBounds();
        // Detail finer than 1/10000 of the plan is invisible even when zoomed in on a room.
        drawing.Simplify(Math.Max(drawing.Width, drawing.Height) / 10000);
        drawing.ComputeBounds();
        return drawing;
    }

    public static (double MetersPerUnit, string Name) Units(UnitsType u) => u switch
    {
        UnitsType.Millimeters => (0.001, "mm"),
        UnitsType.Centimeters => (0.01, "cm"),
        UnitsType.Decimeters => (0.1, "dm"),
        UnitsType.Meters => (1, "m"),
        UnitsType.Kilometers => (1000, "km"),
        UnitsType.Inches => (0.0254, "in"),
        UnitsType.Feet => (0.3048, "ft"),
        _ => (0, ""),
    };

    private sealed class Context
    {
        public readonly List<DrawingLayer> Layers = new();
        public readonly List<Polyline2> Lines = new();
        private readonly Dictionary<string, int> _layerIndex = new(StringComparer.OrdinalIgnoreCase);

        private int LayerIndex(Layer layer)
        {
            if (_layerIndex.TryGetValue(layer.Name, out var i)) return i;
            var (r, g, b) = Rgb(layer.Color);
            Layers.Add(new DrawingLayer(layer.Name, r, g, b, layer.IsOn && !layer.Flags.HasFlag(LayerFlags.Frozen)));
            return _layerIndex[layer.Name] = Layers.Count - 1;
        }

        /// <param name="parentLayer">Layer of the block reference (entities on layer 0 inside a block take it).</param>
        /// <param name="parentColor">Colour of the block reference (for ByBlock colours).</param>
        public void Add(Entity e, Layer? parentLayer, Color? parentColor, int depth)
        {
            if (e.IsInvisible) return;
            var layer = parentLayer is not null && (e.Layer is null || e.Layer.Name == "0") ? parentLayer : e.Layer ?? parentLayer;
            if (layer is null) return;
            var color = e.Color.IsByBlock ? parentColor ?? layer.Color : e.Color.IsByLayer ? layer.Color : e.Color;

            try
            {
                switch (e)
                {
                    case Insert ins when depth < MaxBlockDepth:
                        foreach (var child in ins.Explode()) Add(child, layer, color, depth + 1);
                        break;
                    case Line l:
                        Emit(layer, color, new[] { l.StartPoint.X, l.StartPoint.Y, l.EndPoint.X, l.EndPoint.Y });
                        break;
                    case LwPolyline lw:
                        Emit(layer, color, Bulged(lw.Vertices.Select(v => (v.Location.X, v.Location.Y, v.Bulge)).ToList(), lw.IsClosed));
                        break;
                    case IPolyline pl:
                        Emit(layer, color, Bulged(pl.Vertices.Select(v => Xy(v)).ToList(), pl.IsClosed));
                        break;
                    case Arc a:
                        Emit(layer, color, Flat(a.PolygonalVertexes(ArcPrecision)));
                        break;
                    case Circle c:
                        Emit(layer, color, Circle(c.Center.X, c.Center.Y, c.Radius));
                        break;
                    case Ellipse el:
                        Emit(layer, color, Flat(el.PolygonalVertexes(ArcPrecision)));
                        break;
                    case Spline sp when sp.TryPolygonalVertexes(64, out var pts):
                        Emit(layer, color, Flat(pts));
                        break;
                }
            }
            catch (Exception)
            {
                // A broken entity is skipped; the rest of the drawing is still shown.
            }
        }

        private static (double X, double Y, double Bulge) Xy(IVertex v)
        {
            var c = v.Location;
            return (c[0], c.Dimension > 1 ? c[1] : 0, v.Bulge);
        }

        private void Emit(Layer layer, Color color, double[] points)
        {
            if (points.Length < 4 || points.Any(d => double.IsNaN(d) || double.IsInfinity(d))) return;
            var (r, g, b) = Rgb(color);
            Lines.Add(new Polyline2 { Layer = LayerIndex(layer), R = r, G = g, B = b, Points = points });
        }
    }

    private static (byte, byte, byte) Rgb(Color c)
    {
        if (c.IsByLayer || c.IsByBlock) return (0, 0, 0);
        var rgb = c.GetRgb();
        return (rgb[0], rgb[1], rgb[2]);
    }

    private static double[] Flat(IEnumerable<XYZ> pts) => pts.SelectMany(p => new[] { p.X, p.Y }).ToArray();

    private static double[] Circle(double cx, double cy, double r)
    {
        var pts = new double[(ArcPrecision + 1) * 2];
        for (int i = 0; i <= ArcPrecision; i++)
        {
            var a = 2 * Math.PI * i / ArcPrecision;
            pts[i * 2] = cx + r * Math.Cos(a);
            pts[i * 2 + 1] = cy + r * Math.Sin(a);
        }
        return pts;
    }

    /// <summary>Polyline vertices with bulges (arc segments) to straight segments.</summary>
    public static double[] Bulged(IReadOnlyList<(double X, double Y, double Bulge)> v, bool closed)
    {
        var pts = new List<double>();
        int n = v.Count;
        if (n == 0) return Array.Empty<double>();
        int segs = closed ? n : n - 1;
        pts.Add(v[0].X); pts.Add(v[0].Y);
        for (int i = 0; i < segs; i++)
        {
            var a = v[i];
            var b = v[(i + 1) % n];
            if (Math.Abs(a.Bulge) > 1e-9)
            {
                // Bulge = tan(angle/4); the arc goes from a to b.
                double theta = 4 * Math.Atan(a.Bulge);
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double chord = Math.Sqrt(dx * dx + dy * dy);
                if (chord > 1e-12)
                {
                    double radius = chord / (2 * Math.Sin(Math.Abs(theta) / 2));
                    double mx = (a.X + b.X) / 2, my = (a.Y + b.Y) / 2;
                    double h = radius * Math.Cos(theta / 2); // distance from the chord middle to the centre
                    double nx = -dy / chord, ny = dx / chord;
                    double sign = Math.Sign(a.Bulge);
                    double cx = mx + sign * h * nx, cy = my + sign * h * ny;
                    double start = Math.Atan2(a.Y - cy, a.X - cx);
                    int steps = Math.Max(2, (int)Math.Ceiling(Math.Abs(theta) / (2 * Math.PI) * ArcPrecision));
                    for (int s = 1; s < steps; s++)
                    {
                        double ang = start + theta * s / steps;
                        pts.Add(cx + radius * Math.Cos(ang));
                        pts.Add(cy + radius * Math.Sin(ang));
                    }
                }
            }
            pts.Add(b.X); pts.Add(b.Y);
        }
        return pts.ToArray();
    }
}
