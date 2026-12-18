using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Fm.App.Views;

/// <summary>Measuring how smoothly the view turns, and drawing the model with few large meshes.</summary>
public partial class ModelView
{
    /// <summary>Turns the camera around its target for a number of frames and returns frames per second.</summary>
    internal Task<double> MeasureFps(int frames = 90, double degreesPerFrame = 2)
    {
        var tcs = new TaskCompletionSource<double>();
        var cam = Viewport.Camera as ProjectionCamera;
        if (cam is null) { tcs.SetResult(0); return tcs.Task; }
        var target = cam.Position + cam.LookDirection;
        int n = -5; // a few frames to settle first
        var sw = new Stopwatch();
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            if (n == 0) sw.Start();
            if (n++ >= frames)
            {
                CompositionTarget.Rendering -= handler;
                tcs.TrySetResult(frames / sw.Elapsed.TotalSeconds);
                return;
            }
            var rot = new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 0, 1), degreesPerFrame), target);
            var pos = rot.Transform(cam.Position);
            cam.Position = pos;
            cam.LookDirection = target - pos;
        };
        CompositionTarget.Rendering += handler;
        return tcs.Task;
    }

    /// <summary>
    /// The parts that are shown now, merged into a few meshes (one per material), in drawing order:
    /// what the screen shows, with far fewer objects for WPF to draw.
    /// </summary>
    internal Model3DGroup BuildMergedScene(int maxVertices = 300_000)
    {
        var result = new Model3DGroup();
        foreach (var layer in _root.Children.OfType<Model3DGroup>())
        {
            var byMaterial = new Dictionary<(Material, Material?), List<MeshGeometry3D>>();
            var order = new List<(Material, Material?)>();
            foreach (var gm in layer.Children.OfType<GeometryModel3D>())
            {
                if (gm.Material is null || gm.Geometry is not MeshGeometry3D mesh) continue;
                var key = (gm.Material, gm.BackMaterial);
                if (!byMaterial.TryGetValue(key, out var list)) { byMaterial[key] = list = new(); order.Add(key); }
                list.Add(mesh);
            }
            foreach (var key in order)
                foreach (var merged in Merge(byMaterial[key], maxVertices))
                {
                    var gm = new GeometryModel3D(merged, key.Item1) { BackMaterial = key.Item2 };
                    gm.Freeze();
                    result.Children.Add(gm);
                }
        }
        result.Freeze();
        return result;
    }

    private static IEnumerable<MeshGeometry3D> Merge(List<MeshGeometry3D> meshes, int maxVertices)
    {
        var pos = new Point3DCollection();
        var nor = new Vector3DCollection();
        var idx = new Int32Collection();
        foreach (var m in meshes)
        {
            if (pos.Count > 0 && pos.Count + m.Positions.Count > maxVertices)
            {
                yield return Done(pos, nor, idx);
                pos = new Point3DCollection(); nor = new Vector3DCollection(); idx = new Int32Collection();
            }
            int start = pos.Count;
            bool hasNormals = m.Normals is { } n && n.Count == m.Positions.Count;
            foreach (var p in m.Positions) pos.Add(p);
            if (hasNormals) foreach (var v in m.Normals!) nor.Add(v);
            else for (int i = 0; i < m.Positions.Count; i++) nor.Add(new Vector3D(0, 0, 1));
            foreach (var i in m.TriangleIndices) idx.Add(start + i);
        }
        if (pos.Count > 0) yield return Done(pos, nor, idx);

        static MeshGeometry3D Done(Point3DCollection p, Vector3DCollection n, Int32Collection i)
        {
            var mesh = new MeshGeometry3D { Positions = p, Normals = n, TriangleIndices = i };
            mesh.Freeze();
            return mesh;
        }
    }

    internal int ScenePartCount => _root.Children.OfType<Model3DGroup>().Sum(g => g.Children.Count);

    /// <summary>For measurements: draws a merged copy of the scene instead of the parts (or the parts again).</summary>
    internal void ShowMergedScene_ForTests(Model3DGroup? merged) => SceneRoot.Content = merged ?? _root;

    /// <summary>For measurements: shows or hides the edge lines without rebuilding them.</summary>
    internal void ShowEdgeLines_ForTests(bool show)
    {
        if (show && !Viewport.Children.Contains(_edgeLines)) Viewport.Children.Add(_edgeLines);
        if (!show) Viewport.Children.Remove(_edgeLines);
    }
}
