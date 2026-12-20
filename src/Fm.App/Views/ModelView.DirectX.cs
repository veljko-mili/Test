using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Color = System.Windows.Media.Color;
using Color4 = HelixToolkit.Maths.Color4;
using Dx = HelixToolkit.Wpf.SharpDX;
using DxGeometry = HelixToolkit.SharpDX;
using Vector3 = System.Numerics.Vector3;

namespace Fm.App.Views;

/// <summary>
/// The model is drawn by the graphics card (DirectX 11) instead of WPF's own 3D, which does most of the work on the
/// processor. The WPF view stays on top of it, transparent: it has the camera and the mouse, the section arrows,
/// the cursor and the view cube. Everything that must hide behind the model (elements, edges) is drawn here.
/// The chunks of ModelView.Display.cs are the unit: when a chunk is merged again, its DirectX meshes are replaced.
/// </summary>
public partial class ModelView
{
    /// <summary>Off with the environment variable FM_RENDERER=wpf (then WPF draws everything, as before).</summary>
    internal static bool UseDirectX { get; set; } = !string.Equals(Environment.GetEnvironmentVariable("FM_RENDERER"), "wpf", StringComparison.OrdinalIgnoreCase);

    private readonly Dx.GroupModel3D _dxScene = new();
    private readonly Dictionary<Model3DGroup, Dx.GroupModel3D> _dxLayers = new();
    private readonly Dictionary<Material, Dx.PhongMaterial> _dxMaterials = new();
    private readonly Dx.LineGeometryModel3D _dxEdges = new()
    {
        Color = Color.FromRgb(0x2A, 0x2E, 0x33),
        Thickness = 1,
        DepthBias = -200,
        SlopeScaledDepthBias = -1,
        IsHitTestVisible = false,
    };
    private Dx.DirectionalLight3D? _dxHeadLight;
    private Rect3D _dxSceneBounds = Rect3D.Empty;

    /// <summary>True when the graphics card draws the model.</summary>
    internal bool IsDirectX => UseDirectX && DxView?.EffectsManager is not null;

    private void InitDirectX()
    {
        if (!UseDirectX)
        {
            DxView.Visibility = Visibility.Collapsed;
            return;
        }
        try
        {
            DxView.EffectsManager = new DxGeometry.DefaultEffectsManager();
        }
        catch (Exception)
        {
            UseDirectX = false; // no DirectX 11 at all: WPF draws everything
            DxView.Visibility = Visibility.Collapsed;
            return;
        }
        DxView.Camera = new Dx.PerspectiveCamera();
        // Lights like the WPF view had: a soft ambient light, a light from the eye and a sun from above
        DxView.Items.Add(new Dx.AmbientLight3D { Color = Color.FromRgb(0x5A, 0x5A, 0x5A) });
        _dxHeadLight = new Dx.DirectionalLight3D { Color = Color.FromRgb(0x80, 0x80, 0x80), Direction = new Vector3D(0, 0, -1) };
        DxView.Items.Add(_dxHeadLight);
        DxView.Items.Add(new Dx.DirectionalLight3D { Color = Color.FromRgb(0x60, 0x60, 0x60), Direction = new Vector3D(-0.35, -0.55, -1) });
        DxView.Items.Add(_dxScene);
        DxView.Items.Add(_dxEdges);

        Viewport.Background = Brushes.Transparent; // the DirectX view behind it shows through
        SceneRoot.Content = null;                  // WPF does not draw the model any more
        Viewport.CameraChanged += (_, _) => SyncDxCamera();
        DxView.SizeChanged += (_, _) => SyncDxCamera();
        SyncDxCamera();
    }

