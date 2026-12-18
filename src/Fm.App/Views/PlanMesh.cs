using System.Windows.Media;
using System.Windows.Media.Media3D;
using Fm.Drawings;

namespace Fm.App.Views;

/// <summary>
/// Turns the lines of a CAD plan into flat 3D strips (two triangles per segment), one mesh per colour.
/// Runs on a background thread: the meshes are frozen, so the UI thread only has to show them.
/// Coordinates are relative to the plan's lower-left corner, so big CAD coordinates keep their precision.
/// </summary>
internal static class PlanMesh
{
    public static List<(Color Color, MeshGeometry3D Mesh)> Build(Drawing2D data, IReadOnlySet<string> hiddenLayers, double width, CancellationToken ct = default)
    {
        var result = new List<(Color, MeshGeometry3D)>();
        double half = width / 2, ox = data.MinX, oy = data.MinY;
        var normal = new Vector3D(0, 0, 1);
        foreach (var group in data.Lines.Where(l => !hiddenLayers.Contains(data.Layers[l.Layer].Name)).GroupBy(l => (l.R, l.G, l.B)))
        {
            ct.ThrowIfCancellationRequested();
            int segments = group.Sum(l => l.PointCount - 1);
            var positions = new Point3DCollection(segments * 4);
            var normals = new Vector3DCollection(segments * 4);
            var indices = new Int32Collection(segments * 6);
            foreach (var line in group)
            {
                var p = line.Points;
                for (int i = 2; i < p.Length; i += 2)
                {
                    double x0 = p[i - 2] - ox, y0 = p[i - 1] - oy, x1 = p[i] - ox, y1 = p[i + 1] - oy;
                    double dx = x1 - x0, dy = y1 - y0, len = Math.Sqrt(dx * dx + dy * dy);
                    if (len < 1e-12) { dx = half; dy = 0; }
                    else { dx = dx / len * half; dy = dy / len * half; }
                    // Extend each end by half the width so the strips overlap at corners (no gaps).
                    double ax = x0 - dx, ay = y0 - dy, bx = x1 + dx, by = y1 + dy;
                    int k = positions.Count;
                    positions.Add(new Point3D(ax + dy, ay - dx, 0));
                    positions.Add(new Point3D(bx + dy, by - dx, 0));
                    positions.Add(new Point3D(bx - dy, by + dx, 0));
                    positions.Add(new Point3D(ax - dy, ay + dx, 0));
                    for (int n = 0; n < 4; n++) normals.Add(normal);
                    indices.Add(k); indices.Add(k + 1); indices.Add(k + 2);
                    indices.Add(k); indices.Add(k + 2); indices.Add(k + 3);
                }
            }
            if (positions.Count == 0) continue;
            var mesh = new MeshGeometry3D { Positions = positions, Normals = normals, TriangleIndices = indices };
            mesh.Freeze();
            result.Add((LineColor(group.Key.R, group.Key.G, group.Key.B), mesh));
        }
        return result;
    }

    /// <summary>White / very light lines (AutoCAD colour 7) are drawn dark on the light background.</summary>
    public static Color LineColor(byte r, byte g, byte b)
    {
        var lum = (0.299 * r + 0.587 * g + 0.114 * b) / 255;
        return lum > 0.8 ? Color.FromRgb(0x30, 0x30, 0x30) : Color.FromRgb(r, g, b);
    }

    /// <summary>A material that shows the exact line colour, whatever the lights.</summary>
    public static Material Material(Color color, double opacity)
    {
        var group = new MaterialGroup();
        group.Children.Add(new DiffuseMaterial(new SolidColorBrush(Colors.Black) { Opacity = opacity }));
        group.Children.Add(new EmissiveMaterial(new SolidColorBrush(color) { Opacity = opacity }));
        group.Freeze();
        return group;
    }
}
