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
    private readonly Dictionary<string, double> _levelZ = new();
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
        Plan.ViewChanged += PlaceRoomEditor;
        Pins3D.PinClicked += PinClicked;
        Viewport.CameraChanged += (_, _) => SyncPlanCamera();
        Viewport.SizeChanged += (_, _) => SyncPlanCamera();
    }

    private void ClearPlans()
    {
        _plans.Clear();
        _levelZ.Clear();
        _draftPin = null;
        SetRenaming(false);
        CloseOrderForm();
        Plan.Choose(Array.Empty<int>(), null);
        Plan.Show(null, fit: false);
        Plan.ShowPins(Array.Empty<PlanPin>());
        Pins3D.Show(new());
    }

    // ---------- Levels and coordinates ----------

    private List<string> PlanLevels()
    {
        var real = WalkLevels();
        return real.Count > 0 ? real : _model?.Tree.Select(t => t.Name).ToList() ?? new();
    }

    private double FloorOf(string level)
    {
        if (!_levelZ.TryGetValue(level, out var z)) _levelZ[level] = z = LevelZ(level);
        return z;
    }

    /// <summary>The level a height belongs to: the highest floor that is not above it.</summary>
    private string? LevelAt(double z)
    {
        var levels = PlanLevels();
        return levels.Where(l => FloorOf(l) <= z + 0.3).OrderByDescending(FloorOf).FirstOrDefault() ?? levels.OrderBy(FloorOf).FirstOrDefault();
    }

    /// <summary>The level of an element or a height; the one on the plan when it is the same floor (in another model).</summary>
    private string? LevelOf(ElementInfo? el, double z)
    {
        var level = el?.Storey is { } s && PlanLevels().Contains(s) ? s : LevelAt(z);
        return SplitLevel is { } shown && SameFloor(level, shown) ? shown : level;
    }

    /// <summary>The levels of several models have their own names; at about the same height they are one floor.</summary>
    private bool SameFloor(string? a, string? b) => a is not null && b is not null && (a == b || Math.Abs(FloorOf(a) - FloorOf(b)) < 0.6);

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
            SplitLevelBox.SelectedItem = wanted is not null && levels.Contains(wanted) ? wanted : levels.FirstOrDefault();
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
        var here = level is null ? new() : _drawings.Values.Where(d => d.Info.Visible && d.Info.Level == level).ToList();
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

    /// <summary>The level you were walking on when the plan was looked at last.</summary>
    private string? _planWalkLevel;

    /// <summary>The level on the same floor from the model that the shown level is from, so the list keeps its names.</summary>
    private string LevelLike(string level, string? shown)
    {
        if (shown is null || _model is null || _model.Models.Count < 2) return level;
        var own = _model.Models.Where(m => m.Tree.Any(t => t.Name == shown)).SelectMany(m => m.Tree.Select(t => t.Name)).ToHashSet();
        return own.Contains(level) ? level : PlanLevels().Where(l => own.Contains(l) && SameFloor(l, level)).OrderBy(l => Math.Abs(FloorOf(l) - FloorOf(level))).FirstOrDefault() ?? level;
    }

    private void SyncPlanCamera()
    {
        if (!IsSplit) return;
        // The plan comes along when you walk to another floor, but it does not go back when you choose a level yourself
        if (_walking && _walkLevel is { } walking)
        {
            if (_planWalkLevel is { } before && !SameFloor(before, walking) && !SameFloor(walking, SplitLevel)) SetSplitLevel(LevelLike(walking, SplitLevel));
            _planWalkLevel = walking;
        }
        else _planWalkLevel = null;
        if (Viewport.Camera is PerspectiveCamera p)
            Plan.ShowCamera((new Point(p.Position.X, p.Position.Y), new Vector(p.LookDirection.X, p.LookDirection.Y), p.FieldOfView * Math.PI / 360));
        else Plan.ShowCamera(null);
        PlacePins();
    }

    /// <summary>The open work orders that have a place, or an element that is in the model.</summary>
    private List<PlanPin> OrderPins()
    {
        var pins = new List<PlanPin>();
        if (_model is null || _vm is null) return pins;
        foreach (var o in _vm.AllOrders.Where(o => o.IsOpen && o.Id != _form?.Order.Id))
        {
            Point3D at;
            string? level;
            if (o.Place is { } place)
            {
                at = FromPlace(place);
                level = place.Level is { } l && PlanLevels().Contains(l) ? l : LevelAt(at.Z);
            }
            else if (o.Elements.Select(e => _model.ByGlobalId.GetValueOrDefault(e.Guid)).FirstOrDefault(e => e is not null && _parts.ContainsKey(e.Label)) is { } el)
                (at, level) = MiddleOf(el);
            else continue;
            if (level is not null) pins.Add(new PlanPin(o, o.Number.ToString(), PinColors[o.Priority], at, level));
        }
        // Several at the same place stand next to each other
        return pins.GroupBy(p => (Math.Round(p.At.X * 2), Math.Round(p.At.Y * 2), p.Level))
            .SelectMany(g => g.Select((p, i) => p with { Shift = (i - (g.Count() - 1) / 2.0) * 22 })).ToList();
    }

    /// <summary>Where the pin of an element is: its middle, at a height that can be seen.</summary>
    private (Point3D At, string? Level) MiddleOf(ElementInfo el)
    {
        var b = BoundsOf(new[] { el.Label });
        var level = LevelOf(el, b.Z);
        var floor = level is null ? b.Z : FloorOf(level);
        return (new Point3D(b.X + b.SizeX / 2, b.Y + b.SizeY / 2, Math.Clamp(floor + 1.2, b.Z, b.Z + b.SizeZ)), level);
    }

    /// <summary>Pins of the level the plan shows.</summary>
    internal IReadOnlyList<PlanPin> ShownPins { get; private set; } = Array.Empty<PlanPin>();

    private void RefreshPins()
    {
        if (!IsInitialized) return;
        var level = SplitLevel;
        var pins = level is null ? new List<PlanPin>() : OrderPins().Where(p => SameFloor(p.Level, level)).ToList();
        if (_draftPin is { } draft && level is not null) pins.Add(draft); // also of another floor: it is in the 3D view then
        ShownPins = pins;
        Plan.ShowPins(pins.Where(p => SameFloor(p.Level, level)).ToList());
        PlacePins();
    }

    /// <summary>The pins over the 3D view follow the camera (once per frame).</summary>
    private void PlacePins()
    {
        if (_pinsQueued) return;
        _pinsQueued = true;
        Dispatcher.BeginInvoke(() => { _pinsQueued = false; PlacePinsNow(); }, System.Windows.Threading.DispatcherPriority.Render);
    }

    internal void PlacePinsNow()
    {
        var shown = new List<(PlanPin, Point)>();
        if (ShownPins.Count > 0 && Viewport.Camera is ProjectionCamera cam)
        {
            var offset = (Vector)Viewport.Viewport.TranslatePoint(new Point(0, 0), Pins3D);
            foreach (var pin in ShownPins)
            {
                if (Vector3D.DotProduct(pin.At - cam.Position, cam.LookDirection) <= 0) continue; // behind you
                var p = Viewport3DHelper.Point3DtoPoint2D(Viewport.Viewport, pin.At);
                if (double.IsNaN(p.X) || double.IsNaN(p.Y) || Math.Abs(p.X) > 1e5 || Math.Abs(p.Y) > 1e5) continue;
                shown.Add((pin, p + offset));
            }
        }
        Pins3D.Show(shown);
    }

    private void PinClicked(PlanPin pin)
    {
        if (pin.IsDraft || IsPicking || IsOrderFormOpen) return;
        OpenOrderRequested?.Invoke(pin.Order);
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
            if (hit is not null) LookAtPlace(PointOn(data, at, hit), hit.Label, walk: true);
            else if (Viewport.Camera is ProjectionCamera cam)
            {
                var look = new Vector3D(cam.LookDirection.X, cam.LookDirection.Y, 0);
                if (look.LengthSquared < 1e-9) look = new Vector3D(cam.UpDirection.X, cam.UpDirection.Y, 0); // from above
                StartWalkAt(new Point3D(at.X, at.Y, data.Floor + 0.1), look.LengthSquared < 1e-9 ? new Vector3D(0, 1, 0) : look);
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

    private void FollowPlan(Point3D at, ElementInfo? el)
    {
        if (FollowBox.IsChecked == true) LookAtPlace(at, el?.Label);
    }

    /// <summary>
    /// Moves the 3D view into the room, a few metres from a place and at eye height, on the side with the most free space.
    /// </summary>
    internal void LookAtPlace(Point3D at, int? element, double ms = 500, bool walk = false)
    {
        if (_model is null || Viewport.Camera is not PerspectiveCamera cam) return;
        const double far = 6.5, start = 0.35;
        var floor = LevelAt(at.Z) is { } level ? FloorOf(level) : at.Z;
        if (at.Z - floor > 6) floor = at.Z - 1.6; // e.g. on a high roof
        var from = new Point3D(at.X, at.Y, Math.Clamp(at.Z, floor + 0.4, floor + 2.2));
        var side = new Vector3D(-cam.LookDirection.X, -cam.LookDirection.Y, 0); // where you are now, seen from the place
        if (side.LengthSquared > 1e-9) side.Normalize();
        bool Own(GeometryModel3D gm) => element is { } l && _labelByModel.TryGetValue(gm, out var x) && x == l;
        // A door, window or wall is looked at from the front: along its thin side
        Vector3D? front = null;
        if (element is { } own && BoundsOf(new[] { own }) is { IsEmpty: false } b && Math.Min(b.SizeX, b.SizeY) < 0.5 * Math.Max(b.SizeX, b.SizeY))
            front = b.SizeX < b.SizeY ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0);
        (double Score, double Free, Vector3D Dir) best = (double.MinValue, 0, default);
        for (int k = 0; k < 32; k++)
        {
            var a = 2 * Math.PI * k / 32;
            var dir = new Vector3D(Math.Cos(a), Math.Sin(a), 0);
            var free = start + (Pick(from + dir * start, dir, far, Own)?.Distance ?? far) - 0.3;
            var reach = Math.Clamp(free, 0.6, far - 0.5);
            var score = reach + 0.8 * Vector3D.DotProduct(dir, side) + (front is { } f ? 3 * Math.Abs(Vector3D.DotProduct(dir, f)) : 0);
            // What is beside the place is seen too, not only the place itself past the edge of a wall
            var seen = from + dir * reach;
            var across = new Vector3D(-dir.Y, dir.X, 0) * 0.45;
            foreach (var beside in new[] { from + across, from - across })
                if (Pick(seen, beside - seen, (beside - seen).Length - 0.3, Own) is not null) score -= 2;
            if (score > best.Score) best = (score, free, dir);
        }
        var eye = from + best.Dir * Math.Clamp(best.Free, 0.6, far - 0.5);
        eye.Z = floor + 1.6;
        // Not down at the floor: a pin there is in the lower half of the view, and you see the room
        var look = new Point3D(at.X, at.Y, Math.Max(at.Z, floor + 1.0)) - eye;
        if (look.Length < 0.05) look = -best.Dir;
        if (_walking || walk)
        {
            // From the floor there; and straight at the place, not only in its direction
            StartWalkAt(new Point3D(eye.X, eye.Y, floor + 0.1), look);
            _pitch = Math.Clamp(Math.Atan2(look.Z, Math.Sqrt(look.X * look.X + look.Y * look.Y)) * 180 / Math.PI, -50, 50);
            ApplyWalkCamera();
            return;
        }
        StopCubeTurn();
        Viewport.SetView(eye, look, new Vector3D(0, 0, 1), ms);
    }

    /// <summary>Shows a work order: its place on the plan and in 3D, or its elements.</summary>
    public void ShowOrder(WorkOrder order)
    {
        if (_model is null)
        {
            _pendingOrder = order; // the model is still loading
            return;
        }
        if (IsOrderFormOpen) CloseOrderForm();
        var labels = LabelsOf(order.Elements);
        if (order.Place is not { } place)
        {
            if (labels.Count > 1) ShowSteps($"{order.Number}  {order.Title}", order.Elements, zoom: true);
            else SelectByGuids(order.Elements.Select(e => e.Guid).ToList());
            // The plan goes to the floor of the order, otherwise it would not be there
            if (IsSplit && labels.Count > 0 && _model.Find(labels[0]) is { } first && MiddleOf(first) is { Level: { } its } middle)
            {
                if (!SameFloor(its, SplitLevel)) SetSplitLevel(its);
                Plan.Reveal(new Point(middle.At.X, middle.At.Y));
            }
            return;
        }
        if (labels.Count > 1) ShowSteps($"{order.Number}  {order.Title}", order.Elements, zoom: false);
        else SetSelection(labels);
        SplitButton.IsChecked = true;
        var at = FromPlace(place);
        var level = place.Level is { } l && PlanLevels().Contains(l) ? l : LevelAt(at.Z);
        if (!SameFloor(level, SplitLevel)) SetSplitLevel(level);
        Plan.Reveal(new Point(at.X, at.Y));
        LookAtPlace(at, labels.Count > 0 ? labels[0] : null);
    }

    private WorkOrder? _pendingOrder;
}
