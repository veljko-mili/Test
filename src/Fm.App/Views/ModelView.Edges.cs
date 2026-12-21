using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using HelixToolkit.Wpf;

namespace Fm.App.Views;

/// <summary>Thin dark lines on the edges of the elements (like Revit), and the element under the mouse lit up.</summary>
public partial class ModelView
{
    /// <summary>Above this many elements the edges start switched off (they are drawn on the CPU).</summary>
    private const int EdgesAutoOffElements = 20000;

    private readonly Dictionary<GeometryModel3D, Point3D[]> _edges = new();
    private readonly LinesVisual3D _edgeLines = new() { Color = Color.FromRgb(0x2A, 0x2E, 0x33), Thickness = 1, DepthOffset = 1e-4 };
    private IReadOnlyList<ClipPlane> _appliedPlanes = Array.Empty<ClipPlane>();
    private CancellationTokenSource? _edgesCts;
    private bool _edgesBuilding;

    // Hover
    private int? _hoverLabel;
    private Point _hoverPos;
    private DispatcherTimer? _hoverTimer;
    private readonly Dictionary<Material, Material> _highlighted = new();

    // For tests
    internal int EdgeSegmentCount => _edgeLines.Points.Count / 2;
    internal bool IsBuildingEdges => _edgesBuilding;
    internal int? HoverLabel => _hoverLabel;

    private void InitEdges()
    {
        if (!IsDirectX) Viewport.Children.Add(_edgeLines);
        EdgeStrengthSlider.Value = _edgeStrength * 100;
        _edgeLines.Color = EdgeColor(_edgeStrength);
        Viewport.MouseLeave += (_, _) => SetHover(null);
    }

    private void ClearEdges()
    {
        _edgesCts?.Cancel();
        _edges.Clear();
        SetEdgePoints(new Point3DCollection());
        _appliedPlanes = Array.Empty<ClipPlane>();
        _hoverLabel = null;
    }

    /// <summary>After a model is loaded: edges on (unless the model is very large) and computed in the background.</summary>
    private void StartEdges(int elementCount)
    {
        if (elementCount > (IsDirectX ? 10 * EdgesAutoOffElements : EdgesAutoOffElements) && ShowEdgesBox.IsChecked == true)
        {
            ShowEdgesBox.IsChecked = false; // ShowEdges_Changed does nothing more while off
            StatusText.Text += $" · edges off for this large model ({elementCount:N0} elements); turn them on with Edges";
            return;
        }
        _edgesTask = ShowEdgesBox.IsChecked == true ? BuildEdgesAsync() : null;
    }

    private Task? _edgesTask;