    /// <summary>The DirectX camera follows the WPF camera exactly, so the two views line up.</summary>
    private void SyncDxCamera()
    {
        if (!IsDirectX || Viewport.Camera is not System.Windows.Media.Media3D.ProjectionCamera cam) return;
        var aspect = DxView.ActualHeight > 1 ? DxView.ActualWidth / DxView.ActualHeight : 1.0;
        Dx.ProjectionCamera target;
        switch (cam)
        {
            case System.Windows.Media.Media3D.PerspectiveCamera p:
                if (DxView.Camera is not Dx.PerspectiveCamera dp) DxView.Camera = dp = new Dx.PerspectiveCamera();
                // WPF's field of view is horizontal, DirectX's is vertical
                var h = p.FieldOfView * Math.PI / 180;
                dp.FieldOfView = 2 * Math.Atan(Math.Tan(h / 2) / aspect) * 180 / Math.PI;
                target = dp;
                break;
            case System.Windows.Media.Media3D.OrthographicCamera o:
                if (DxView.Camera is not Dx.OrthographicCamera dor) DxView.Camera = dor = new Dx.OrthographicCamera();
                dor.Width = o.Width;
                target = dor;
                break;
            default:
                return;
        }
        target.Position = cam.Position;
        target.LookDirection = cam.LookDirection;
        target.UpDirection = cam.UpDirection;
        var (near, far) = NearFar(cam);
        target.NearPlaneDistance = near;
        target.FarPlaneDistance = far;
        if (_dxHeadLight is not null) _dxHeadLight.Direction = cam.LookDirection;
    }

    /// <summary>Near and far planes around the model (WPF works these out itself; DirectX needs them).</summary>
    private (double Near, double Far) NearFar(System.Windows.Media.Media3D.ProjectionCamera cam)
    {
        var box = _dxSceneBounds;
        var dir = cam.LookDirection;
        if (box.IsEmpty || dir.LengthSquared < 1e-12) return (0.05, 10000);
        dir.Normalize();
        double max = double.NegativeInfinity, min = double.PositiveInfinity;
        for (int i = 0; i < 8; i++)
        {
            var c = new Point3D((i & 1) == 0 ? box.X : box.X + box.SizeX, (i & 2) == 0 ? box.Y : box.Y + box.SizeY, (i & 4) == 0 ? box.Z : box.Z + box.SizeZ);
            var d = Vector3D.DotProduct(c - cam.Position, dir);
            max = Math.Max(max, d);
            min = Math.Min(min, d);
        }
        var far = Math.Max(1, max * 1.05 + 1);
        if (cam is System.Windows.Media.Media3D.OrthographicCamera)
            return (Math.Min(min, 0) - 1, far);
        var near = Math.Max(Math.Max(0.02, far / 50_000), min * 0.95);
        return (Math.Min(near, far / 10), far);
    }

    // ---------- Chunks ----------

    /// <summary>A layer of chunks (elements, transparent ones, rooms, grids) as a DirectX group.</summary>
    private void DxAddLayer(Model3DGroup shown)
    {
        if (!IsDirectX) return;
        var g = new Dx.GroupModel3D();
        _dxLayers[shown] = g;
    }

    private void DxAddChunk(Model3DGroup shown, Chunk c)
    {
        if (!IsDirectX || !_dxLayers.TryGetValue(shown, out var layer)) return;
        c.DxGroup = new Dx.GroupModel3D();
        layer.Children.Add(c.DxGroup);
    }

    /// <summary>Shows the same layers as the WPF scene would (rooms and grids can be switched off).</summary>
    private void DxSyncLayers()
    {
        if (!IsDirectX) return;
        _dxScene.Children.Clear();
        foreach (var shown in _display.Children.OfType<Model3DGroup>())
            if (_dxLayers.TryGetValue(shown, out var g)) _dxScene.Children.Add(g);
        _dxSceneBounds = _root.Bounds;
        SyncDxCamera();
    }

    private void DxClear()
    {
        if (!IsDirectX) return;
        _dxScene.Children.Clear();
        _dxLayers.Clear();
        _dxEdges.Geometry = null;
        _dxSceneBounds = Rect3D.Empty;
    }

    private void DxSetModelVisible(bool visible)
    {
        if (!IsDirectX) return;
        _dxScene.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        _dxEdges.Visibility = _dxScene.Visibility;
    }

