using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Fm.App.Views;

/// <summary>
/// What WPF draws. Each element keeps its own GeometryModel3D (colour, selection, hiding and sections work on those),
/// but drawing thousands of separate objects is slow. So the parts are grouped into spatial chunks, and each chunk
/// is drawn as one mesh per material. When a part changes (colour, hidden, cut), only its chunk is merged again.
/// </summary>
public partial class ModelView
{
    // The graphics card draws many small chunks easily, and small chunks can be left out when far or hidden
    private int ChunkMaxParts => IsDirectX ? 60 : 250;
    private int ChunkMaxVertices => IsDirectX ? 20_000 : 60_000;

    private sealed class Chunk
    {
        public required List<GeometryModel3D> Parts { get; init; }
        public Model3DGroup Group { get; } = new();
        public bool Dirty;
        /// <summary>The chunk as drawn by DirectX (ModelView.DirectX.cs).</summary>
        public HelixToolkit.Wpf.SharpDX.GroupModel3D? DxGroup;
        /// <summary>Bounds of its shown parts (for picking).</summary>
        public Rect3D Bounds = Rect3D.Empty;
        public required Model3DGroup Layer { get; init; }
        /// <summary>The largest part of the chunk (the diagonal of its box): how big the chunk's things look on screen.</summary>
        public double MaxPartSize;
        /// <summary>Has selected or work-order-coloured parts: never left out because it is small.</summary>
        public bool Important;
        /// <summary>The same chunk, coarser, for far away (null when not worth it); and the full one.</summary>
        public HelixToolkit.Wpf.SharpDX.GroupModel3D? DxFull, DxCoarse;
        /// <summary>What the last culling decided (ModelView.Culling.cs).</summary>
        public bool TooSmall, Occluded, ShowsCoarse;
        public int FullTriangles, CoarseTriangles;
        /// <summary>How big the chunk's largest part looks on the screen, in pixels (-1: not known yet).</summary>
        public double Pixels = -1;
        /// <summary>How long a metre looks on the screen where the chunk is, in pixels (-1: not known yet).</summary>
        public double PixelsPerMetre = -1;
        /// <summary>The chunk's edge lines in DirectX (ModelView.Edges.cs).</summary>
        public HelixToolkit.Wpf.SharpDX.LineGeometryModel3D? DxEdges;
    }

    /// <summary>For each merged mesh: where each part's vertices start, and the parts (to know what was clicked).</summary>
    private sealed record MergedInfo(int[] Starts, GeometryModel3D[] Parts);

    private readonly Model3DGroup _display = new();
    private readonly Dictionary<Model3DGroup, Model3DGroup> _displayLayers = new();
    private readonly Dictionary<GeometryModel3D, Chunk> _chunkOf = new();
    private readonly List<Chunk> _dirtyChunks = new();
    private readonly Dictionary<MeshGeometry3D, MergedInfo> _merged = new();
    private readonly List<Chunk> _chunks = new();
    private bool _flushQueued;

    internal int DisplayMeshCount => _displayLayers.Values.Sum(l => l.Children.OfType<Model3DGroup>().Sum(c => c.Children.Count));
    internal int ScenePartCount => _parts.Values.Sum(p => p.Count);

    /// <summary>Groups the loaded parts into chunks and draws them (after a model is loaded).</summary>
    private void BuildDisplay()
    {
        ClearDisplay();
        var all = new Rect3D();
        foreach (var (_, box) in _originals.Values) all.Union(box);
        foreach (var layer in new[] { _opaque, _transparent, _spaces, _grids })
        {
            var shown = new Model3DGroup();
            _displayLayers[layer] = shown;
            DxAddLayer(shown);
            // Spatial order (Morton code of the part's centre), so a chunk is a compact piece of the building:
            // WPF's hit test then skips whole chunks by their bounds, and a change touches few chunks.
            // Parts of a similar size go together, so chunks of small things can be left out from far away.
            var parts = layer.Children.OfType<GeometryModel3D>()
                .Select(gm => (Gm: gm, Size: _originals.TryGetValue(gm, out var o) ? SizeClass(o.Box) : 3,
                               Key: _originals.TryGetValue(gm, out var o2) ? Morton(o2.Box, all) : 0UL))
                .OrderBy(x => x.Size).ThenBy(x => x.Key).Select(x => x.Gm).ToList();
            var current = new List<GeometryModel3D>();
            int vertices = 0;
            int currentClass = -1;
            foreach (var gm in parts)
            {
                var n = (gm.Geometry as MeshGeometry3D)?.Positions.Count ?? 0;
                var sizeClass = _originals.TryGetValue(gm, out var ob) ? SizeClass(ob.Box) : 3;
                if (current.Count > 0 && (current.Count >= ChunkMaxParts || vertices + n > ChunkMaxVertices || sizeClass != currentClass))
                {
                    AddChunk(shown, current);
                    current = new();
                    vertices = 0;
                }
                current.Add(gm);
                currentClass = sizeClass;
                vertices += n;
            }
            if (current.Count > 0) AddChunk(shown, current);
        }
        foreach (var c in _dirtyChunks) MergeChunk(c);
        _dirtyChunks.Clear();
        SyncDisplayLayers();
    }

