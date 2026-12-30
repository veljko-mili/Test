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
    /// <summary>The edge lines: one line model per chunk, so far and hidden chunks lose their edges (ModelView.Edges.cs).</summary>
    private readonly Dx.GroupModel3D _dxEdges = new() { IsHitTestVisible = false };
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
        DxView.OnRendered += (_, _) => DxFrameRendered();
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
        QueueCulling();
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
        _dxEdges.Children.Clear();
        foreach (var c in _chunks) c.DxEdges = null;
        _dxSceneBounds = Rect3D.Empty;
        _dxEdgesTooSlow = false;
        ClearCulling();
        _dxFrameMs = 0;
    }

    private void DxSetModelVisible(bool visible)
    {
        if (!IsDirectX) return;
        _dxScene.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        _dxEdges.Visibility = _dxScene.Visibility;
    }

    /// <summary>
    /// Replaces the DirectX meshes of a chunk: one merged mesh per material, and the same with the coarse copies of
    /// its complex parts for far away (when that saves enough triangles).
    /// </summary>
    private void DxMergeChunk(Chunk c, IReadOnlyList<(List<GeometryModel3D> Parts, Material Front, Material? Back)> groups)
    {
        if (c.DxGroup is null) return;
        if (c.DxFull is null)
        {
            c.DxFull = new Dx.GroupModel3D();
            c.DxCoarse = new Dx.GroupModel3D { Visibility = Visibility.Collapsed };
            c.DxGroup.Children.Add(c.DxFull);
            c.DxGroup.Children.Add(c.DxCoarse);
        }
        Fill(c.DxFull, groups.Select(g => (g.Parts.Select(p => (MeshGeometry3D)p.Geometry).ToList(), g.Front, g.Back)));

        // The coarse copy: parts that are not cut by a section, with their coarse mesh if they have one
        int full = 0, coarse = 0;
        var coarseGroups = new List<(List<MeshGeometry3D>, Material, Material?)>();
        foreach (var (parts, front, back) in groups)
        {
            var meshes = new List<MeshGeometry3D>(parts.Count);
            foreach (var gm in parts)
            {
                var m = (MeshGeometry3D)gm.Geometry;
                full += m.TriangleIndices.Count;
                bool uncut = _originals.TryGetValue(gm, out var o) && ReferenceEquals(o.Mesh, m);
                var use = uncut && _coarse.TryGetValue(gm, out var cm) ? cm : m;
                coarse += use.TriangleIndices.Count;
                meshes.Add(use);
            }
            coarseGroups.Add((meshes, front, back));
        }
        if (coarse < full * 0.75) Fill(c.DxCoarse!, coarseGroups);
        else c.DxCoarse!.Children.Clear();
        c.CoarseTriangles = coarse / 3;
        c.FullTriangles = full / 3;
        ApplyChunkCulling(c);
        ChunkMergedForCulling();
    }

    private void Fill(Dx.GroupModel3D target, IEnumerable<(List<MeshGeometry3D> Meshes, Material Front, Material? Back)> groups)
    {
        var models = new List<Dx.Element3D>();
        foreach (var (meshes, front, back) in groups)
        {
            var geometry = ToDx(meshes);
            if (back is null || ReferenceEquals(back, front))
                models.Add(DxModel(geometry, front, back is null ? SharpDX.Direct3D11.CullMode.Back : SharpDX.Direct3D11.CullMode.None));
            else
            {
                // Cut elements: inside faces in the dark cut colour
                models.Add(DxModel(geometry, front, SharpDX.Direct3D11.CullMode.Back));
                models.Add(DxModel(geometry, back, SharpDX.Direct3D11.CullMode.Front));
            }
        }
        target.Children.Clear();
        foreach (var m in models) target.Children.Add(m);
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
    private static DxGeometry.MeshGeometry3D ToDx(List<MeshGeometry3D> parts)
    {
        int nv = 0, ni = 0;
        foreach (var m in parts)
        {
            nv += m.Positions.Count;
            ni += m.TriangleIndices.Count;
        }
        var pos = new HelixToolkit.Vector3Collection(nv);
        var nor = new HelixToolkit.Vector3Collection(nv);
        var idx = new HelixToolkit.IntCollection(ni);
        foreach (var m in parts)
        {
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

    /// <summary>
    /// The edge lines (the WPF LinesVisual3D keeps the points). DirectX draws them as one line model per chunk;
    /// <paramref name="ranges"/> says which points belong to which chunk (null: not in a chunk).
    /// </summary>
    private void SetEdgePoints(Point3DCollection pts, List<(Chunk? Chunk, int Start, int End)>? ranges = null)
    {
        _edgeLines.Points = pts;
        if (!IsDirectX) return;
        _dxEdges.Children.Clear();
        foreach (var c in _chunks) c.DxEdges = null;
        if (pts.Count < 2) return;
        ranges ??= new() { (null, 0, pts.Count) };
        foreach (var (chunk, start, end) in ranges)
        {
            if (end - start < 2) continue;
            var pos = new HelixToolkit.Vector3Collection(end - start);
            var idx = new HelixToolkit.IntCollection(end - start);
            for (int i = start; i + 1 < end; i += 2)
            {
                var a = pts[i];
                var b = pts[i + 1];
                idx.Add(pos.Count); pos.Add(new Vector3((float)a.X, (float)a.Y, (float)a.Z));
                idx.Add(pos.Count); pos.Add(new Vector3((float)b.X, (float)b.Y, (float)b.Z));
            }
            var lines = new Dx.LineGeometryModel3D
            {
                Geometry = new DxGeometry.LineGeometry3D { Positions = pos, Indices = idx },
                Color = EdgeBlack,
                Thickness = 1,
                DepthBias = -60,
                SlopeScaledDepthBias = -0.25f, // more, and from afar the edges of what is under a thin roof come through it
                IsHitTestVisible = false,
            };
            if (chunk is not null) chunk.DxEdges = lines;
            _dxEdges.Children.Add(lines);
        }
        foreach (var c in _chunks) ApplyEdgeLook(c);
    }

    // ---------- A slow graphics card: edges only when the view stands still ----------

    private readonly System.Diagnostics.Stopwatch _dxClock = System.Diagnostics.Stopwatch.StartNew();
    private double _dxLastFrame = -1, _dxLastMove = -1e9, _dxFrameMs;
    private bool _dxEdgesTooSlow, _dxEdgesHiddenForMove;
    private System.Windows.Threading.DispatcherTimer? _dxMoveTimer;

    /// <summary>Time between frames while the view moves (smoothed).</summary>
    internal double DirectXFrameMs => _dxFrameMs;
    private double _dxPause, _dxPauseBefore, _dxPauseSince;
    /// <summary>The longest time between two frames in the last seconds of moving.</summary>
    internal double LongestPauseMs => Math.Max(_dxPause, _dxPauseBefore);

    private void DxFrameRendered()
    {
        var now = _dxClock.Elapsed.TotalMilliseconds;
        if (_dxLastFrame >= 0 && now - _dxLastMove < 150)
        {
            var dt = now - _dxLastFrame;
            if (dt < 2000)
            {
                _dxFrameMs = _dxFrameMs <= 0 ? dt : _dxFrameMs * 0.7 + dt * 0.3;
                // The longest pause of the last few seconds: a short stop does not show in the average
                if (now - _dxPauseSince > 4000) (_dxPauseBefore, _dxPause, _dxPauseSince) = (_dxPause, 0, now);
                _dxPause = Math.Max(_dxPause, dt);
            }
            // Slower than about 20 frames a second with very many edges: from now on they rest while the view moves
            if (_dxFrameMs > 50 && EdgeSegmentCount > EdgesHiddenWhileMovingAbove) _dxEdgesTooSlow = true;
        }
        _dxLastFrame = now;
    }

    private void DxCameraMoving()
    {
        _dxLastMove = _dxClock.Elapsed.TotalMilliseconds;
        if (!_dxEdgesTooSlow || _dxEdges.Visibility != Visibility.Visible && !_dxEdgesHiddenForMove) return;
        if (!_dxEdgesHiddenForMove)
        {
            _dxEdges.Visibility = Visibility.Collapsed;
            _dxEdgesHiddenForMove = true;
        }
        _dxMoveTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(250),
            System.Windows.Threading.DispatcherPriority.Background, (_, _) =>
            {
                _dxMoveTimer!.Stop();
                if (System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed
                    || System.Windows.Input.Mouse.RightButton == System.Windows.Input.MouseButtonState.Pressed
                    || System.Windows.Input.Mouse.MiddleButton == System.Windows.Input.MouseButtonState.Pressed || _walking && _lookFrom is not null)
                {
                    _dxMoveTimer.Start(); // still moving
                    return;
                }
                _dxEdges.Visibility = Visibility.Visible;
                _dxEdgesHiddenForMove = false;
            }, Dispatcher);
        _dxMoveTimer.Stop();
        _dxMoveTimer.Start();
    }

    // ---------- Sections and plans ----------

    private readonly Dx.GroupModel3D _dxSections = new();
    private readonly Dx.GroupModel3D _dxDrawings = new();
    private readonly Dictionary<long, (string Key, Dx.GroupModel3D Group)> _dxDrawingCache = new();

    /// <summary>The section planes: a see-through fill and the outline (the arrows stay on the WPF view, on top).</summary>
    private void DxSyncSections()
    {
        if (!IsDirectX) return;
        if (!DxView.Items.Contains(_dxSections)) DxView.Items.Add(_dxSections);
        _dxSections.Children.Clear();
        foreach (var sec in _sections)
        {
            if (!sec.IsOn || sec.Outline.Length < 3) continue;
            bool active = ReferenceEquals(sec, _activeSection);
            var color = active ? SectionBlue : SectionGrey;
            var pos = new HelixToolkit.Vector3Collection(sec.Outline.Length);
            foreach (var p in sec.Outline) pos.Add(new Vector3((float)p.X, (float)p.Y, (float)p.Z));
            var idx = new HelixToolkit.IntCollection();
            for (int i = 1; i + 1 < sec.Outline.Length; i++) { idx.Add(0); idx.Add(i); idx.Add(i + 1); }
            var n = sec.Normal;
            var nor = new HelixToolkit.Vector3Collection(Enumerable.Repeat(new Vector3((float)n.X, (float)n.Y, (float)n.Z), pos.Count));
            var fillColor = Color.FromArgb(active ? (byte)0x2E : (byte)0x18, color.R, color.G, color.B);
            _dxSections.Children.Add(new Dx.MeshGeometryModel3D
            {
                Geometry = new DxGeometry.MeshGeometry3D { Positions = pos, Normals = nor, TriangleIndices = idx },
                Material = new Dx.PhongMaterial { DiffuseColor = ToColor4(fillColor), AmbientColor = ToColor4(fillColor), EmissiveColor = ToColor4(Color.FromArgb(0x30, color.R, color.G, color.B)) },
                CullMode = SharpDX.Direct3D11.CullMode.None,
                IsTransparent = true,
                IsHitTestVisible = false,
            });
            var lpos = new HelixToolkit.Vector3Collection(pos.Count * 2);
            var lidx = new HelixToolkit.IntCollection(pos.Count * 2);
            for (int i = 0; i < pos.Count; i++)
            {
                lidx.Add(lpos.Count); lpos.Add(pos[i]);
                lidx.Add(lpos.Count); lpos.Add(pos[(i + 1) % pos.Count]);
            }
            _dxSections.Children.Add(new Dx.LineGeometryModel3D
            {
                Geometry = new DxGeometry.LineGeometry3D { Positions = lpos, Indices = lidx },
                Color = color,
                Thickness = active ? 2 : 1,
                IsHitTestVisible = false,
            });
        }
    }

    /// <summary>
    /// The plans that are shown: a PDF page as a picture, and of a DWG/DXF its lines as real lines, about 1.3 pixels wide at any zoom,
    /// placed by the same transform as the WPF strips. Built once per plan (and again when its layers change).
    /// </summary>
    private void DxSyncDrawings()
    {
        if (!IsDirectX) return;
        if (!DxView.Items.Contains(_dxDrawings)) DxView.Items.Add(_dxDrawings);
        var shown = new List<Dx.Element3D>();
        foreach (var d in _drawings.Values)
        {
            if (!_drawingGroup.Children.Contains(d.Group)) continue;
            var hidden = d.Info.HiddenLayerSet;
            var key = string.Join("|", hidden.OrderBy(x => x, StringComparer.Ordinal)) + "#" + d.Info.Opacity.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            if (!_dxDrawingCache.TryGetValue(d.Info.Id, out var cached) || cached.Key != key)
            {
                cached = (key, d.IsPicture ? DxPlanPicture(d) : DxPlanLines(d, hidden));
                _dxDrawingCache[d.Info.Id] = cached;
            }
            cached.Group.Transform = d.Group.Transform;
            shown.Add(cached.Group);
        }
        foreach (var id in _dxDrawingCache.Keys.Where(id => !_drawings.ContainsKey(id)).ToList()) _dxDrawingCache.Remove(id);
        _dxDrawings.Children.Clear();
        foreach (var g in shown) _dxDrawings.Children.Add(g);
    }

    /// <summary>A PDF page: a rectangle with the page as its texture, in its own colours whatever the lights.</summary>
    private static Dx.GroupModel3D DxPlanPicture(LoadedDrawing d)
    {
        var im = d.Data.Image!;
        float w = (float)d.Data.Width, h = (float)d.Data.Height;
        var group = new Dx.GroupModel3D();
        group.Children.Add(new Dx.MeshGeometryModel3D
        {
            Geometry = new DxGeometry.MeshGeometry3D
            {
                Positions = new HelixToolkit.Vector3Collection { new Vector3(0, 0, 0), new Vector3(w, 0, 0), new Vector3(w, h, 0), new Vector3(0, h, 0) },
                Normals = new HelixToolkit.Vector3Collection(Enumerable.Repeat(new Vector3(0, 0, 1), 4)),
                TextureCoordinates = new HelixToolkit.Vector2Collection { new(0, 1), new(1, 1), new(1, 0), new(0, 0) },
                TriangleIndices = new HelixToolkit.IntCollection { 0, 1, 2, 0, 2, 3 },
            },
            Material = new Dx.DiffuseMaterial
            {
                DiffuseColor = new Color4(1f, 1f, 1f, (float)Math.Clamp(d.Info.Opacity, 0, 1)),
                DiffuseMap = new DxGeometry.TextureModel(im.Bgra, SharpDX.DXGI.Format.B8G8R8A8_UNorm, im.Width, im.Height),
                EnableUnLit = true,
            },
            CullMode = SharpDX.Direct3D11.CullMode.None,
            IsTransparent = true,
            DepthBias = -400,
            IsHitTestVisible = false,
        });
        return group;
    }

    private static Dx.GroupModel3D DxPlanLines(LoadedDrawing d, IReadOnlySet<string> hidden)
    {
        var group = new Dx.GroupModel3D();
        var data = d.Data;
        double ox = data.MinX, oy = data.MinY; // relative to the lower-left corner, as the WPF strips
        var alpha = (byte)Math.Round(255 * Math.Clamp(d.Info.Opacity, 0, 1));
        foreach (var byColor in data.Lines.Where(l => !hidden.Contains(data.Layers[l.Layer].Name)).GroupBy(l => (l.R, l.G, l.B)))
        {
            var pos = new HelixToolkit.Vector3Collection();
            var idx = new HelixToolkit.IntCollection();
            foreach (var line in byColor)
            {
                var p = line.Points;
                for (int i = 2; i < p.Length; i += 2)
                {
                    idx.Add(pos.Count); pos.Add(new Vector3((float)(p[i - 2] - ox), (float)(p[i - 1] - oy), 0));
                    idx.Add(pos.Count); pos.Add(new Vector3((float)(p[i] - ox), (float)(p[i + 1] - oy), 0));
                }
            }
            if (pos.Count == 0) continue;
            var c = PlanMesh.LineColor(byColor.Key.R, byColor.Key.G, byColor.Key.B);
            group.Children.Add(new Dx.LineGeometryModel3D
            {
                Geometry = new DxGeometry.LineGeometry3D { Positions = pos, Indices = idx },
                Color = Color.FromArgb(alpha, c.R, c.G, c.B),
                Thickness = 1.3,
                DepthBias = -400,
                IsHitTestVisible = false,
            });
        }
        return group;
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
