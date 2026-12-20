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
        var pts = new Point3DCollection();
        foreach (var (label, parts) in _parts)
        {
            if (_hidden.Contains(label)) continue;
            if (!spaces && _model?.Elements.TryGetValue(label, out var el) == true && el.IfcType == "IFCSPACE") continue;
            foreach (var (gm, _) in parts)
            {
                if (_clippedOut.Contains(gm) || !_edges.TryGetValue(gm, out var segs)) continue;
                if (_cutModels.Contains(gm)) EdgeFinder.ClipInto(segs, _appliedPlanes, pts);
                else foreach (var p in segs) pts.Add(p);
            }
        }
        SetEdgePoints(pts);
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
