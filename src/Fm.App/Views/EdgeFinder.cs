using System.Windows.Media.Media3D;

namespace Fm.App.Views;

/// <summary>
/// Finds the edges worth drawing on a mesh: borders and creases (where the faces meet at more than a small angle),
/// not the diagonals of flat faces. Vertices are matched by position, because meshes repeat them per face.
/// </summary>
internal static class EdgeFinder
{
    /// <summary>Faces meeting at more than this angle show an edge.</summary>
    public const double CreaseDegrees = 25;

    /// <summary>Returns pairs of points (start, end of each edge). Safe to call on a background thread with a frozen mesh.</summary>
    public static Point3D[] Find(MeshGeometry3D mesh)
    {
        var pos = mesh.Positions;
        var idx = mesh.TriangleIndices;
        if (pos is null || idx is null || idx.Count < 3) return Array.Empty<Point3D>();

        // Weld vertices by position (0.1 mm)
        var ids = new int[pos.Count];
        var weld = new Dictionary<(long, long, long), int>();
        var points = new List<Point3D>();
        for (int i = 0; i < pos.Count; i++)
        {
            var p = pos[i];
            var key = ((long)Math.Round(p.X * 1e4), (long)Math.Round(p.Y * 1e4), (long)Math.Round(p.Z * 1e4));
            if (!weld.TryGetValue(key, out var id))
            {
                id = points.Count;
                weld[key] = id;
                points.Add(p);
            }
            ids[i] = id;
        }

        double cosLimit = Math.Cos(CreaseDegrees * Math.PI / 180);
        // Edge -> normal of the first face and whether it is a crease
        var edges = new Dictionary<(int, int), (Vector3D Normal, int Faces, bool Crease)>();
        for (int t = 0; t + 2 < idx.Count; t += 3)
        {
            int a = ids[idx[t]], b = ids[idx[t + 1]], c = ids[idx[t + 2]];
            if (a == b || b == c || a == c) continue;
            var n = Vector3D.CrossProduct(points[b] - points[a], points[c] - points[a]);
            if (n.LengthSquared < 1e-18) continue;
            n.Normalize();
            Add(a, b, n); Add(b, c, n); Add(c, a, n);
        }

        var result = new List<Point3D>();
        foreach (var ((a, b), e) in edges)
            if (e.Faces == 1 || e.Crease)
            {
                result.Add(points[a]);
                result.Add(points[b]);
            }
        return result.ToArray();

        void Add(int a, int b, Vector3D n)
        {
            var key = a < b ? (a, b) : (b, a);
            if (!edges.TryGetValue(key, out var e)) { edges[key] = (n, 1, false); return; }
            // Faces wound either way: compare the angle between the planes, not the facing
            bool crease = e.Crease || Math.Abs(Vector3D.DotProduct(e.Normal, n)) < cosLimit;
            edges[key] = (e.Normal, e.Faces + 1, crease);
        }
    }

    /// <summary>Cuts segments with planes (keeps Normal·p ≤ D), like the meshes are cut.</summary>
    public static void ClipInto(Point3D[] segments, IReadOnlyList<ClipPlane> planes, System.Windows.Media.Media3D.Point3DCollection into)
    {
        for (int i = 0; i + 1 < segments.Length; i += 2)
        {
            var a = segments[i];
            var b = segments[i + 1];
            bool keep = true;
            foreach (var pl in planes)
            {
                double da = Vector3D.DotProduct(pl.Normal, (Vector3D)a) - pl.D, db = Vector3D.DotProduct(pl.Normal, (Vector3D)b) - pl.D;
                if (da > 0 && db > 0) { keep = false; break; }
                if (da > 0) a = a + (b - a) * (da / (da - db));
                else if (db > 0) b = b + (a - b) * (db / (db - da));
            }
            if (!keep) continue;
            into.Add(a);
            into.Add(b);
        }
    }
}