    private void AddChunk(Model3DGroup layer, List<GeometryModel3D> parts)
    {
        var c = new Chunk { Parts = parts, Dirty = true, Layer = layer };
        foreach (var gm in parts)
            if (_originals.TryGetValue(gm, out var o)) c.MaxPartSize = Math.Max(c.MaxPartSize, Diagonal(o.Box));
        foreach (var gm in parts) _chunkOf[gm] = c;
        layer.Children.Add(c.Group);
        _chunks.Add(c);
        DxAddChunk(layer, c);
        _dirtyChunks.Add(c);
    }

    /// <summary>Draws the same layers as the scene has now (rooms and grids can be switched off), in the same order.</summary>
    private static double Diagonal(Rect3D b) => Math.Sqrt(b.SizeX * b.SizeX + b.SizeY * b.SizeY + b.SizeZ * b.SizeZ);

    /// <summary>0: smaller than 30 cm (fittings, sockets…), 1: up to 1 m, 2: up to 3 m, 3: larger (walls, slabs).</summary>
    private static int SizeClass(Rect3D b) => Diagonal(b) switch { < 0.3 => 0, < 1 => 1, < 3 => 2, _ => 3 };

    private void SyncDisplayLayers()
    {
        _display.Children.Clear();
        foreach (var layer in _root.Children.OfType<Model3DGroup>())
            if (_displayLayers.TryGetValue(layer, out var shown)) _display.Children.Add(shown);
        DxSyncLayers();
    }

    private void ClearDisplay()
    {
        _display.Children.Clear();
        _displayLayers.Clear();
        _chunkOf.Clear();
        _dirtyChunks.Clear();
        _merged.Clear();
        _chunks.Clear();
        DxClear();
    }

    /// <summary>A part changed (material or geometry): its chunk is merged again before the next frame.</summary>
    private void MarkDirty(GeometryModel3D gm)
    {
        if (!_chunkOf.TryGetValue(gm, out var c) || c.Dirty) return;
        c.Dirty = true;
        _dirtyChunks.Add(c);
        if (_flushQueued) return;
        _flushQueued = true;
        Dispatcher.BeginInvoke(FlushDisplay, System.Windows.Threading.DispatcherPriority.Render);
    }

    private void FlushDisplay()
    {
        _flushQueued = false;
        foreach (var c in _dirtyChunks) MergeChunk(c);
        _dirtyChunks.Clear();
    }

    /// <summary>Merges the visible parts of a chunk into one mesh per material.</summary>
    private void MergeChunk(Chunk c)
    {
        c.Dirty = false;
        foreach (var old in c.Group.Children.OfType<GeometryModel3D>())
            if (old.Geometry is MeshGeometry3D m) _merged.Remove(m);

        var byMaterial = new Dictionary<(Material, Material?), List<GeometryModel3D>>();
        var order = new List<(Material, Material?)>();
        var bounds = Rect3D.Empty;
        c.Important = false;
        foreach (var gm in c.Parts)
        {
            if (gm.Material is null || gm.Geometry is not MeshGeometry3D mesh) continue;
            if (IsHighlightMaterial(gm.Material)) c.Important = true;
            var key = (gm.Material, gm.BackMaterial);
            if (!byMaterial.TryGetValue(key, out var list)) { byMaterial[key] = list = new(); order.Add(key); }
            list.Add(gm);
            bounds.Union(mesh.Bounds);
        }
        c.Bounds = bounds;

        if (IsDirectX)
        {
            // The graphics card draws it; WPF keeps no merged copy
            c.Group.Children.Clear();
            DxMergeChunk(c, order.Select(k => (byMaterial[k], k.Item1, k.Item2)).ToList());
            return;
        }

        var children = new Model3DCollection(order.Count);
        foreach (var key in order)
        {
            var parts = byMaterial[key];
            var (mesh, starts) = parts.Count == 1 ? ((MeshGeometry3D)parts[0].Geometry, new[] { 0 }) : Merge(parts);
            _merged[mesh] = new MergedInfo(starts, parts.ToArray());
            children.Add(new GeometryModel3D(mesh, key.Item1) { BackMaterial = key.Item2 });
        }
        c.Group.Children = children;
    }

