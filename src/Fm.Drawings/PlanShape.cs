namespace Fm.Drawings;

/// <summary>
/// The cut of an element with a horizontal plane, seen from above: closed outlines (holes included), in metres.
/// Used for the floor plan that is made from the model.
/// </summary>
public sealed class PlanShape
{
    /// <summary>x0, y0, x1, y1, … of each closed outline.</summary>
    public IReadOnlyList<double[]> Loops { get; }
    /// <summary>Lines that do not close (a surface without thickness).</summary>
    public IReadOnlyList<double[]> Open { get; }
    public double MinX { get; } = double.MaxValue;
    public double MinY { get; } = double.MaxValue;
    public double MaxX { get; } = double.MinValue;
    public double MaxY { get; } = double.MinValue;
    public bool IsEmpty => Loops.Count == 0 && Open.Count == 0;

    public PlanShape(IReadOnlyList<double[]> loops, IReadOnlyList<double[]>? open = null)
    {
        Loops = loops;
        Open = open ?? Array.Empty<double[]>();
        foreach (var l in Loops.Concat(Open))
            for (int i = 0; i + 1 < l.Length; i += 2)
            {
                MinX = Math.Min(MinX, l[i]); MaxX = Math.Max(MaxX, l[i]);
                MinY = Math.Min(MinY, l[i + 1]); MaxY = Math.Max(MaxY, l[i + 1]);
            }
    }

    /// <summary>
    /// Adds where the triangles of a mesh cross the height <paramref name="z"/> (pairs of points: x0, y0, x1, y1).
    /// </summary>
    public static void Slice(Func<int, (double X, double Y, double Z)> vertex, IList<int> triangles, double z, List<double> into)
    {
        for (int t = 0; t + 2 < triangles.Count; t += 3)
        {
            var a = vertex(triangles[t]);
            var b = vertex(triangles[t + 1]);
            var c = vertex(triangles[t + 2]);
            bool ua = a.Z > z, ub = b.Z > z, uc = c.Z > z;
            if (ua == ub && ub == uc) continue;
            // The corner that is alone on its side: the cut crosses its two edges
            var (p, q, r) = ub == uc ? (a, b, c) : ua == uc ? (b, a, c) : (c, a, b);
            var (x0, y0) = Cross(p, q, z);
            var (x1, y1) = Cross(p, r, z);
            into.Add(x0); into.Add(y0); into.Add(x1); into.Add(y1);
        }
    }

    /// <summary>The same result from both triangles of an edge (the edge is always taken from its lower end).</summary>
    private static (double X, double Y) Cross((double X, double Y, double Z) a, (double X, double Y, double Z) b, double z)
    {
        if (a.Z > b.Z) (a, b) = (b, a);
        var f = (z - a.Z) / (b.Z - a.Z);
        return (a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);
    }

    /// <summary>Joins the pieces of <see cref="Slice"/> into outlines; points nearer than 1 mm are the same point.</summary>
    public static PlanShape FromSegments(IReadOnlyList<double> s)
    {
        const double cell = 0.001;
        var ids = new Dictionary<(long, long), int>();
        var pts = new List<(double X, double Y)>();
        int Id(double x, double y)
        {
            long kx = (long)Math.Floor(x / cell), ky = (long)Math.Floor(y / cell);
            for (long i = kx - 1; i <= kx + 1; i++)
                for (long j = ky - 1; j <= ky + 1; j++)
                    if (ids.TryGetValue((i, j), out var near) && Math.Abs(pts[near].X - x) < cell && Math.Abs(pts[near].Y - y) < cell) return near;
            ids[(kx, ky)] = pts.Count;
            pts.Add((x, y));
            return pts.Count - 1;
        }

        // Pieces that are there twice (two faces lying on each other) cancel out
        var edges = new HashSet<(int, int)>();
        for (int i = 0; i + 3 < s.Count; i += 4)
        {
            int a = Id(s[i], s[i + 1]), b = Id(s[i + 2], s[i + 3]);
            if (a == b) continue;
            var e = a < b ? (a, b) : (b, a);
            if (!edges.Add(e)) edges.Remove(e);
        }
        var next = new Dictionary<int, List<int>>();
        void Link(int a, int b)
        {
            if (!next.TryGetValue(a, out var l)) next[a] = l = new List<int>(2);
            l.Add(b);
        }
        foreach (var (a, b) in edges) { Link(a, b); Link(b, a); }

        var loops = new List<double[]>();
        var open = new List<double[]>();
        // Ends first (points with one piece), so an open line is followed from its end
        foreach (var start in next.Keys.OrderBy(k => next[k].Count % 2 == 1 ? 0 : 1).ToList())
            while (next[start].Count > 0)
            {
                var line = new List<int> { start };
                int at = start;
                while (next[at].Count > 0)
                {
                    int to = next[at][^1];
                    next[at].RemoveAt(next[at].Count - 1);
                    next[to].Remove(at);
                    line.Add(to);
                    at = to;
                    if (at == start) break;
                }
                bool closed = at == start && line.Count > 3;
                if (closed) line.RemoveAt(line.Count - 1);
                var xy = Straighten(line.Select(i => pts[i]).ToList(), closed);
                if (closed) { if (xy.Length >= 6) loops.Add(xy); }
                else if (xy.Length >= 4) open.Add(xy);
            }
        return new PlanShape(loops, open);
    }

