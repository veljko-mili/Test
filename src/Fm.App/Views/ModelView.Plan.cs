using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Fm.Core;
using Fm.Ifc;
using HelixToolkit.Wpf;

namespace Fm.App.Views;

/// <summary>
/// "Plan + 3D": the floor plan of a level next to the 3D view. The same places, work orders (pins) and selection are in
/// both; the plan shows where the 3D view looks from.
/// </summary>
public partial class ModelView
{
    private readonly Dictionary<string, Task<PlanData>> _plans = new();
    private GridLength _treeWidth = new(270);
    private string? _viewHint;
    private PlanPin? _draftPin;
    private bool _fillingSplitLevels, _pinsQueued;

    /// <summary>The level of the plan next to the 3D view; null when only 3D is shown.</summary>
    private string? SplitLevel => IsSplit ? SplitLevelBox.SelectedItem as string : null;
    internal bool IsSplit => SplitButton.IsChecked == true;

    private static readonly Dictionary<Priority, Brush> PinColors = new()
    {
        [Priority.Urgent] = PinBrush(0xC6, 0x28, 0x28),
        [Priority.High] = PinBrush(0xC2, 0x60, 0x0B),
        [Priority.Medium] = PinBrush(0x6B, 0x7A, 0x8D),
        [Priority.Low] = PinBrush(0x9A, 0xA7, 0xB5),
    };
    private static readonly Brush DraftColor = PinBrush(0xF2, 0x8C, 0x28);

    private static Brush PinBrush(byte r, byte g, byte b)
    {
        var x = new SolidColorBrush(Color.FromRgb(r, g, b));
        x.Freeze();
        return x;
    }

    private void InitPlan()
    {
        Plan.PlaceClicked += PlanClicked;
        Plan.PinClicked += PinClicked;
        Plan.PlaceRightClicked += PlanRightClicked;
        Plan.DotClicked += i => GoToStep(i);
        Pins3D.DotClicked += i => GoToStep(i);
        Plan.ViewChanged += PlaceRoomEditor;
        Pins3D.PinClicked += PinClicked;
        // A step sets the position, the direction… of the camera one after the other: the plan follows once per frame
        Viewport.CameraChanged += (_, _) => { if (IsSplit) PlacePins(); };
        Viewport.SizeChanged += (_, _) => { if (IsSplit) PlacePins(); };
    }

    private void ClearPlans()
    {
        _plans.Clear();
        ForgetLevels();
        _rooms.Clear();
        _draftPin = null;
        SetRenaming(false);
        CloseOrderForm();
        Plan.Choose(Array.Empty<int>(), null);
        Plan.Show(null, fit: false);
        Plan.ShowPins(Array.Empty<PlanPin>());
        Pins3D.Show(new(), new(), null);
    }

    // ---------- Levels and coordinates ----------

    /// <summary>Places are saved in the coordinates of the IFC files; the 3D view is shifted near zero.</summary>
    private OrderPlace ToPlace(Point3D p, string? level, string? room) => new(p.X + _offset.X, p.Y + _offset.Y, p.Z + _offset.Z, level, room);
    private Point3D FromPlace(OrderPlace p) => new(p.X - _offset.X, p.Y - _offset.Y, p.Z - _offset.Z);

    // ---------- The plan ----------

    private Task<PlanData> PlanOf(string level)
    {
        var key = $"{level}|{PlanCutHeight}|{string.Join(",", _hiddenModels.OrderBy(i => i))}";
        if (_plans.TryGetValue(key, out var ready)) return ready;
        var parts = new List<(ElementInfo, MeshGeometry3D, Rect3D)>(_originals.Count);
        foreach (var (gm, o) in _originals)
            if (_labelByModel.TryGetValue(gm, out var label) && !_hiddenModels.Contains(ModelSet.IndexOf(label)) && _model?.Find(label) is { } el)
                parts.Add((el, o.Mesh, o.Box));
        double floor = FloorOf(level), cut = PlanCutHeight;
        return _plans[key] = Task.Run(() => PlanData.Build(level, floor, cut, parts));
    }

    /// <summary>For tests: the plan is there and shown.</summary>
    internal bool IsPlanShown => IsSplit && Plan.Data is { } d && d.Level == SplitLevel;

