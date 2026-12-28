namespace Fm.Drawings;

/// <summary>A layer of a CAD drawing.</summary>
public sealed record DrawingLayer(string Name, byte R, byte G, byte B, bool IsOn);

/// <summary>A connected chain of straight segments on one layer, in drawing units.</summary>
public sealed class Polyline2
{
    public required int Layer { get; init; }
    public required byte R { get; init; }
    public required byte G { get; init; }
    public required byte B { get; init; }
    /// <summary>x0, y0, x1, y1, …</summary>
    public required double[] Points { get; init; }
    public int PointCount => Points.Length / 2;
}

/// <summary>A plan that is a picture (a PDF page): pixels as blue, green, red, alpha, from the top row down.</summary>
public sealed record PlanImage(int Width, int Height, byte[] Bgra);

/// <summary>The 2D line work of a DWG/DXF floor plan (text and hatches are not included), or the picture of a PDF page.</summary>
public sealed class Drawing2D
{
    public required IReadOnlyList<DrawingLayer> Layers { get; init; }
    public required IReadOnlyList<Polyline2> Lines { get; set; }
    /// <summary>Metres per drawing unit, from the drawing header (0 if the drawing has no units).</summary>
    public double MetersPerUnit { get; init; }
    public string UnitsName { get; init; } = "";
    /// <summary>The picture of a PDF page; it fills the bounds (null for a CAD drawing).</summary>
    public PlanImage? Image { get; init; }

    public double MinX { get; private set; }
    public double MinY { get; private set; }
    public double MaxX { get; private set; }
    public double MaxY { get; private set; }
    public double Width => MaxX - MinX;
    public double Height => MaxY - MinY;
    public bool IsEmpty => Lines.Count == 0 && Image is null;

    /// <summary>A PDF page: the paper size in millimetres, and its picture.</summary>
    public static Drawing2D FromImage(PlanImage image, double width, double height) => new()
    {
        Layers = Array.Empty<DrawingLayer>(),
        Lines = Array.Empty<Polyline2>(),
        Image = image,
        MaxX = width,
        MaxY = height,
    };

    /// <summary>Computes the bounds, ignoring far-away stray points (e.g. a forgotten object 10 km away).</summary>
    public void ComputeBounds()
    {
        var xs = new List<double>();
        var ys = new List<double>();
        foreach (var l in Lines)
            for (int i = 0; i < l.Points.Length; i += 2) { xs.Add(l.Points[i]); ys.Add(l.Points[i + 1]); }
        if (xs.Count == 0) return;
        xs.Sort(); ys.Sort();
        // Use the 0.5–99.5 % range, then widen to all points that are not far outside it.
        double Q(List<double> v, double q) => v[(int)Math.Clamp(Math.Round(q * (v.Count - 1)), 0, v.Count - 1)];
        double lx = Q(xs, 0.005), hx = Q(xs, 0.995), ly = Q(ys, 0.005), hy = Q(ys, 0.995);
        double mx = Math.Max(hx - lx, 1e-9), my = Math.Max(hy - ly, 1e-9);
        MinX = xs.Where(x => x >= lx - mx).Min();
        MaxX = xs.Where(x => x <= hx + mx).Max();
        MinY = ys.Where(y => y >= ly - my).Min();
        MaxY = ys.Where(y => y <= hy + my).Max();
    }

    /// <summary>Number of points before <see cref="Simplify"/> (for diagnostics).</summary>
    public int RawPointCount { get; private set; }
    public int PointCount => Lines.Sum(l => l.PointCount);

    /// <summary>
    /// Removes points that change the shape by less than the tolerance (Douglas–Peucker) and drops lines smaller
    /// than it. Arcs and circles keep only as many segments as their size needs.
    /// </summary>
    public void Simplify(double tolerance)
    {
        RawPointCount = PointCount;
        if (tolerance <= 0) return;
        var result = new List<Polyline2>(Lines.Count);
        foreach (var l in Lines)
        {
            var p = l.Points;
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            for (int i = 0; i < p.Length; i += 2)
            {
                minX = Math.Min(minX, p[i]); maxX = Math.Max(maxX, p[i]);
                minY = Math.Min(minY, p[i + 1]); maxY = Math.Max(maxY, p[i + 1]);
            }
            if (maxX - minX < tolerance && maxY - minY < tolerance) continue; // a dot at this scale
            var pts = p.Length <= 4 ? p : Reduce(p, tolerance);
            result.Add(pts == p ? l : new Polyline2 { Layer = l.Layer, R = l.R, G = l.G, B = l.B, Points = pts });
        }
        Lines = result;
    }

    private static double[] Reduce(double[] p, double tol)
    {
        int n = p.Length / 2;
        var keep = new bool[n];
        keep[0] = keep[n - 1] = true;
        var stack = new Stack<(int, int)>();
        stack.Push((0, n - 1));
        double tol2 = tol * tol;
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            if (b <= a + 1) continue;
            double ax = p[2 * a], ay = p[2 * a + 1], bx = p[2 * b], by = p[2 * b + 1];
            double dx = bx - ax, dy = by - ay, len2 = dx * dx + dy * dy;
            int far = -1;
            double farD = tol2;
            for (int i = a + 1; i < b; i++)
            {
                double px = p[2 * i] - ax, py = p[2 * i + 1] - ay, d2;
                if (len2 < 1e-24) d2 = px * px + py * py; // closed loop: distance to the start point
                else
                {
                    double cross = px * dy - py * dx;
                    d2 = cross * cross / len2;
                }
                if (d2 > farD) { farD = d2; far = i; }
            }
            if (far < 0) continue;
            keep[far] = true;
            stack.Push((a, far));
            stack.Push((far, b));
        }
        int count = keep.Count(k => k);
        if (count == n) return p;
        var r = new double[count * 2];
        int j = 0;
        for (int i = 0; i < n; i++)
            if (keep[i]) { r[j++] = p[2 * i]; r[j++] = p[2 * i + 1]; }
        return r;
    }

    /// <summary>All vertices (for snapping).</summary>
    public IEnumerable<(double X, double Y)> Vertices()
    {
        foreach (var l in Lines)
            for (int i = 0; i < l.Points.Length; i += 2) yield return (l.Points[i], l.Points[i + 1]);
    }
}

/// <summary>Finds the nearest drawing vertex to a point quickly (grid of buckets).</summary>
public sealed class SnapIndex
{
    private readonly double _cell;
    private readonly Dictionary<(long, long), List<(double X, double Y)>> _cells = new();

    public SnapIndex(IEnumerable<(double X, double Y)> points, double cellSize)
    {
        _cell = Math.Max(cellSize, 1e-9);
        foreach (var p in points)
        {
            var k = Key(p.X, p.Y);
            if (!_cells.TryGetValue(k, out var list)) _cells[k] = list = new();
            list.Add(p);
        }
    }

    private (long, long) Key(double x, double y) => ((long)Math.Floor(x / _cell), (long)Math.Floor(y / _cell));

    /// <summary>The nearest vertex within <paramref name="radius"/>, or null.</summary>
    public (double X, double Y)? Nearest(double x, double y, double radius)
    {
        int r = (int)Math.Ceiling(radius / _cell);
        var (cx, cy) = Key(x, y);
        (double X, double Y)? best = null;
        double bestD = radius * radius;
        for (long i = cx - r; i <= cx + r; i++)
            for (long j = cy - r; j <= cy + r; j++)
            {
                if (!_cells.TryGetValue((i, j), out var list)) continue;
                foreach (var p in list)
                {
                    var d = (p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y);
                    if (d <= bestD) { bestD = d; best = p; }
                }
            }
        return best;
    }
}
