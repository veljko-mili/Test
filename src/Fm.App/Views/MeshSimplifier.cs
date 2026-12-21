using System.Windows.Media;
using System.Windows.Media.Media3D;
using Fm.Ifc;

namespace Fm.App.Views;

/// <summary>
/// A coarser copy of an element's mesh for drawing it from far away (vertex clustering): the element's box is cut
/// into a grid of cells, the corners in one cell (and facing the same way) become one corner, and triangles that
/// collapse disappear. Seen from afar, where the element is a few dozen pixels, it looks the same.
/// </summary>
internal static class MeshSimplifier
{
    /// <summary>Cells along the longest side of the element.</summary>
    public const int CellsAcross = 12;
    /// <summary>Simpler elements are drawn as they are.</summary>
    public const int MinTriangles = 80;

    /// <summary>The coarse mesh (moved by <paramref name="shift"/>), or null when it would not save much.</summary>
    public static MeshGeometry3D? Coarse(ElementMesh m, Vector3D shift)
    {
        int vertexCount = m.Positions.Length / 3, triangles = m.Indices.Length / 3;
        if (triangles < MinTriangles || vertexCount == 0) return null;
        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
        var p = m.Positions;
        for (int i = 0; i < p.Length; i += 3)
        {
            minX = Math.Min(minX, p[i]); maxX = Math.Max(maxX, p[i]);
            minY = Math.Min(minY, p[i + 1]); maxY = Math.Max(maxY, p[i + 1]);
            minZ = Math.Min(minZ, p[i + 2]); maxZ = Math.Max(maxZ, p[i + 2]);
        }
        var size = Math.Max(maxX - minX, Math.Max(maxY - minY, maxZ - minZ));
        if (size <= 1e-6f) return null;
        var cell = size / CellsAcross;

        var n = m.Normals;
        var map = new int[vertexCount];
        var index = new Dictionary<int, int>();
        var sums = new List<(double X, double Y, double Z, double NX, double NY, double NZ, int Count)>();
        for (int v = 0; v < vertexCount; v++)
        {
            int cx = Math.Min(CellsAcross, (int)((p[v * 3] - minX) / cell));
            int cy = Math.Min(CellsAcross, (int)((p[v * 3 + 1] - minY) / cell));
            int cz = Math.Min(CellsAcross, (int)((p[v * 3 + 2] - minZ) / cell));
            float nx = n.Length == p.Length ? n[v * 3] : 0, ny = n.Length == p.Length ? n[v * 3 + 1] : 0, nz = n.Length == p.Length ? n[v * 3 + 2] : 1;
            // Faces looking different ways keep their own corners, so edges stay sharp
            int facing = Math.Abs(nx) >= Math.Abs(ny) && Math.Abs(nx) >= Math.Abs(nz) ? (nx >= 0 ? 0 : 1)
                       : Math.Abs(ny) >= Math.Abs(nz) ? (ny >= 0 ? 2 : 3) : (nz >= 0 ? 4 : 5);
            int key = ((cx * 16 + cy) * 16 + cz) * 8 + facing;
            if (!index.TryGetValue(key, out var k))
            {
                index[key] = k = sums.Count;
                sums.Add(default);
            }
            var s = sums[k];
            sums[k] = (s.X + p[v * 3], s.Y + p[v * 3 + 1], s.Z + p[v * 3 + 2], s.NX + nx, s.NY + ny, s.NZ + nz, s.Count + 1);
            map[v] = k;
        }

        var idx = new Int32Collection();
        var seen = new HashSet<(int, int, int)>();
        var t = m.Indices;
        for (int i = 0; i + 2 < t.Length; i += 3)
        {
            int a = map[t[i]], b = map[t[i + 1]], c = map[t[i + 2]];
            if (a == b || b == c || a == c) continue;
            // The same triangle once (rotated keys are the same triangle)
            var tri = a < b && a < c ? (a, b, c) : b < c ? (b, c, a) : (c, a, b);
            if (!seen.Add(tri)) continue;
            idx.Add(a); idx.Add(b); idx.Add(c);
        }
        if (idx.Count / 3 > triangles * 0.6) return null; // not worth it

        var pos = new Point3DCollection(sums.Count);
        var nor = new Vector3DCollection(sums.Count);
        foreach (var s in sums)
        {
            pos.Add(new Point3D(s.X / s.Count + shift.X, s.Y / s.Count + shift.Y, s.Z / s.Count + shift.Z));
            var nv = new Vector3D(s.NX, s.NY, s.NZ);
            if (nv.LengthSquared > 1e-12) nv.Normalize(); else nv = new Vector3D(0, 0, 1);
            nor.Add(nv);
        }
        var mesh = new MeshGeometry3D { Positions = pos, Normals = nor, TriangleIndices = idx };
        mesh.Freeze();
        return mesh;
    }
}