    private async Task BuildEdgesAsync()
    {
        if (_edges.Count > 0 || _edgesBuilding) { RefreshEdges(); return; }
        var items = _originals.Where(kv => !_gridModels.Contains(kv.Key)).Select(kv => (Model: kv.Key, kv.Value.Mesh)).ToList();
        if (items.Count == 0) return;
        _edgesCts?.Cancel();
        var cts = _edgesCts = new CancellationTokenSource();
        _edgesBuilding = true;
        try
        {
            var found = await Task.Run(() =>
            {
                var list = new List<Point3D[]>(items.Count);
                foreach (var it in items)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    list.Add(EdgeFinder.Find(it.Mesh));
                }
                return list;
            }, cts.Token);
            if (cts.IsCancellationRequested) return;
            for (int i = 0; i < items.Count; i++)
                if (_originals.ContainsKey(items[i].Model)) _edges[items[i].Model] = found[i];
            RefreshEdges();
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_edgesCts, cts)) _edgesBuilding = false;
        }
    }

    /// <summary>Puts together the lines of what is shown: hidden and cut-away parts have none, cut parts are cut.</summary>
    private void RefreshEdges()
    {
        if (ShowEdgesBox.IsChecked != true || _edges.Count == 0)
        {
            if (_edgeLines.Points.Count > 0) SetEdgePoints(new Point3DCollection());
            return;
        }
        bool spaces = ShowSpacesBox.IsChecked == true;
        // The lines of each chunk together, so that DirectX can fade or leave out the edges of far and hidden chunks
        var byChunk = new Dictionary<Chunk, Point3DCollection>();
        var loose = new Point3DCollection();
        foreach (var (label, parts) in _parts)
        {
            if (IsHidden(label)) continue;
            if (!spaces && _model?.Elements.TryGetValue(label, out var el) == true && el.IfcType == "IFCSPACE") continue;
            foreach (var (gm, _) in parts)
            {
                if (_clippedOut.Contains(gm) || !_edges.TryGetValue(gm, out var segs)) continue;
                var into = loose;
                if (IsDirectX && _chunkOf.TryGetValue(gm, out var c) && !byChunk.TryGetValue(c, out into))
                    byChunk[c] = into = new Point3DCollection();
                if (_cutModels.Contains(gm)) EdgeFinder.ClipInto(segs, _appliedPlanes, into);
                else foreach (var p in segs) into.Add(p);
            }
        }
        if (!IsDirectX) { SetEdgePoints(loose); return; }
        var pts = new Point3DCollection(loose.Count + byChunk.Values.Sum(v => v.Count));
        var ranges = new List<(Chunk?, int, int)>();
        void Append(Chunk? c, Point3DCollection list)
        {
            int start = pts.Count;
            foreach (var p in list) pts.Add(p);
            ranges.Add((c, start, pts.Count));
        }
        Append(null, loose);
        foreach (var (c, list) in byChunk) Append(c, list);
        SetEdgePoints(pts, ranges);
    }

    // ---------- How strong the edges are ----------

    /// <summary>Edges of parts this big on the screen (pixels) or bigger are drawn in full; smaller ones fade.</summary>
    private const double EdgeFullPixels = 250;
    /// <summary>Parts smaller than this on the screen (pixels) have no edges.</summary>
    private const double EdgeNonePixels = 30;
    private static readonly Color EdgeDark = Color.FromRgb(0x2A, 0x2E, 0x33);
    private static readonly Color EdgeLight = Color.FromRgb(0xB4, 0xB9, 0xC0);

    /// <summary>The edge strength chosen with the slider (0 to 1); remembered while the program runs.</summary>
    private static double _edgeStrength = 0.8;
    internal double EdgeStrength => _edgeStrength;

    /// <summary>For tests: the chunks with edge lines, how many of them are drawn, and how many of those are lighter than full.</summary>
    internal (int Chunks, int Drawn, int Faded) EdgeStats
    {
        get
        {
            int n = 0, drawn = 0, faded = 0;
            foreach (var c in _chunks)
            {
                if (c.DxEdges is not { } l) continue;
                n++;
                if (l.Visibility != Visibility.Visible) continue;
                drawn++;
                if (l.Color != EdgeColor(1)) faded++;
            }
            return (n, drawn, faded);
        }
    }

    /// <summary>The colour of an edge line with this strength: dark at 1, light grey near 0.</summary>
    private static Color EdgeColor(double strength)
    {
        double t = Math.Clamp(strength, 0, 1);
        byte L(byte light, byte dark) => (byte)Math.Round(light + (dark - light) * t);
        return Color.FromRgb(L(EdgeLight.R, EdgeDark.R), L(EdgeLight.G, EdgeDark.G), L(EdgeLight.B, EdgeDark.B));
    }

    /// <summary>How strong the edges of a part this big on the screen are, before the slider: 1 near, 0 far.</summary>
    internal static double EdgeFade(double pixels) =>
        pixels < 0 ? 1 : Math.Clamp((pixels - EdgeNonePixels) / (EdgeFullPixels - EdgeNonePixels), 0, 1);

    /// <summary>The edges of one chunk: faded by distance and the slider, and none when the chunk is left out.</summary>
    private void ApplyEdgeLook(Chunk c)
    {
        if (c.DxEdges is not { } lines) return;
        double s = _edgeStrength * EdgeFade(c.Pixels);
        bool hide = s < 0.08 || _cullingOn && (c.TooSmall || c.Occluded);
        var v = hide ? Visibility.Collapsed : Visibility.Visible;
        if (lines.Visibility != v) lines.Visibility = v;
        if (hide) return;
        // A few steps only, so moving the view does not change hundreds of colours every frame
        var color = EdgeColor(Math.Round(s * 10) / 10);
        if (lines.Color != color) lines.Color = color;
    }

    /// <summary>Edges that are not in a chunk (DirectX), or all edges (WPF): only the slider.</summary>
    private void ApplyEdgeStrengthToLoose()
    {
        var color = EdgeColor(_edgeStrength);
        _edgeLines.Color = color;
        if (!IsDirectX) return;
        var chunked = _chunks.Select(c => c.DxEdges).Where(l => l is not null).ToHashSet();
        foreach (var m in _dxEdges.Children)
            if (m is HelixToolkit.Wpf.SharpDX.LineGeometryModel3D l && !chunked.Contains(l))
            {
                l.Color = color;
                l.Visibility = _edgeStrength < 0.08 ? Visibility.Collapsed : Visibility.Visible;
            }
    }

    internal void SetEdgeStrength(double strength)
    {
        _edgeStrength = Math.Clamp(strength, 0, 1);
        if (Math.Abs(EdgeStrengthSlider.Value - _edgeStrength * 100) > 0.5) EdgeStrengthSlider.Value = _edgeStrength * 100;
        foreach (var c in _chunks) ApplyEdgeLook(c);
        ApplyEdgeStrengthToLoose();
    }

    private void EdgeStrength_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        SetEdgeStrength(e.NewValue / 100);
    }

    private void ShowEdges_Changed(object sender, RoutedEventArgs e)
    {
        if (ShowEdgesBox.IsChecked == true && _model is not null) _ = BuildEdgesAsync();
        else RefreshEdges();
    }

    // ---------- Hover ----------

    /// <summary>The element under a resting mouse is lit up (checked shortly after the mouse stops, to stay smooth).</summary>
    private void HoverMouseMove(MouseEventArgs e)
    {
        if (_model is null) return;
        if (e.LeftButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed || e.MiddleButton == MouseButtonState.Pressed)
        {
            SetHover(null);
            return;
        }
        _hoverPos = e.GetPosition(Viewport.Viewport);
        _hoverTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Background, (_, _) =>
        {
            _hoverTimer!.Stop();
            if (Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed) return;
            SetHover(_boxStart is null && _dragSection is null ? HitTest(_hoverPos) : null);
        }, Dispatcher);
        _hoverTimer.Stop();
        _hoverTimer.Start();
    }

    internal void SetHover(int? label)
    {
        if (_hoverLabel == label) return;
        var old = _hoverLabel;
        _hoverLabel = label;
        if (old is { } o) ColorElement(o);
        if (label is { } l) ColorElement(l);
    }

    /// <summary>The same colour, lighter.</summary>
    private Material Highlighted(Material m)
    {
        if (_highlighted.TryGetValue(m, out var h)) return h;
        var c = m is DiffuseMaterial { Brush: SolidColorBrush b } ? b.Color : Color.FromRgb(0x90, 0x90, 0x90);
        static byte L(byte v) => (byte)(v + (255 - v) * 0.4);
        var lit = new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(Math.Max(c.A, (byte)0x60), L(c.R), L(c.G), L(c.B))));
        var group = new MaterialGroup();
        group.Children.Add(lit);
        group.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromArgb(0x30, 0x2F, 0x80, 0xFF))));
        group.Freeze();
        return _highlighted[m] = group;
    }
}
