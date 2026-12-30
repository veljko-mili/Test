using System.Runtime.CompilerServices;
using System.Windows.Media.Media3D;

namespace Fm.App.Views;

/// <summary>
/// A mesh prepared for rays: plain arrays instead of WPF's collections (much slower to read), and small groups of
/// triangles with their boxes, so a ray near a machine with 100 000 triangles tests a few of them. Made the first time a
/// ray comes to the mesh, and gone with it.
/// </summary>
internal sealed class FastMesh
{
    private const int GroupTriangles = 48;
    private static readonly ConditionalWeakTable<MeshGeometry3D, FastMesh> Ready = new();

    public Point3D[] Positions { get; }
    public int[] Indices { get; }
    /// <summary>The boxes of the groups; empty for a small mesh (its own box is enough).</summary>
    public Rect3D[] Groups { get; }

    public static FastMesh Of(MeshGeometry3D mesh) => Ready.GetValue(mesh, m => new FastMesh(m));

    private FastMesh(MeshGeometry3D mesh)
    {
        Positions = new Point3D[mesh.Positions.Count];
        mesh.Positions.CopyTo(Positions, 0);
        Indices = new int[mesh.TriangleIndices.Count];
        mesh.TriangleIndices.CopyTo(Indices, 0);
        int triangles = Indices.Length / 3;
        if (triangles <= GroupTriangles * 2) { Groups = Array.Empty<Rect3D>(); return; }
        Groups = new Rect3D[(triangles + GroupTriangles - 1) / GroupTriangles];
        for (int g = 0; g < Groups.Length; g++)
        {
            double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;
            for (int i = g * GroupTriangles * 3, end = Math.Min(triangles * 3, i + GroupTriangles * 3); i < end; i++)
            {
                ref readonly var p = ref Positions[Indices[i]];
                x0 = Math.Min(x0, p.X); x1 = Math.Max(x1, p.X);
                y0 = Math.Min(y0, p.Y); y1 = Math.Max(y1, p.Y);
                z0 = Math.Min(z0, p.Z); z1 = Math.Max(z1, p.Z);
            }
            Groups[g] = new Rect3D(x0, y0, z0, x1 - x0, y1 - y0, z1 - z0);
        }
    }

    /// <summary>The range of indices of a group.</summary>
    public (int From, int To) Range(int group) => Groups.Length == 0 ? (0, Indices.Length - Indices.Length % 3)
        : (group * GroupTriangles * 3, Math.Min(Indices.Length - Indices.Length % 3, (group + 1) * GroupTriangles * 3));
}