    private static (MeshGeometry3D Mesh, int[] Starts) Merge(List<GeometryModel3D> parts)
    {
        int nv = 0, ni = 0;
        foreach (var gm in parts)
        {
            var m = (MeshGeometry3D)gm.Geometry;
            nv += m.Positions.Count;
            ni += m.TriangleIndices.Count;
        }
        var pos = new Point3DCollection(nv);
        var nor = new Vector3DCollection(nv);
        var idx = new Int32Collection(ni);
        var starts = new int[parts.Count];
        for (int k = 0; k < parts.Count; k++)
        {
            var m = (MeshGeometry3D)parts[k].Geometry;
            int start = pos.Count;
            starts[k] = start;
            var p = m.Positions;
            var n = m.Normals;
            bool hasNormals = n is not null && n.Count == p.Count;
            for (int i = 0; i < p.Count; i++)
            {
                pos.Add(p[i]);
                nor.Add(hasNormals ? n![i] : new Vector3D(0, 0, 1));
            }
            var t = m.TriangleIndices;
            for (int i = 0; i < t.Count; i++) idx.Add(start + t[i]);
        }
        var mesh = new MeshGeometry3D { Positions = pos, Normals = nor, TriangleIndices = idx };
        mesh.Freeze();
        return (mesh, starts);
    }

    /// <summary>The element part under a hit (the hit is on a merged mesh, so the vertex tells which part it was).</summary>
    private GeometryModel3D? PartOf(RayMeshGeometry3DHitTestResult rm)
    {
        if (rm.ModelHit is GeometryModel3D direct && _labelByModel.ContainsKey(direct))
            return direct.Material is null ? null : direct;
        if (!_merged.TryGetValue(rm.MeshHit, out var info)) return null;
        int i = Array.BinarySearch(info.Starts, rm.VertexIndex1);
        if (i < 0) i = ~i - 1;
        if (i < 0 || i >= info.Parts.Length) return null;
        var gm = info.Parts[i];
        return gm.Material is null ? null : gm;
    }

    private static ulong Morton(Rect3D box, Rect3D all)
    {
        static ulong Spread(ulong v)
        {
            v &= 0x1FFFFF;
            v = (v | v << 32) & 0x1F00000000FFFFUL;
            v = (v | v << 16) & 0x1F0000FF0000FFUL;
            v = (v | v << 8) & 0x100F00F00F00F00FUL;
            v = (v | v << 4) & 0x10C30C30C30C30C3UL;
            v = (v | v << 2) & 0x1249249249249249UL;
            return v;
        }
        static ulong Q(double v, double min, double size) =>
            size <= 0 || !double.IsFinite(v) ? 0 : (ulong)Math.Clamp((v - min) / size * 2097151, 0, 2097151);
        if (box.IsEmpty || all.IsEmpty) return 0;
        var x = Q(box.X + box.SizeX / 2, all.X, all.SizeX);
        var y = Q(box.Y + box.SizeY / 2, all.Y, all.SizeY);
        var z = Q(box.Z + box.SizeZ / 2, all.Z, all.SizeZ);
        return Spread(x) | Spread(y) << 1 | Spread(z) << 2;
    }

    // ---------- While the view turns ----------
    private const int EdgesHiddenWhileMovingAbove = 100_000;
    private System.Windows.Threading.DispatcherTimer? _moveTimer;
    private bool _edgesHiddenForMove;

    /// <summary>Very many edge lines are recomputed for every frame: they are left out while the camera moves.</summary>
    private void CameraMoving()
    {
        if (IsDirectX) { DxCameraMoving(); return; }
        if (!_edgesHiddenForMove && EdgeSegmentCount > EdgesHiddenWhileMovingAbove && Viewport.Children.Contains(_edgeLines))
        {
            Viewport.Children.Remove(_edgeLines);
            _edgesHiddenForMove = true;
        }
        if (!_edgesHiddenForMove) return;
        _moveTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(250),
            System.Windows.Threading.DispatcherPriority.Background, (_, _) =>
            {
                _moveTimer!.Stop();
                if (System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed
                    || System.Windows.Input.Mouse.RightButton == System.Windows.Input.MouseButtonState.Pressed
                    || System.Windows.Input.Mouse.MiddleButton == System.Windows.Input.MouseButtonState.Pressed)
                {
                    _moveTimer.Start(); // still dragging
                    return;
                }
                if (!Viewport.Children.Contains(_edgeLines)) Viewport.Children.Add(_edgeLines);
                _edgesHiddenForMove = false;
            }, Dispatcher);
        _moveTimer.Stop();
        _moveTimer.Start();
    }
}
