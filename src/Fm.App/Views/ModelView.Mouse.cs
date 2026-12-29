using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Fm.Core;
using Fm.Ifc;
using HelixToolkit.Wpf;

namespace Fm.App.Views;

/// <summary>
/// The mouse as in Revit: left drag rotates, right drag (or the wheel button) pans, Shift + right drag rotates,
/// Shift + left drag selects with a box, a right click opens Hide / Isolate / Show all / Select similar.
/// </summary>
public partial class ModelView
{
    private readonly HashSet<int> _hidden = new();
    /// <summary>Positions of the models switched off in the Models tab (see <see cref="ModelSet"/>).</summary>
    private readonly HashSet<int> _hiddenModels = new();

    private bool IsHidden(int label) => _hidden.Contains(label) || (_hiddenModels.Count > 0 && _hiddenModels.Contains(ModelSet.IndexOf(label)));
    private Point? _boxStart;
    private Point? _rightDown;

    // For tests
    internal IReadOnlyCollection<int> HiddenElements => _hidden;
    internal int PartCountOf(int label) => _parts.TryGetValue(label, out var p) ? p.Count : 0;
    internal void ClearSelection_ForTests() => ClearSelection();

    private void InitMouse()
    {
        Viewport.RotateGesture = new MouseGesture(MouseAction.LeftClick);
        Viewport.RotateGesture2 = new MouseGesture(MouseAction.RightClick, ModifierKeys.Shift);
        Viewport.PanGesture = new MouseGesture(MouseAction.RightClick);
        Viewport.PanGesture2 = new MouseGesture(MouseAction.MiddleClick);
        Viewport.PreviewMouseRightButtonDown += (_, e) =>
        {
            _rightDown = e.GetPosition(Viewport);
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) PivotAtMouse(e.GetPosition(Viewport.Viewport)); // Shift + right drag rotates too
            else PanDepthAtMouse(e.GetPosition(Viewport.Viewport));
        };
        Viewport.PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) PanDepthAtMouse(e.GetPosition(Viewport.Viewport)); };
        Viewport.PreviewMouseWheel += Viewport_Wheel;
        Viewport.PreviewMouseRightButtonUp += Viewport_RightUp;
    }

    // ---------- Box selection ----------

    /// <summary>Shift + left button starts a selection box. Returns true when the press was used.</summary>
    private bool BoxMouseDown(MouseButtonEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || _model is null || IsAligning || IsOrderFormOpen || SectionButton.IsChecked == true) return false;
        _boxStart = e.GetPosition(SelectOverlay);
        UpdateBox(_boxStart.Value);
        SelectBox.Visibility = Visibility.Visible;
        Viewport.CaptureMouse();
        e.Handled = true; // no rotation
        return true;
    }

    private bool BoxMouseMove(MouseEventArgs e)
    {
        if (_boxStart is null) return false;
        UpdateBox(e.GetPosition(SelectOverlay));
        e.Handled = true;
        return true;
    }

    private void UpdateBox(Point to)
    {
        var from = _boxStart!.Value;
        var r = new Rect(from, to);
        Canvas.SetLeft(SelectBox, r.X);
        Canvas.SetTop(SelectBox, r.Y);
        SelectBox.Width = r.Width;
        SelectBox.Height = r.Height;
        // Left to right: only elements fully inside (solid line). Right to left: also those it touches (dashed).
        bool crossing = to.X < from.X;
        SelectBox.StrokeDashArray = crossing ? new DoubleCollection { 4, 3 } : null;
    }

    private bool BoxMouseUp(MouseButtonEventArgs e)
    {
        if (_boxStart is not { } start) return false;
        _boxStart = null;
        SelectBox.Visibility = Visibility.Collapsed;
        Viewport.ReleaseMouseCapture();
        var end = e.GetPosition(SelectOverlay);
        var offset = SelectOverlay.TranslatePoint(new Point(0, 0), Viewport.Viewport);
        var rect = new Rect(start + (Vector)offset, end + (Vector)offset);
        if (rect.Width < 3 && rect.Height < 3) return true;
        var labels = ElementsInBox(rect, crossing: end.X < start.X);
        bool add = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || IsPicking;
        SetSelection(labels, add);
        StatusText.Text = $"{Plural(labels.Count, "element")} in the box · {Plural(_selection.Count, "element")} selected";
        if (labels.Count > 0) RightTabs.SelectedItem = PropertiesTab;
        e.Handled = true;
        return true;
    }

    /// <summary>
    /// Elements in a rectangle of the view. Window (crossing = false): the whole element must be inside.
    /// Crossing: an element counts when any of its edges is inside or crosses the rectangle.
    /// </summary>
    internal List<int> ElementsInBox(Rect rect, bool crossing)
    {
        var m = Viewport3DHelper.GetTotalTransform(Viewport.Viewport);
        var result = new List<int>();
        bool spaces = ShowSpacesBox.IsChecked == true, grids = ShowGridsBox.IsChecked == true;
        foreach (var (label, parts) in _parts)
        {
            if (IsHidden(label)) continue;
            var type = _model?.Elements.TryGetValue(label, out var el) == true ? el.IfcType : null;
            if (type == "IFCSPACE" && !spaces) continue;
            if (type == "IFCGRID" && !grids) continue;

            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            bool any = false, touches = false;
            var projected = new List<(Point[] Pts, Int32Collection Idx)>();
            foreach (var (gm, _) in parts)
            {
                if (gm.Material is null || gm.Geometry is not MeshGeometry3D mesh) continue;
                var pts = new Point[mesh.Positions.Count];
                for (int i = 0; i < pts.Length; i++)
                {
                    var p = mesh.Positions[i];
                    var q = m.Transform(new Point4D(p.X, p.Y, p.Z, 1));
                    if (q.W <= 1e-9) { pts[i] = new Point(double.NaN, double.NaN); continue; } // behind the camera
                    var s = new Point(q.X / q.W, q.Y / q.W);
                    pts[i] = s;
                    any = true;
                    minX = Math.Min(minX, s.X); maxX = Math.Max(maxX, s.X);
                    minY = Math.Min(minY, s.Y); maxY = Math.Max(maxY, s.Y);
                    if (!touches && rect.Contains(s)) touches = true;
                }
                projected.Add((pts, mesh.TriangleIndices));
            }
            if (!any) continue;
            var box = new Rect(minX, minY, maxX - minX, maxY - minY);
            if (!crossing)
            {
                if (rect.Contains(box)) result.Add(label);
                continue;
            }
            if (!touches && box.IntersectsWith(rect))
                touches = projected.Any(pp => TrianglesCross(pp.Pts, pp.Idx, rect)) || box.Contains(rect) && CoversCenter(label, rect);
            if (touches) result.Add(label);
        }
        return result;
    }

    private static bool TrianglesCross(Point[] pts, Int32Collection idx, Rect r)
    {
        for (int i = 0; i + 2 < idx.Count; i += 3)
            for (int k = 0; k < 3; k++)
            {
                var a = pts[idx[i + k]];
                var b = pts[idx[i + (k + 1) % 3]];
                if (double.IsNaN(a.X) || double.IsNaN(b.X)) continue;
                if (SegmentHitsRect(a, b, r)) return true;
            }
        return false;
    }

    /// <summary>Liang–Barsky: does the segment touch the rectangle?</summary>
    private static bool SegmentHitsRect(Point a, Point b, Rect r)
    {
        double t0 = 0, t1 = 1, dx = b.X - a.X, dy = b.Y - a.Y;
        foreach (var (p, q) in new[] { (-dx, a.X - r.Left), (dx, r.Right - a.X), (-dy, a.Y - r.Top), (dy, r.Bottom - a.Y) })
        {
            if (Math.Abs(p) < 1e-12) { if (q < 0) return false; continue; }
            var t = q / p;
            if (p < 0) { if (t > t1) return false; if (t > t0) t0 = t; }
            else { if (t < t0) return false; if (t < t1) t1 = t; }
        }
        return true;
    }

    /// <summary>A box drawn inside one big face (e.g. a wall seen up close) touches that element.</summary>
    private bool CoversCenter(int label, Rect r) =>
        HitTest(new Point(r.X + r.Width / 2, r.Y + r.Height / 2)) == label;

    // ---------- Right click menu ----------

    private void Viewport_RightUp(object sender, MouseButtonEventArgs e)
    {
        if (_rightDown is not { } down) return;
        _rightDown = null;
        if ((e.GetPosition(Viewport) - down).Length > 4 || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return; // it was a pan / rotation
        if (_model is null) return;
        var hit = HitTest(e.GetPosition(Viewport.Viewport));
        if (IsOrderFormOpen) return;
        var place = Pick(e.GetPosition(Viewport.Viewport));
        if (hit is { } l && !_selection.Contains(l)) SelectOnly(l);
        // Opened after Helix has finished handling the button
        Dispatcher.BeginInvoke(() => BuildContextMenu(place).IsOpen = true, System.Windows.Threading.DispatcherPriority.Input);
    }

    internal ContextMenu BuildContextMenu(ModelHit? place = null)
    {
        var menu = new ContextMenu { PlacementTarget = Viewport, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        bool any = _selection.Count > 0;
        if (place is not null && !IsPicking)
        {
            menu.Items.Add(Item("New work order here…", null, true, () => NewOrderAt(place)));
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(Item("Hide", "H", any, HideSelected));
        menu.Items.Add(Item("Isolate", "I", any, IsolateSelected));
        menu.Items.Add(Item(_hidden.Count > 0 ? $"Show all ({_hidden.Count} hidden)" : "Show all", null, _hidden.Count > 0, ShowAllElements));
        menu.Items.Add(new Separator());
        var types = _model is null ? new List<string>() :
            _selection.Select(l => _model.RevitType(l)?.Name).OfType<string>().Distinct().Take(3).ToList();
        var similar = types.Count == 1 ? $"Select similar ({types[0]})" : "Select similar";
        var simItem = Item(similar, null, types.Count > 0, SelectSimilar);
        if (any && types.Count == 0) simItem.ToolTip = "The selected element has no Revit type in the IFC.";
        ToolTipService.SetShowOnDisabled(simItem, true);
        menu.Items.Add(simItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Zoom to selection", "Space", any, FitSmart));
        return menu;

        static MenuItem Item(string header, string? key, bool enabled, Action action)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled, InputGestureText = key ?? "" };
            mi.Click += (_, _) => action();
            return mi;
        }
    }

    private async void NewOrderAt(ModelHit hit)
    {
        var el = _labelByModel.TryGetValue(hit.Part, out var label) ? _model?.Find(label) : null;
        StartOrderForm(new WorkOrder());
        var n = hit.Normal;
        if (Viewport.Camera is ProjectionCamera cam && Vector3D.DotProduct(n, cam.LookDirection) > 0) n = -n;
        await PutPinAsync(hit.Point, LevelOf(el, hit.Point.Z), el, look: false, inFront: hit.Point + n * 0.15);
    }

    internal void HideSelected()
    {
        if (_selection.Count == 0) return;
        using var step = _vm?.Undo.Group($"Hide {Look.Count(_selection.Count, "element")}");
        foreach (var l in _selection) _hidden.Add(l);
        ClearSelection();
        HiddenChanged();
    }

    internal void IsolateSelected()
    {
        if (_selection.Count == 0) return;
        _hidden.Clear();
        foreach (var l in _parts.Keys)
            if (!_selection.Contains(l)) _hidden.Add(l);
        HiddenChanged();
    }

    internal void ShowAllElements()
    {
        if (_hidden.Count == 0) return;
        _hidden.Clear();
        HiddenChanged();
    }

    internal void SelectSimilar()
    {
        if (_model is null || _selection.Count == 0) return;
        var labels = _model.SameType(_selection).Where(l => !IsHidden(l)).ToList();
        if (labels.Count == 0) return;
        SetSelection(labels);
        var name = _model.RevitType(labels[0])?.Name;
        StatusText.Text = $"{Plural(labels.Count, "element")} of type {name}";
    }

    private int[] _hiddenBefore = Array.Empty<int>();

    private void HiddenChanged()
    {
        var (before, now) = (_hiddenBefore, _hidden.ToArray());
        _hiddenBefore = now;
        if (before.Length != now.Length || !_hidden.SetEquals(before))
        {
            void Hide(int[] labels)
            {
                _hidden.Clear();
                _hidden.UnionWith(labels);
                HiddenChanged();
            }
            _vm?.Undo.PushView(now.Length == 0 ? "Show all" : now.Length > before.Length ? "Hide elements" : "Show elements", () => Hide(before), () => Hide(now));
        }
        Recolor();
        RefreshEdges();
        SyncHidden();
        ShowHiddenStatus();
    }

    /// <summary>"3 categories hidden" when whole branches of the tree are hidden, otherwise the number of elements.</summary>
    private void ShowHiddenStatus()
    {
        HiddenStatus.Visibility = _hidden.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var whole = _treeRoots.Where(n => n.IsHidden).ToList();
        bool all = whole.Count > 0 && whole.Sum(n => n.Elements().Count(e => _hidden.Contains(e.Label))) == _hidden.Count;
        HiddenRun.Text = !all ? $"{Look.Count(_hidden.Count, "element")} hidden"
            : _treeMode == TreeMode.Sets ? $"{Look.Count(_hidden.Count, "element")} hidden"
            : TreeByCategory ? $"{Look.Count(whole.Count, "category", "categories")} hidden"
            : $"{Look.Count(whole.Count, _files.Count > 1 ? "model" : "level")} hidden";
    }

    private void ShowAll_Click(object sender, RoutedEventArgs e) => ShowAllElements();

    private void ClearHidden()
    {
        _hidden.Clear();
        HiddenStatus.Visibility = Visibility.Collapsed;
    }

    /// <summary>H hides, I isolates (like Revit's HH / HI), when the 3D view has the keyboard.</summary>
    internal bool HandleKey(Key key)
    {
        switch (key)
        {
            case Key.H when _selection.Count > 0: HideSelected(); return true;
            case Key.I when _selection.Count > 0: IsolateSelected(); return true;
            default: return false;
        }
    }
}
