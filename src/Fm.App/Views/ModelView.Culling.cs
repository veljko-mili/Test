using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Fm.App.Views;

/// <summary>
/// Drawing less of a large model (DirectX only), decided per chunk each time the camera moves:
/// <list type="bullet">
/// <item>far and small: a chunk whose largest part would be a few pixels on screen is not drawn (fittings, sockets…);</item>
/// <item>far: a chunk whose parts are small on screen is drawn with the coarse copies of its complex parts;</item>
/// <item>hidden: a chunk completely behind walls and floors is not drawn. Large solid parts are drawn into a small
/// depth picture on the processor (in the background), and each chunk's box is checked against it.</item>
/// </list>
/// Selected elements and elements coloured for work orders are never left out for being small.
/// </summary>
public partial class ModelView
{
    private const double TooSmallPixels = 3;
    private const double CoarsePixels = 24;
    private const double OccluderMinSize = 2.0;        // m (diagonal): walls, slabs, roofs…
    private const int OccluderMaxTrianglesPerPart = 3000;
    private const int OccluderBudget = 200_000;         // triangles drawn into the depth picture
    private const int DepthWidth = 192;

    /// <summary>Coarse copies of complex parts (MeshSimplifier), for chunks seen from far away.</summary>
    private readonly Dictionary<GeometryModel3D, MeshGeometry3D> _coarse = new();
    private bool _cullingOn = true;
    private float[]? _occluders;                        // x, y, z of each triangle corner
    private bool _occludersDirty = true;
    private bool _occlusionRunning, _occlusionAgain, _occlusionQueued;
    private int _cullVersion;
    private double _occlusionMs;
    private (Point3D At, double Time) _occlusionFrom;
    private int _occluderTriangles;

    // For tests and the numbers on screen
    internal bool CullingOn => _cullingOn;
    internal (int Chunks, int Drawn, int TooSmall, int Occluded, int Coarse, long Triangles, long AllTriangles) CullingStats
    {
        get
        {
            int drawn = 0, small = 0, occluded = 0, coarse = 0;
            long tris = 0, all = 0;
            foreach (var c in _chunks)
            {
                all += c.FullTriangles;
                if (_cullingOn && c.TooSmall) { small++; continue; }
                if (_cullingOn && c.Occluded) { occluded++; continue; }
                drawn++;
                bool useCoarse = _cullingOn && c.ShowsCoarse && c.DxCoarse is { Children.Count: > 0 };
                if (useCoarse) coarse++;
                tris += useCoarse ? c.CoarseTriangles : c.FullTriangles;
            }
            return (_chunks.Count, drawn, small, occluded, coarse, tris, all);
        }
    }
    internal double OcclusionMs => _occlusionMs;

    /// <summary>Speed-ups on or off (to compare; on by default).</summary>
    internal void SetCulling(bool on)
    {
        _cullingOn = on;
        CullingBox.IsChecked = on;
        foreach (var c in _chunks) ApplyChunkCulling(c);
        if (on) CameraChangedForCulling();
        UpdateStats();
    }

    private void Culling_Click(object sender, RoutedEventArgs e) => SetCulling(CullingBox.IsChecked == true);

    // ---------- Small and far ----------

    private bool _cullingQueued;

    /// <summary>Once per frame, however many properties of the camera change for it.</summary>
    private void QueueCulling()
    {
        if (_cullingQueued) return;
        _cullingQueued = true;
        Dispatcher.BeginInvoke(() => { _cullingQueued = false; CameraChangedForCulling(); }, System.Windows.Threading.DispatcherPriority.Render);
    }

    private void CameraChangedForCulling()
    {
        if (!IsDirectX || _chunks.Count == 0) return;
        UpdateSizeCulling();
        RequestOcclusion();
    }

    /// <summary>How many pixels one metre is at a distance of one metre (perspective), or anywhere (orthographic).</summary>
    private (Point3D Position, bool Ortho, double PixelsPerMetre)? CullCamera()
    {
        double w = Viewport.ActualWidth;
        if (w < 10) return null;
        return Viewport.Camera switch
        {
            PerspectiveCamera p => (p.Position, false, w / (2 * Math.Tan(p.FieldOfView * Math.PI / 360))),
            OrthographicCamera o when o.Width > 1e-9 => (o.Position, true, w / o.Width),
            _ => null,
        };
    }

