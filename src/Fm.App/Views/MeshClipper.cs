using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Fm.App.Views;

/// <summary>A plane that keeps the side where <c>Normal · p ≤ D</c>.</summary>
internal readonly record struct ClipPlane(Vector3D Normal, double D)
{
    public double Distance(Point3D p) => Normal.X * p.X + Normal.Y * p.Y + Normal.Z * p.Z - D;
}

internal enum ClipState { Whole, Out, Cut }

/// <summary>
/// Cuts meshes with planes (WPF 3D has no clipping planes). Works on frozen meshes, so it can run in the background.
/// </summary>
internal static class MeshClipper
{
    /// <summary>Is the box completely kept, completely removed, or cut by the planes?</summary>
    public static ClipState Classify(Rect3D box, IReadOnlyList<ClipPlane> planes)
    {
        var state = ClipState.Whole;
        foreach (var plane in planes)
        {
            double min = double.MaxValue, max = double.MinValue;
            for (int i = 0; i < 8; i++)
            {
                var p = new Point3D(
                    (i & 1) == 0 ? box.X : box.X + box.SizeX,
                    (i & 2) == 0 ? box.Y : box.Y + box.SizeY,
                    (i & 4) == 0 ? box.Z : box.Z + box.SizeZ);
                var d = plane.Distance(p);
                min = Math.Min(min, d);
                max = Math.Max(max, d);
            }
            if (min > 0) return ClipState.Out;
            if (max > 0) state = ClipState.Cut;
        }
        return state;
    }

    /// <summary>The part of the mesh on the kept side of all planes, or null if nothing is left.</summary>
    public static MeshGeometry3D? Clip(MeshGeometry3D mesh, IReadOnlyList<ClipPlane> planes)
    {
        var pos = mesh.Positions;
        var nor = mesh.Normals is { Count: > 0 } n && n.Count == pos.Count ? n : null;
        var idx = mesh.TriangleIndices;
        var outPos = new Point3DCollection();
        var outNor = new Vector3DCollection();
        var outIdx = new Int32Collection();

        var poly = new List<(Point3D P, Vector3D N)>(8);
        var next = new List<(Point3D P, Vector3D N)>(8);
        for (int t = 0; t + 2 < idx.Count; t += 3)
        {
            poly.Clear();
            for (int k = 0; k < 3; k++)
            {
                int i = idx[t + k];
                poly.Add((pos[i], nor?[i] ?? default));
            }
            foreach (var plane in planes)
            {
                next.Clear();
                for (int k = 0; k < poly.Count; k++)
                {
                    var a = poly[k];
                    var b = poly[(k + 1) % poly.Count];
                    double da = plane.Distance(a.P), db = plane.Distance(b.P);
                    if (da <= 0) next.Add(a);
                    if ((da <= 0) != (db <= 0))
                    {
                        double f = da / (da - db);
                        next.Add((a.P + (b.P - a.P) * f, a.N + (b.N - a.N) * f));
                    }
                }
                (poly, next) = (next, poly);
                if (poly.Count < 3) break;
            }
            if (poly.Count < 3) continue;
            int start = outPos.Count;
            foreach (var (p, nn) in poly)
            {
                outPos.Add(p);
                if (nor is not null) outNor.Add(nn);
            }
            for (int k = 1; k + 1 < poly.Count; k++)
            {
                outIdx.Add(start);
                outIdx.Add(start + k);
                outIdx.Add(start + k + 1);
            }
        }
        if (outIdx.Count == 0) return null;
        var result = new MeshGeometry3D { Positions = outPos, TriangleIndices = outIdx };
        if (nor is not null) result.Normals = outNor;
        result.Freeze();
        return result;
    }
}