    private async void ShowPlan(bool fit)
    {
        if (SplitLevel is not { } level || _model is not { } model) return;
        PlanBusy.Visibility = Visibility.Visible;
        try
        {
            var data = await PlanOf(level);
            if (!ReferenceEquals(model, _model) || SplitLevel != level) return;
            Plan.Show(data, fit || Plan.Data is null);
            PlanEmpty.Visibility = data.Elements.Count + data.Lower.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SyncPlanDrawings();
            SyncPlanChosen();
            RefreshPins();
            SyncPlanCamera();
            SyncOrderRooms(data);
            if (_draftPin is { } pin && SameFloor(pin.Level, level)) Plan.Reveal(new Point(pin.At.X, pin.At.Y));
        }
        catch (Exception ex) { StatusText.Text = "The floor plan could not be made: " + ex.Message; }
        finally { if (SplitLevel == level || !IsSplit) PlanBusy.Visibility = Visibility.Collapsed; }
    }

    private void Split_Changed(object sender, RoutedEventArgs e)
    {
        bool on = SplitButton.IsChecked == true;
        if (on && _model is null)
        {
            SplitButton.IsChecked = false;
            StatusText.Text = "Load a model first.";
            return;
        }
        if (on)
        {
            PlanViewButton.IsChecked = false;
            _treeWidth = TreeColumn.Width;
            _viewHint ??= HintText.Text;
            TreeColumn.MinWidth = 0;
            TreeColumn.Width = TreeSplitter.Width = new GridLength(0);
            PlanColumn.Width = new GridLength(1, GridUnitType.Star);
            PlanColumn.MinWidth = 220;
            PlanSplitter.Width = new GridLength(4);
            FillSplitLevels();
        }
        else
        {
            SetRenaming(false);
            if (IsOrderFormOpen) CloseOrderForm();
            TreeColumn.Width = _treeWidth;
            TreeColumn.MinWidth = 200;
            TreeSplitter.Width = new GridLength(4);
            PlanColumn.MinWidth = 0;
            PlanColumn.Width = PlanSplitter.Width = new GridLength(0);
        }
        ViewColumn.Width = new GridLength(1, GridUnitType.Star);
        TreePanel.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        SplitHeader.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        HintText.Text = on ? "Left drag: rotate · Right drag: pan · Wheel: zoom" : _viewHint ??= HintText.Text;
        FitToolbar();
        if (on) ShowPlan(fit: true);
        else RefreshPins();
    }

    private void FillSplitLevels()
    {
        _fillingSplitLevels = true;
        try
        {
            var levels = PlanLevels();
            var keep = SplitLevelBox.SelectedItem as string;
            SplitLevelBox.ItemsSource = levels;
            // The level you chose stays; the first time it is the one of the selected element
            var wanted = keep ?? (Focused is { } el ? LevelOf(el, BoundsOf(new[] { el.Label }).Z) : null);
            SplitLevelBox.SelectedItem = ListName(wanted) is { } w && levels.Contains(w) ? w : levels.FirstOrDefault();
        }
        finally { _fillingSplitLevels = false; }
    }

    /// <summary>Shows a level on the plan.</summary>
    internal void SetSplitLevel(string? level)
    {
        if (level is null || SplitLevel == level || !PlanLevels().Contains(level)) return;
        SplitLevelBox.SelectedItem = level;
    }