    private void UpdateSizeCulling()
    {
        if (CullCamera() is not { } cam) return;
        foreach (var c in _chunks)
        {
            if (c.Bounds.IsEmpty) continue;
            c.PixelsPerMetre = cam.Ortho ? cam.PixelsPerMetre : cam.PixelsPerMetre / Math.Max(Distance(c.Bounds, cam.Position), 0.01);
            double pixels = c.MaxPartSize * c.PixelsPerMetre;
            c.Pixels = pixels;
            c.TooSmall = !c.Important && pixels < TooSmallPixels;
            c.ShowsCoarse = !c.Important && pixels < CoarsePixels;
            ApplyChunkCulling(c);
        }
        UpdateStats();
    }

    private static double Distance(Rect3D b, Point3D p)
    {
        double dx = Math.Max(Math.Max(b.X - p.X, 0), p.X - (b.X + b.SizeX));
        double dy = Math.Max(Math.Max(b.Y - p.Y, 0), p.Y - (b.Y + b.SizeY));
        double dz = Math.Max(Math.Max(b.Z - p.Z, 0), p.Z - (b.Z + b.SizeZ));
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    /// <summary>Shows a chunk (full or coarse) or not, as the last culling decided.</summary>
    private void ApplyChunkCulling(Chunk c)
    {
        ApplyEdgeLook(c);
        if (c.DxGroup is null) return;
        bool hide = _cullingOn && (c.TooSmall || c.Occluded);
        var v = hide ? Visibility.Collapsed : Visibility.Visible;
        if (c.DxGroup.Visibility != v) c.DxGroup.Visibility = v;
        if (c.DxFull is null || c.DxCoarse is null) return;
        bool coarse = _cullingOn && c.ShowsCoarse && c.DxCoarse.Children.Count > 0;
        var fv = coarse ? Visibility.Collapsed : Visibility.Visible;
        var cv = coarse ? Visibility.Visible : Visibility.Collapsed;
        if (c.DxFull.Visibility != fv) c.DxFull.Visibility = fv;
        if (c.DxCoarse.Visibility != cv) c.DxCoarse.Visibility = cv;
    }

    /// <summary>A chunk was merged again (colour, hidden, cut): the large solid parts may have changed.</summary>
    private void ChunkMergedForCulling()
    {
        _occludersDirty = true;
        if (_occlusionQueued || !IsDirectX) return;
        _occlusionQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _occlusionQueued = false;
            CameraChangedForCulling();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>Selected, coloured for a work order, or under the mouse.</summary>
    private bool IsHighlightMaterial(Material m) =>
        ReferenceEquals(m, SelectedMaterial) || AlarmMaterials.ContainsValue(m) || _highlighted.ContainsValue(m);

    private void ClearCulling()
    {
        _occluders = null;
        _occludersDirty = true;
        _cullVersion++;
    }

    // ---------- Hidden behind walls and floors ----------

    private void RequestOcclusion()
    {
        if (!_cullingOn) return;
        if (_occlusionRunning) { _occlusionAgain = true; return; }
        _ = RunOcclusionAsync();
    }

    /// <summary>Works out which chunks are hidden, in the background; runs again if the camera moved meanwhile.</summary>
    internal async Task RunOcclusionAsync()
    {
        if (CullCamera() is not { } cam || Viewport.Camera is not ProjectionCamera pc) return;
        _occlusionRunning = true;
        _occlusionAgain = false;
        try
        {
            if (_occludersDirty || _occluders is null) CollectOccluders();
            var occluders = _occluders!;
            var version = _cullVersion;
            var chunks = _chunks.Where(c => !c.Bounds.IsEmpty).ToList();
            var boxes = chunks.Select(c => c.Bounds).ToArray();
            var view = new DepthView(pc.Position, pc.LookDirection, pc.UpDirection, cam.Ortho, cam.PixelsPerMetre,
                Viewport.ActualWidth, Viewport.ActualHeight);
            // While you move, what comes into sight a little later must not be left out: it would jump in at a corner
            var now = _dxClock.Elapsed.TotalSeconds;
            var step = pc.Position - _occlusionFrom.At;
            var seconds = now - _occlusionFrom.Time;
            _occlusionFrom = (pc.Position, now);
            DepthView? soon = null;
            if (seconds is > 0.001 and < 0.5 && step.Length is > 0.001 and < 5)
            {
                var ahead = step * (0.2 / seconds);
                if (ahead.Length > 1.5) ahead *= 1.5 / ahead.Length;
                soon = new DepthView(pc.Position + ahead, pc.LookDirection, pc.UpDirection, cam.Ortho, cam.PixelsPerMetre, Viewport.ActualWidth, Viewport.ActualHeight);
            }
            var sw = Stopwatch.StartNew();
            var hidden = await Task.Run(() =>
            {
                var h = OcclusionTest(occluders, boxes, view);
                if (soon is { } s)
                {
                    var later = OcclusionTest(occluders, boxes, s);
                    for (int i = 0; i < h.Length; i++) h[i] &= later[i];
                }
                return h;
            });
            _occlusionMs = sw.Elapsed.TotalMilliseconds;
            if (version != _cullVersion || !_cullingOn) return;
            for (int i = 0; i < chunks.Count; i++)
            {
                if (chunks[i].Occluded == hidden[i]) continue;
                chunks[i].Occluded = hidden[i];
                ApplyChunkCulling(chunks[i]);
            }
            UpdateStats();
        }
        finally
        {
            _occlusionRunning = false;
            if (_occlusionAgain && _cullingOn) RequestOcclusion();
        }
    }

    /// <summary>The triangles of the large solid parts that are shown (the largest first, up to the budget).</summary>
    private void CollectOccluders()
    {
        _occludersDirty = false;
        var parts = new List<(MeshGeometry3D Mesh, double Size)>();
        if (_displayLayers.TryGetValue(_opaque, out var opaqueLayer))
            foreach (var c in _chunks)
            {
                if (!ReferenceEquals(c.Layer, opaqueLayer) || c.MaxPartSize < OccluderMinSize) continue;
                foreach (var gm in c.Parts)
                {
                    if (gm.Material is null || gm.Geometry is not MeshGeometry3D mesh) continue;
                    if (mesh.TriangleIndices.Count / 3 > OccluderMaxTrianglesPerPart) continue;
                    var b = mesh.Bounds;
                    var size = Diagonal(b);
                    if (size >= OccluderMinSize) parts.Add((mesh, size));
                }
            }
        var list = new List<float>();
        int triangles = 0;
        foreach (var (mesh, _) in parts.OrderByDescending(p => p.Size))
        {
            var t = mesh.TriangleIndices;
            if (triangles + t.Count / 3 > OccluderBudget) continue;
            var p = mesh.Positions;
            for (int i = 0; i < t.Count - t.Count % 3; i++)
            {
                var v = p[t[i]];
                list.Add((float)v.X); list.Add((float)v.Y); list.Add((float)v.Z);
            }
            triangles += t.Count / 3;
        }
        _occluders = list.ToArray();
        _occluderTriangles = triangles;
    }

    /// <summary>The camera, for the small depth picture.</summary>
    internal readonly struct DepthView
    {
        public readonly double Px, Py, Pz, Fx, Fy, Fz, Rx, Ry, Rz, Ux, Uy, Uz, Scale;
        public readonly int W, H;
        public readonly bool Ortho;
        public const double Near = 0.05;

        public DepthView(Point3D pos, Vector3D look, Vector3D up, bool ortho, double pixelsPerMetre, double width, double height)
        {
            look.Normalize();
            var right = Vector3D.CrossProduct(look, up);
            if (right.LengthSquared < 1e-12) right = Vector3D.CrossProduct(look, new Vector3D(0, 1, 0));
            right.Normalize();
            var u = Vector3D.CrossProduct(right, look);
            (Px, Py, Pz) = (pos.X, pos.Y, pos.Z);
            (Fx, Fy, Fz) = (look.X, look.Y, look.Z);
            (Rx, Ry, Rz) = (right.X, right.Y, right.Z);
            (Ux, Uy, Uz) = (u.X, u.Y, u.Z);
            W = DepthWidth;
            H = Math.Max(8, (int)Math.Round(DepthWidth * height / Math.Max(1, width)));
            Scale = pixelsPerMetre * DepthWidth / Math.Max(1, width);
            Ortho = ortho;
        }

        /// <summary>Picture x, y and the depth along the view of a point.</summary>
        public void Project(double x, double y, double z, out double sx, out double sy, out double depth)
        {
            double dx = x - Px, dy = y - Py, dz = z - Pz;
            depth = dx * Fx + dy * Fy + dz * Fz;
            double vx = dx * Rx + dy * Ry + dz * Rz, vy = dx * Ux + dy * Uy + dz * Uz;
            double k = Ortho ? Scale : Scale / Math.Max(depth, 1e-6);
            sx = W / 2.0 + vx * k;
            sy = H / 2.0 - vy * k;
        }
    }

    /// <summary>For each box: true when it is completely behind the occluders.</summary>
    internal static bool[] OcclusionTest(float[] tris, Rect3D[] boxes, DepthView v)
    {
        int w = v.W, h = v.H;
        bool ortho = v.Ortho;
        // The triangles are shared among a few threads, each with a picture of its own; then the nearest depth counts
        int all = tris.Length / 9, workers = all < 20_000 ? 1 : Math.Clamp(Environment.ProcessorCount - 2, 1, 6);
        var pictures = new float[workers][];
        if (workers == 1) pictures[0] = Draw(0, all);
        else Parallel.For(0, workers, k => pictures[k] = Draw((int)((long)all * k / workers), (int)((long)all * (k + 1) / workers)));
        var depth = pictures[0];
        for (int k = 1; k < workers; k++)
            for (int i = 0; i < depth.Length; i++)
                if (pictures[k][i] < depth[i]) depth[i] = pictures[k][i];

        float[] Draw(int first, int end)
        {
        var depth = new float[w * h];
        Array.Fill(depth, float.PositiveInfinity);
        for (int t = first * 9; t < end * 9; t += 9)
        {
            v.Project(tris[t], tris[t + 1], tris[t + 2], out var x0, out var y0, out var z0);
            v.Project(tris[t + 3], tris[t + 4], tris[t + 5], out var x1, out var y1, out var z1);
            v.Project(tris[t + 6], tris[t + 7], tris[t + 8], out var x2, out var y2, out var z2);
            if (!ortho && (z0 < DepthView.Near || z1 < DepthView.Near || z2 < DepthView.Near)) continue; // crosses the eye: left out
            int minX = Math.Max(0, (int)Math.Floor(Math.Min(x0, Math.Min(x1, x2))));
            int maxX = Math.Min(w - 1, (int)Math.Ceiling(Math.Max(x0, Math.Max(x1, x2))));
            int minY = Math.Max(0, (int)Math.Floor(Math.Min(y0, Math.Min(y1, y2))));
            int maxY = Math.Min(h - 1, (int)Math.Ceiling(Math.Max(y0, Math.Max(y1, y2))));
            if (minX > maxX || minY > maxY) continue;
            double area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
            if (Math.Abs(area) < 1e-9) continue;
            // Depth varies linearly in the picture as 1/depth (perspective) or as depth (orthographic)
            double q0 = ortho ? z0 : 1 / z0, q1 = ortho ? z1 : 1 / z1, q2 = ortho ? z2 : 1 / z2;
            double inv = 1 / area;
            for (int py = minY; py <= maxY; py++)
            {
                double cy = py + 0.5;
                for (int px = minX; px <= maxX; px++)
                {
                    double cx = px + 0.5;
                    double b0 = ((x1 - cx) * (y2 - cy) - (x2 - cx) * (y1 - cy)) * inv;
                    double b1 = ((x2 - cx) * (y0 - cy) - (x0 - cx) * (y2 - cy)) * inv;
                    double b2 = 1 - b0 - b1;
                    if (b0 < 0 || b1 < 0 || b2 < 0) continue; // the centre of the pixel is not inside
                    double q = b0 * q0 + b1 * q1 + b2 * q2;
                    float d = (float)(ortho ? q : 1 / q);
                    int i = py * w + px;
                    if (d < depth[i]) depth[i] = d;
                }
            }
        }
        return depth;
        }

        // Coarser pictures with the farthest depth of each 2×2 square: a box is checked on a few pixels
        var levels = new List<(float[] D, int W, int H)> { (depth, w, h) };
        while (levels[^1].W > 4 && levels[^1].H > 4)
        {
            var (d, lw, lh) = levels[^1];
            int nw = (lw + 1) / 2, nh = (lh + 1) / 2;
            var n = new float[nw * nh];
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++)
                {
                    float m = 0;
                    for (int yy = 2 * y; yy < Math.Min(lh, 2 * y + 2); yy++)
                        for (int xx = 2 * x; xx < Math.Min(lw, 2 * x + 2); xx++)
                            m = Math.Max(m, d[yy * lw + xx]);
                    n[y * nw + x] = m;
                }
            levels.Add((n, nw, nh));
        }

        var hidden = new bool[boxes.Length];
        for (int b = 0; b < boxes.Length; b++)
        {
            var box = boxes[b];
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue, near = double.MaxValue;
            bool behindEye = false;
            for (int k = 0; k < 8; k++)
            {
                v.Project((k & 1) == 0 ? box.X : box.X + box.SizeX, (k & 2) == 0 ? box.Y : box.Y + box.SizeY,
                          (k & 4) == 0 ? box.Z : box.Z + box.SizeZ, out var sx, out var sy, out var sz);
                if (!ortho && sz < DepthView.Near) { behindEye = true; break; }
                minX = Math.Min(minX, sx); maxX = Math.Max(maxX, sx);
                minY = Math.Min(minY, sy); maxY = Math.Max(maxY, sy);
                near = Math.Min(near, sz);
            }
            if (behindEye) continue; // around the eye: drawn
            int x0 = Math.Max(0, (int)Math.Floor(minX) - 1), x1 = Math.Min(w - 1, (int)Math.Ceiling(maxX) + 1);
            int y0 = Math.Max(0, (int)Math.Floor(minY) - 1), y1 = Math.Min(h - 1, (int)Math.Ceiling(maxY) + 1);
            if (x0 > x1 || y0 > y1) continue; // outside the view: the graphics card leaves it out anyway
            int level = 0;
            while (level < levels.Count - 1 && Math.Max(x1 - x0, y1 - y0) >> level > 4) level++;
            var (ld, lw2, _) = levels[level];
            bool visible = false;
            for (int y = y0 >> level; y <= y1 >> level && !visible; y++)
                for (int x = x0 >> level; x <= x1 >> level; x++)
                    if (ld[y * lw2 + x] >= near) { visible = true; break; }
            hidden[b] = !visible;
        }
        return hidden;
    }

    // ---------- Numbers on screen ----------

    private System.Windows.Threading.DispatcherTimer? _statsTimer;

    private void ShowStats_Changed(object sender, RoutedEventArgs e)
    {
        bool on = ShowStatsBox.IsChecked == true;
        StatsPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on)
        {
            _statsTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(500),
                System.Windows.Threading.DispatcherPriority.Background, (_, _) => UpdateStats(), Dispatcher);
            _statsTimer.Start();
        }
        else _statsTimer?.Stop();
        UpdateStats();
    }

    private void UpdateStats()
    {
        if (StatsPanel.Visibility != Visibility.Visible) return;
        if (!IsDirectX)
        {
            StatsText.Text = "Drawn by WPF (FM_RENDERER=wpf): no numbers.";
            return;
        }
        var s = CullingStats;
        bool moving = _dxClock.Elapsed.TotalMilliseconds - _dxLastMove < 1000;
        var fps = _dxFrameMs > 0 ? $"{1000 / _dxFrameMs:0} fps, longest pause {LongestPauseMs:0} ms" + (moving ? "" : " (last move)") : "move the view to measure";
        StatsText.Text = $"{fps}\n"
            + $"Drawn: {s.Drawn} of {s.Chunks} pieces · {s.Triangles / 1000.0:0}k of {s.AllTriangles / 1000.0:0}k triangles\n"
            + $"Left out: {s.TooSmall} far and small · {s.Occluded} hidden behind others\n"
            + $"Simplified (far): {s.Coarse}\nHidden check {_occlusionMs:0} ms ({_occluderTriangles / 1000.0:0}k triangles)";
    }
}