    /// <summary>Replaces the DirectX meshes of a chunk: one merged mesh per material.</summary>
    private void DxMergeChunk(Chunk c, IReadOnlyList<(List<GeometryModel3D> Parts, Material Front, Material? Back)> groups)
    {
        if (c.DxGroup is null) return;
        var models = new List<Dx.Element3D>(groups.Count);
        foreach (var (parts, front, back) in groups)
        {
            var geometry = ToDx(parts);
            if (back is null || ReferenceEquals(back, front))
                models.Add(DxModel(geometry, front, back is null ? SharpDX.Direct3D11.CullMode.Back : SharpDX.Direct3D11.CullMode.None));
            else
            {
                // Cut elements: inside faces in the dark cut colour
                models.Add(DxModel(geometry, front, SharpDX.Direct3D11.CullMode.Back));
                models.Add(DxModel(geometry, back, SharpDX.Direct3D11.CullMode.Front));
            }
        }
        c.DxGroup.Children.Clear();
        foreach (var m in models) c.DxGroup.Children.Add(m);
    }

    private Dx.MeshGeometryModel3D DxModel(DxGeometry.MeshGeometry3D geometry, Material material, SharpDX.Direct3D11.CullMode cull)
    {
        var mat = DxMaterial(material);
        return new Dx.MeshGeometryModel3D
        {
            Geometry = geometry,
            Material = mat,
            CullMode = cull,
            IsTransparent = mat.DiffuseColor.Alpha < 0.999f,
            IsHitTestVisible = false, // picking is done by ModelView.Picking.cs
        };
    }

    /// <summary>The parts' meshes as one DirectX mesh.</summary>
    private static DxGeometry.MeshGeometry3D ToDx(List<GeometryModel3D> parts)
    {
        int nv = 0, ni = 0;
        foreach (var gm in parts)
        {
            var m = (MeshGeometry3D)gm.Geometry;
            nv += m.Positions.Count;
            ni += m.TriangleIndices.Count;
        }
        var pos = new HelixToolkit.Vector3Collection(nv);
        var nor = new HelixToolkit.Vector3Collection(nv);
        var idx = new HelixToolkit.IntCollection(ni);
        foreach (var gm in parts)
        {
            var m = (MeshGeometry3D)gm.Geometry;
            int start = pos.Count;
            var p = m.Positions;
            var n = m.Normals;
            bool hasNormals = n is not null && n.Count == p.Count;
            for (int i = 0; i < p.Count; i++)
            {
                var v = p[i];
                pos.Add(new Vector3((float)v.X, (float)v.Y, (float)v.Z));
                if (hasNormals) { var w = n![i]; nor.Add(new Vector3((float)w.X, (float)w.Y, (float)w.Z)); }
                else nor.Add(Vector3.Zero);
            }
            var t = m.TriangleIndices;
            for (int i = 0; i < t.Count; i++) idx.Add(start + t[i]);
            if (!hasNormals)
            {
                // Cut meshes have no normals: each vertex gets the normals of its triangles (as WPF does)
                for (int i = 0; i + 2 < t.Count; i += 3)
                {
                    int a = start + t[i], b = start + t[i + 1], c = start + t[i + 2];
                    var fn = Vector3.Cross(pos[b] - pos[a], pos[c] - pos[a]);
                    nor[a] += fn; nor[b] += fn; nor[c] += fn;
                }
                for (int i = start; i < pos.Count; i++)
                    nor[i] = nor[i].LengthSquared() > 1e-20f ? Vector3.Normalize(nor[i]) : new Vector3(0, 0, 1);
            }
        }
        return new DxGeometry.MeshGeometry3D { Positions = pos, Normals = nor, TriangleIndices = idx };
    }