    private void SplitLevel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingSplitLevels || !IsSplit) return;
        if (e.RemovedItems.Count == 1 && e.RemovedItems[0] is string from && SplitLevel is { } to)
            _vm?.Undo.PushView($"Plan of {to}", () => SetSplitLevel(from), () => SetSplitLevel(to));
        UpdatePlanNote();
        ShowPlan(fit: false);
    }

    private void PlanRooms_Changed(object sender, RoutedEventArgs e)
    {
        if (Plan is not null) Plan.ShowRooms = PlanRoomsBox.IsChecked == true;
    }

    private void PlanDrawings_Changed(object sender, RoutedEventArgs e) => SyncPlanDrawings();

    /// <summary>The DWG, DXF and PDF plans of the level, over the plan made from the model.</summary>
    private void SyncPlanDrawings()
    {
        if (Plan is null || PlanDrawingsBox is null) return;
        var level = SplitLevel;
        var here = level is null ? new() : _drawings.Values.Where(d => d.Info.Visible && SameFloor(d.Info.Level, level)).ToList();
        PlanDrawingsBox.IsEnabled = here.Count > 0;
        if (PlanDrawingsBox.IsChecked != true) here.Clear();
        Plan.ShowOverlays(here.Select(d =>
        {
            var t = d.Info.Transform;
            double c = Math.Cos(t.Rotation) * t.Scale, sn = Math.Sin(t.Rotation) * t.Scale;
            var origin = t.Apply(d.Data.MinX, d.Data.MinY);
            var hidden = d.Info.HiddenLayers ?? "";
            if (d.PlanLines is null || d.PlanLinesHidden != hidden) (d.PlanLines, d.PlanLinesHidden) = (PlanLines(d.Data, d.Info.HiddenLayerSet), hidden);
            return new PlanOverlay(d.PlanLines, d.Pictures, new Rect(0, 0, d.Data.Width, d.Data.Height),
                new Matrix(c, sn, -sn, c, origin.X, origin.Y), d.Info.Opacity);
        }).ToList());
    }

    private static List<(Color, Geometry)> PlanLines(Fm.Drawings.Drawing2D data, IReadOnlySet<string> hidden)
    {
        var result = new List<(Color, Geometry)>();
        foreach (var byColor in data.Lines.Where(l => !hidden.Contains(data.Layers[l.Layer].Name)).GroupBy(l => (l.R, l.G, l.B)))
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
                foreach (var line in byColor)
                {
                    var p = line.Points;
                    c.BeginFigure(new Point(p[0] - data.MinX, p[1] - data.MinY), false, false);
                    for (int i = 2; i + 1 < p.Length; i += 2) c.LineTo(new Point(p[i] - data.MinX, p[i + 1] - data.MinY), true, false);
                }
            g.Freeze();
            result.Add((PlanMesh.LineColor(byColor.Key.R, byColor.Key.G, byColor.Key.B), g));
        }
        return result;
    }

    // ---------- The camera and the pins ----------

    private void SyncPlanCamera()
    {
        FollowCameraOnPlan();
        PlacePins();
    }

    private void FollowCameraOnPlan()
    {
        if (!IsSplit) return;
        UpdatePlanNote();
        if (Viewport.Camera is PerspectiveCamera p)
            Plan.ShowCamera((new Point(p.Position.X, p.Position.Y), new Vector(p.LookDirection.X, p.LookDirection.Y), p.FieldOfView * Math.PI / 360));
        else Plan.ShowCamera(null);
    }

    /// <summary>The open work orders that have a place, or an element that is in the model.</summary>
    private List<PlanPin> OrderPins()
    {
        var pins = new List<PlanPin>();
        if (_model is null || _vm is null) return pins;
        foreach (var o in _vm.AllOrders.Where(o => o.IsOpen && o.Id != _form?.Order.Id))
        {
            if (_steps is { Items.Count: > 1 } steps && steps.Order == o.Id) continue; // each of its elements is shown
            if (o.Place is { } place)
            {
                var p = FromPlace(place);
                if ((ListName(place.Level) is { } l && PlanLevels().Contains(l) ? l : LevelAt(p.Z)) is { } its)
                    pins.Add(new PlanPin(o, o.Number.ToString(), PinColors[o.Priority], p, its) { Count = o.Elements.Count });
                continue;
            }
            // On each floor one pin, at the element in the middle of them, with how many there are
            var where = o.Elements.Select(e => _model.ByGlobalId.GetValueOrDefault(e.Guid)).Where(e => e is not null && _parts.ContainsKey(e.Label))
                .Select(e => MiddleOf(e!)).Where(m => m.Level is not null);
            foreach (var g in where.GroupBy(m => m.Level!))
            {
                double x = g.Average(m => m.At.X), y = g.Average(m => m.At.Y);
                var at = g.MinBy(m => (m.At.X - x) * (m.At.X - x) + (m.At.Y - y) * (m.At.Y - y)).At;
                pins.Add(new PlanPin(o, o.Number.ToString(), PinColors[o.Priority], at, g.Key) { Count = g.Count() });
            }
        }
        // Several at the same place stand next to each other
        return pins.GroupBy(p => (Math.Round(p.At.X * 2), Math.Round(p.At.Y * 2), p.Level))
            .SelectMany(g => g.Select((p, i) => p with { Shift = (i - (g.Count() - 1) / 2.0) * 22 })).ToList();
    }

    /// <summary>Where the pin of an element is: its middle, at a height that can be seen.</summary>
    private (Point3D At, string? Level) MiddleOf(ElementInfo el)
    {
        var b = BoundsOf(new[] { el.Label });
        var level = LevelOf(el, b.Z + b.SizeZ / 2);
        var floor = level is null ? b.Z : FloorOf(level);
        return (new Point3D(b.X + b.SizeX / 2, b.Y + b.SizeY / 2, Math.Clamp(floor + 1.2, b.Z, b.Z + b.SizeZ)), level);
    }

    /// <summary>Pins of the level the plan shows.</summary>
    internal IReadOnlyList<PlanPin> ShownPins { get; private set; } = Array.Empty<PlanPin>();

    private void RefreshPins()
    {
        if (!IsInitialized) return;
        var level = SplitLevel;
        var all = OrderPins();
        ShowOrderLines(all);
        var pins = level is null ? new List<PlanPin>() : all.Where(p => SameFloor(p.Level, level)).ToList();
        if (_draftPin is { } draft && level is not null) pins.Add(draft); // also of another floor: it is in the 3D view then
        ShownDots = StepDots(level);
        if (CurrentStepPin(level) is { } current) pins.Add(current);
        ShownPins = pins;
        Plan.ShowDots(ShownDots);
        Plan.ShowPins(pins.Where(p => SameFloor(p.Level, level)).ToList());
        PlacePins();
    }

    /// <summary>The elements of the order or set that is gone through, on the level of the plan.</summary>
    internal IReadOnlyList<PlanDot> ShownDots { get; private set; } = Array.Empty<PlanDot>();

    /// <summary>The pins over the 3D view follow the camera (once per frame).</summary>
    private void PlacePins()
    {
        if (_pinsQueued) return;
        _pinsQueued = true;
        Dispatcher.BeginInvoke(() => { _pinsQueued = false; FollowCameraOnPlan(); PlacePinsNow(); }, System.Windows.Threading.DispatcherPriority.Render);
    }

    internal void PlacePinsNow()
    {
        var shown = new List<(PlanPin, Point)>();
        var dots = new List<(PlanDot, Point)>();
        Rect? frame = null;
        if (Viewport.Camera is ProjectionCamera cam && (ShownPins.Count > 0 || ShownDots.Count > 0 || _framed is not null))
        {
            var offset = (Vector)Viewport.Viewport.TranslatePoint(new Point(0, 0), Pins3D);
            Point? OnScreen(Point3D at)
            {
                if (Vector3D.DotProduct(at - cam.Position, cam.LookDirection) <= 0) return null; // behind you
                var p = Viewport3DHelper.Point3DtoPoint2D(Viewport.Viewport, at);
                return double.IsNaN(p.X) || double.IsNaN(p.Y) || Math.Abs(p.X) > 1e5 || Math.Abs(p.Y) > 1e5 ? null : p + offset;
            }
            foreach (var pin in ShownPins) if (OnScreen(pin.At) is { } p) shown.Add((pin, p));
            foreach (var dot in ShownDots) if (OnScreen(dot.At) is { } p) dots.Add((dot, p));
            // A thin frame around the element you were brought to, so a small one is found at once
            if (_framed is { } label && _selection.Contains(label) && BoundsOf(new[] { label }) is { IsEmpty: false } b)
            {
                var r = Rect.Empty;
                bool all = true;
                for (int i = 0; i < 8; i++)
                    if (OnScreen(new Point3D((i & 1) == 0 ? b.X : b.X + b.SizeX, (i & 2) == 0 ? b.Y : b.Y + b.SizeY, (i & 4) == 0 ? b.Z : b.Z + b.SizeZ)) is { } c) r.Union(c);
                    else all = false;
                if (all && !r.IsEmpty && r.Width < Pins3D.ActualWidth * 0.8) { r.Inflate(6, 6); frame = r; }
            }
        }
        Pins3D.Show(shown, dots, frame);
    }

    private void PinClicked(PlanPin pin)
    {
        if (pin.IsDraft || IsPicking || IsOrderFormOpen) return;
        ShowOrder(pin.Order); // in the panel on the right; "Edit" there opens the whole form
    }

    private void SyncPlanChosen()
    {
        if (!IsSplit) return;
        int? room = _form?.Order.Place is { } p && p.Room is not null && SameFloor(p.Level, SplitLevel) && Plan.Data is { } d
            ? d.Rooms.Where(r => r.Label == p.Room).OrderBy(r => r.Shape.Contains(FromPlace(p).X, FromPlace(p).Y) ? 0 : r.Shape.Distance(FromPlace(p).X, FromPlace(p).Y)).FirstOrDefault()?.Element.Label : null;
        Plan.Choose(_selection, room);
    }

    // ---------- Clicks ----------

    internal void PlanClicked(Point at)
    {
        if (Plan.Data is not { } data || _model is null) return;
        if (IsRenamingRooms) { RenameRoomAt(at); return; }
        var hit = data.ElementAt(at, 8 / Plan.Scale)?.Element;
        if (_form is not null) FormClickedOnPlan(data, at, hit);
        else
        {
            if (hit is null) ClearSelection();
            else if (IsPicking || System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control)) Toggle(hit.Label);
            else SelectOnly(hit.Label);
            RightTabs.SelectedItem = PropertiesTab;
            if (IsPicking) return;
            // You stand there at once and can walk on; in front of an element you look at it
            if (FollowBox.IsChecked != true) return;
            if (hit is not null) ShowInRoom(PointOn(data, at, hit), hit.Label, data, walk: true);
            else if (Viewport.Camera is ProjectionCamera cam)
            {
                var look = new Vector3D(cam.LookDirection.X, cam.LookDirection.Y, 0);
                if (look.LengthSquared < 1e-9) look = new Vector3D(cam.UpDirection.X, cam.UpDirection.Y, 0); // from above
                StartWalkAt(new Point3D(at.X, at.Y, data.Floor + 0.1), look.LengthSquared < 1e-9 ? new Vector3D(0, 1, 0) : look, data.Floor);
            }
        }
    }

    /// <summary>The place in the model of a click on the plan: on the element, or on the floor.</summary>
    private Point3D PointOn(PlanData data, Point at, ElementInfo? el)
    {
        if (el is null || !_parts.ContainsKey(el.Label)) return new Point3D(at.X, at.Y, data.Floor + 0.05);
        var b = BoundsOf(new[] { el.Label });
        return new Point3D(at.X, at.Y, Math.Clamp(data.Floor + 1.2, b.Z, b.Z + b.SizeZ));
    }

    /// <summary>Shows a work order: its place on the plan and in 3D, or its elements.</summary>
    /// <param name="element">Goes to this one of its elements (GlobalId).</param>
    public void ShowOrder(WorkOrder order, string? element = null)
    {
        if (_model is null)
        {
            _pendingOrder = (order, element); // the model is still loading
            return;
        }
        if (IsOrderFormOpen) CloseOrderForm();
        var labels = LabelsOf(order.Elements);
        if (order.Place is null && labels.Count == 0)
        {
            SelectByGuids(order.Elements.Select(e => e.Guid).ToList()); // says what is missing
            return;
        }
        ShowSteps($"{order.Number}  {order.Title}", order.Elements, zoom: labels.Count > 1 && order.Place is null && element is null, order: order);
        Point3D at;
        string? level;
        if (order.Place is { } place)
        {
            SplitButton.IsChecked = true;
            at = FromPlace(place);
            level = ListName(place.Level) is { } l && PlanLevels().Contains(l) ? l : LevelAt(at.Z);
        }
        else (at, level) = MiddleOf(_model.Find(element is not null && _model.ByGlobalId.TryGetValue(element, out var one) ? one.Label : labels[0])!);
        if (IsSplit)
        {
            // The one time the plan changes by itself: the order would not be on it otherwise
            if (!SameFloor(level, SplitLevel)) SetSplitLevel(level);
            Plan.Reveal(new Point(at.X, at.Y));
        }
        if (element is not null && _steps?.Items.FindIndex(i => i.Element.Guid == element) is >= 0 and var index) GoToStep(index);
        else if (labels.Count == 1) _ = LookAtElementAsync(labels[0]);
        else if (order.Place is not null) _ = LookAtPointAsync(at, level, labels.Count > 0 ? labels[0] : null);
    }

    private (WorkOrder Order, string? Element)? _pendingOrder;
}