    /// <summary>Leaves out points in the middle of a straight line (a face is cut once per triangle).</summary>
    private static double[] Straighten(List<(double X, double Y)> p, bool closed)
    {
        var keep = new List<double>();
        for (int i = 0; i < p.Count; i++)
        {
            if (closed || (i > 0 && i < p.Count - 1))
            {
                // The last kept point, so a long row of tiny steps of a curve is not flattened
                var a = keep.Count >= 2 ? (X: keep[^2], Y: keep[^1]) : p[(i + p.Count - 1) % p.Count];
                var b = p[i];
                var c = p[(i + 1) % p.Count];
                double ux = c.X - a.X, uy = c.Y - a.Y, len = Math.Sqrt(ux * ux + uy * uy);
                if (len > 1e-9 && Math.Abs((b.X - a.X) * uy - (b.Y - a.Y) * ux) / len < 0.0005
                    && (b.X - a.X) * ux + (b.Y - a.Y) * uy > 0 && (c.X - b.X) * ux + (c.Y - b.Y) * uy > 0) continue;
            }
            keep.Add(p[i].X);
            keep.Add(p[i].Y);
        }
        return keep.ToArray();
    }

    /// <summary>Inside the outlines (a hole is outside).</summary>
    public bool Contains(double x, double y)
    {
        if (x < MinX || x > MaxX || y < MinY || y > MaxY) return false;
        bool inside = false;
        foreach (var l in Loops)
            for (int i = 0, j = l.Length - 2; i < l.Length; j = i, i += 2)
                if (l[i + 1] > y != l[j + 1] > y && x < (l[j] - l[i]) * (y - l[i + 1]) / (l[j + 1] - l[i + 1]) + l[i])
                    inside = !inside;
        return inside;
    }

    /// <summary>Distance to the nearest outline.</summary>
    public double Distance(double x, double y)
    {
        double best = double.MaxValue;
        foreach (var l in Loops)
            for (int i = 0, j = l.Length - 2; i < l.Length; j = i, i += 2) best = Math.Min(best, ToSegment(x, y, l[j], l[j + 1], l[i], l[i + 1]));
        foreach (var l in Open)
            for (int i = 2; i < l.Length; i += 2) best = Math.Min(best, ToSegment(x, y, l[i - 2], l[i - 1], l[i], l[i + 1]));
        return best;
    }

    public static double ToSegment(double x, double y, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay, len = dx * dx + dy * dy;
        var t = len < 1e-18 ? 0 : Math.Clamp(((x - ax) * dx + (y - ay) * dy) / len, 0, 1);
        double ex = x - ax - t * dx, ey = y - ay - t * dy;
        return Math.Sqrt(ex * ex + ey * ey);
    }

    private static double Signed(double[] l)
    {
        double a = 0;
        for (int i = 0, j = l.Length - 2; i < l.Length; j = i, i += 2) a += l[j] * l[i + 1] - l[i] * l[j + 1];
        return a / 2;
    }

    /// <summary>The outlines turned so that holes go the other way round than what they are in.</summary>
    public IEnumerable<double[]> Oriented()
    {
        for (int i = 0; i < Loops.Count; i++)
        {
            var l = Loops[i];
            bool hole = Depth(i) % 2 == 1;
            if (Signed(l) > 0 != hole) { yield return l; continue; }
            var r = new double[l.Length];
            for (int k = 0; k < l.Length; k += 2) { r[k] = l[l.Length - 2 - k]; r[k + 1] = l[l.Length - 1 - k]; }
            yield return r;
        }
    }

    /// <summary>In how many other outlines an outline lies.</summary>
    private int Depth(int i)
    {
        if (Loops.Count == 1) return 0;
        _single ??= Loops.Select(l => new PlanShape(new[] { l })).ToArray();
        int depth = 0;
        for (int k = 0; k < Loops.Count; k++)
            if (k != i && _single[k].Contains(Loops[i][0], Loops[i][1])) depth++;
        return depth;
    }
    private PlanShape[]? _single;

    /// <summary>The area inside, in square metres; an outline inside another one is a hole.</summary>
    public double Area
    {
        get
        {
            double sum = 0;
            for (int i = 0; i < Loops.Count; i++)
                sum += (Depth(i) % 2 == 0 ? 1 : -1) * Math.Abs(Signed(Loops[i]));
            return sum;
        }
    }

    /// <summary>A good place for a text: the middle, or for a bent room the widest part.</summary>
    public (double X, double Y) LabelPoint()
    {
        if (Loops.Count == 0) return ((MinX + MaxX) / 2, (MinY + MaxY) / 2);
        var l = Loops.MaxBy(x => Math.Abs(Signed(x)))!;
        double a = Signed(l), cx = 0, cy = 0;
        if (Math.Abs(a) > 1e-9)
        {
            for (int i = 0, j = l.Length - 2; i < l.Length; j = i, i += 2)
            {
                var f = l[j] * l[i + 1] - l[i] * l[j + 1];
                cx += (l[j] + l[i]) * f;
                cy += (l[j + 1] + l[i + 1]) * f;
            }
            cx /= 6 * a;
            cy /= 6 * a;
            if (Contains(cx, cy) && Distance(cx, cy) > Math.Sqrt(Math.Abs(a)) * 0.15) return (cx, cy);
        }
        (double X, double Y) best = ((MinX + MaxX) / 2, (MinY + MaxY) / 2);
        double width = 0;
        for (int k = 1; k < 12; k++)
        {
            var y = MinY + (MaxY - MinY) * k / 12 + 1e-6;
            var xs = new List<double>();
            foreach (var q in Loops)
                for (int i = 0, j = q.Length - 2; i < q.Length; j = i, i += 2)
                    if (q[i + 1] > y != q[j + 1] > y) xs.Add((q[j] - q[i]) * (y - q[i + 1]) / (q[j + 1] - q[i + 1]) + q[i]);
            xs.Sort();
            for (int i = 0; i + 1 < xs.Count; i += 2)
                if (xs[i + 1] - xs[i] > width) { width = xs[i + 1] - xs[i]; best = ((xs[i] + xs[i + 1]) / 2, y); }
        }
        return best;
    }
}