    /// <summary>A WPF material (a colour, or a lit-up colour for the element under the mouse) as a DirectX material.</summary>
    private Dx.PhongMaterial DxMaterial(Material m)
    {
        if (_dxMaterials.TryGetValue(m, out var dm)) return dm;
        Color diffuse = Color.FromRgb(0x90, 0x90, 0x90);
        Color? emissive = null;
        void Read(Material x)
        {
            switch (x)
            {
                case DiffuseMaterial { Brush: SolidColorBrush b }: diffuse = Combine(b.Color, b.Opacity); break;
                case EmissiveMaterial { Brush: SolidColorBrush b }: emissive = Combine(b.Color, b.Opacity); break;
                case MaterialGroup g: foreach (var c in g.Children) Read(c); break;
            }
        }
        Read(m);
        dm = new Dx.PhongMaterial
        {
            DiffuseColor = ToColor4(diffuse),
            AmbientColor = ToColor4(diffuse),
            SpecularColor = new Color4(0.08f, 0.08f, 0.08f, 1f),
            SpecularShininess = 20,
            EmissiveColor = emissive is { } e ? new Color4(e.R / 255f * e.A / 255f, e.G / 255f * e.A / 255f, e.B / 255f * e.A / 255f, 1f) : new Color4(0, 0, 0, 1),
        };
        _dxMaterials[m] = dm;
        return dm;

        static Color Combine(Color c, double opacity) => Color.FromArgb((byte)Math.Round(c.A * Math.Clamp(opacity, 0, 1)), c.R, c.G, c.B);
    }

    private static Color4 ToColor4(Color c) => new(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);

    // ---------- Edges ----------

    /// <summary>The edge lines (the WPF LinesVisual3D keeps the points; DirectX draws them).</summary>
    private void SetEdgePoints(Point3DCollection pts)
    {
        _edgeLines.Points = pts;
        if (!IsDirectX) return;
        if (pts.Count < 2) { _dxEdges.Geometry = null; return; }
        var pos = new HelixToolkit.Vector3Collection(pts.Count);
        var idx = new HelixToolkit.IntCollection(pts.Count);
        for (int i = 0; i + 1 < pts.Count; i += 2)
        {
            var a = pts[i];
            var b = pts[i + 1];
            idx.Add(pos.Count); pos.Add(new Vector3((float)a.X, (float)a.Y, (float)a.Z));
            idx.Add(pos.Count); pos.Add(new Vector3((float)b.X, (float)b.Y, (float)b.Z));
        }
        _dxEdges.Geometry = new DxGeometry.LineGeometry3D { Positions = pos, Indices = idx };
    }

    // ---------- Pictures ----------

    /// <summary>
    /// WPF cannot always take a picture of what DirectX draws (e.g. without a graphics card), so for pictures
    /// (project card, tests) the DirectX image is put into an Image behind the WPF view, and removed again.
    /// </summary>
    internal void ShowDirectXSnapshot(bool show)
    {
        if (!IsDirectX) return;
        if (!show)
        {
            DxSnapshot.Source = null;
            DxSnapshot.Visibility = Visibility.Collapsed;
            return;
        }
        SyncDxCamera();
        BitmapSourceOrNull(out var bmp);
        DxSnapshot.Source = bmp;
        DxSnapshot.Visibility = bmp is null ? Visibility.Collapsed : Visibility.Visible;
        DxSnapshot.UpdateLayout();
    }

    private void BitmapSourceOrNull(out System.Windows.Media.Imaging.BitmapSource? bmp)
    {
        try { bmp = Dx.ViewportExtensions.RenderBitmap(DxView); }
        catch (Exception) { bmp = null; }
    }

    /// <summary>For tests: how the graphics card is used ("DirectX 11 – adapter name", or "WPF").</summary>
    internal string RendererInfo
    {
        get
        {
            if (!IsDirectX) return "WPF";
            try
            {
                var host = DxView.RenderHost;
                return $"DirectX 11 ({host?.FeatureLevel}, {host?.Device?.ToString() ?? "no device"})";
            }
            catch (Exception ex) { return "DirectX 11 (" + ex.Message + ")"; }
        }
    }
}
