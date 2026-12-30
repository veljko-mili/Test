using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Fm.Core;

namespace Fm.App.Views;

/// <summary>A work order on the plan and in 3D.</summary>
public sealed record PlanPin(WorkOrder Order, string Text, Brush Color, System.Windows.Media.Media3D.Point3D At, string Level)
{
    /// <summary>The order that is being made or edited.</summary>
    public bool IsDraft { get; init; }
    /// <summary>Moves a pin aside when several are at the same place (pixels).</summary>
    public double Shift { get; init; }
    /// <summary>How many elements the order has here (shown when there are several).</summary>
    public int Count { get; init; }
    public string ToolTip => Text + "  " + Order.Title + (Count > 1 ? $"  ({Count} elements)" : "");
}

/// <summary>One element of the work order (or selection set) that is gone through.</summary>
public sealed record PlanDot(int Index, System.Windows.Media.Media3D.Point3D At, Brush Color, string ToolTip);

/// <summary>How a pin looks: the tip is at its place, the number of the order in its head.</summary>
internal static class PinDrawing
{
    private static readonly Geometry Shape = Frozen(Geometry.Parse("M0 0C-5 -9 -13 -15 -13 -24A13 13 0 0 1 13 -24C13 -15 5 -9 0 0Z"));
    private static readonly Pen Outline = new(Brushes.White, 2);
    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private static Geometry Frozen(Geometry g) { g.Freeze(); return g; }

    static PinDrawing() => Outline.Freeze();

    public static void Draw(DrawingContext dc, Point tip, PlanPin pin, double dpi, bool hover)
    {
        dc.PushTransform(new MatrixTransform(hover ? 1.12 : 1, 0, 0, hover ? 1.12 : 1, tip.X + pin.Shift, tip.Y));
        dc.DrawGeometry(pin.Color, Outline, Shape);
        var size = pin.Text.Length switch { <= 2 => 12.5, 3 => 10.5, _ => 8.5 };
        var t = new FormattedText(pin.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, Brushes.White, dpi);
        dc.DrawText(t, new Point(-t.Width / 2, -24.5 - t.Height / 2));
        if (pin.Count > 1)
        {
            var n = new FormattedText(pin.Count.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 10.5, pin.Color, dpi);
            var r = new Rect(8, -44, Math.Max(16, n.Width + 8), 15);
            dc.DrawRoundedRectangle(Brushes.White, new Pen(pin.Color, 1.2), r, 7.5, 7.5);
            dc.DrawText(n, new Point(r.X + (r.Width - n.Width) / 2, r.Y + (r.Height - n.Height) / 2));
        }
        dc.Pop();
    }

    /// <summary>A dot for one element; with a number when several are so near that they would cover each other.</summary>
    public static void DrawDot(DrawingContext dc, Point at, Brush color, int count, double dpi, bool hover)
    {
        var radius = DotRadius(count) + (hover ? 1.5 : 0);
        dc.DrawEllipse(color, new Pen(Brushes.White, 1.6), at, radius, radius);
        if (count < 2) return;
        var n = new FormattedText(count.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, count > 99 ? 9.5 : 11, Brushes.White, dpi);
        dc.DrawText(n, new Point(at.X - n.Width / 2, at.Y - n.Height / 2));
    }

    public static double DotRadius(int count) => count < 2 ? 6 : count < 100 ? 10.5 : 13;

    public static bool Hit(Point tip, PlanPin pin, Point mouse) =>
        (mouse - new Point(tip.X + pin.Shift, tip.Y - 24)).Length <= 14 || (mouse - new Point(tip.X + pin.Shift, tip.Y - 8)).Length <= 6;

    /// <summary>The pin under the mouse; the one drawn last is on top.</summary>
    public static PlanPin? At(IEnumerable<(PlanPin Pin, Point Tip)> pins, Point mouse) =>
        pins.LastOrDefault(p => Hit(p.Tip, p.Pin, mouse)).Pin;
}

/// <summary>The pins over the 3D view. Only the pins catch the mouse.</summary>
public sealed class PinLayer : FrameworkElement
{
    private List<(PlanPin Pin, Point Tip)> _pins = new();
    private List<(PlanDot Dot, Point At)> _dots = new();
    private Rect? _frame;
    private PlanPin? _hover;
    private PlanDot? _hoverDot;
    private static readonly Pen FramePen = new(new SolidColorBrush(Color.FromRgb(0xF2, 0x8C, 0x28)), 2);

    public event Action<PlanPin>? PinClicked;
    public event Action<int>? DotClicked;
    internal int DotCount => _dots.Count;
    internal Rect? Frame => _frame;
    internal IReadOnlyList<(PlanPin Pin, Point Tip)> Pins => _pins;

    public PinLayer() => ClipToBounds = true;

    /// <param name="frame">A thin frame around the element you were brought to.</param>
    public void Show(List<(PlanPin, Point)> pins, List<(PlanDot, Point)> dots, Rect? frame)
    {
        if (pins.Count == 0 && _pins.Count == 0 && dots.Count == 0 && _dots.Count == 0 && frame == _frame) return;
        (_pins, _dots, _frame) = (pins, dots, frame);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_frame is { } f) dc.DrawRectangle(null, FramePen, f);
        foreach (var (dot, at) in _dots) PinDrawing.DrawDot(dc, at, dot.Color, 1, dpi, ReferenceEquals(dot, _hoverDot));
        foreach (var (pin, tip) in _pins) PinDrawing.Draw(dc, tip, pin, dpi, ReferenceEquals(pin, _hover));
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters p) =>
        PinDrawing.At(_pins, p.HitPoint) is not null || DotAt(p.HitPoint) is not null ? new PointHitTestResult(this, p.HitPoint) : null;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var pin = PinDrawing.At(_pins, e.GetPosition(this));
        var dot = pin is null ? DotAt(e.GetPosition(this)) : null;
        if (ReferenceEquals(pin, _hover) && ReferenceEquals(dot, _hoverDot)) return;
        (_hover, _hoverDot) = (pin, dot);
        Cursor = pin is null && dot is null ? null : Cursors.Hand;
        ToolTip = pin?.ToolTip ?? dot?.ToolTip;
        InvalidateVisual();
    }

    private PlanDot? DotAt(Point p) => _dots.LastOrDefault(d => (d.At - p).Length <= 9).Dot;

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        (_hover, _hoverDot) = (null, null);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var at = e.GetPosition(this);
        if (PinDrawing.At(_pins, at) is { } pin) { e.Handled = true; PinClicked?.Invoke(pin); }
        else if (DotAt(at) is { } dot) { e.Handled = true; DotClicked?.Invoke(dot.Index); }
    }
}

/// <summary>A DWG, DXF or PDF plan drawn over the floor plan.</summary>
internal sealed record PlanOverlay(IReadOnlyList<(Color Color, Geometry Lines)> Lines, IReadOnlyList<BitmapSource> Pictures, Rect Size, Matrix Place, double Opacity);

/// <summary>
/// The floor plan next to the 3D view: the wheel zooms to the mouse, a drag moves it, a click chooses a place.
/// World coordinates are metres with y up; the plan itself is redrawn only when it changes, the pins and the
/// camera mark are a layer of their own.
/// </summary>
public sealed class FloorPlan : FrameworkElement
{
    private static readonly Brush Paper = Fixed(0xF8, 0xF9, 0xFB), WallBrush = Fixed(0x2B, 0x34, 0x40), OtherBrush = Fixed(0xE3, 0xE8, 0xEE),
        LowerBrush = Fixed(0x9A, 0xA7, 0xB5), ChosenBrush = Fixed(0xF2, 0x8C, 0x28), RoomChosen = Fixed(0xFF, 0xF0, 0xDF),
        RoomText = Fixed(0x4B, 0x59, 0x68), AreaText = Fixed(0x8A, 0x95, 0xA3), CameraBrush = Fixed(0x1F, 0x4E, 0x79);
    private static readonly Typeface Face = new("Segoe UI"), Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private readonly DrawingVisual _plan = new(), _top = new();
    private PlanData? _data;
    private IReadOnlyList<PlanPin> _pins = Array.Empty<PlanPin>();
    private IReadOnlyList<PlanOverlay> _overlays = Array.Empty<PlanOverlay>();
    private (Point At, Vector Look, double HalfAngle)? _camera;
    private HashSet<int> _chosen = new();
    private int? _chosenRoom;
    private bool _showRooms = true;
    private PlanPin? _hover;
    private IReadOnlyList<PlanDot> _dots = Array.Empty<PlanDot>();
    private Cluster? _hoverCluster;

    // The view: pixels per metre and the world point in the middle
    private double _scale = 30;
    private Point _center;
    private bool _fitted;
    private Point? _down;
    private Point _dragCenter;
    private bool _moved;

    /// <summary>A click at a place (metres).</summary>
    public event Action<Point>? PlaceClicked;
    public event Action<PlanPin>? PinClicked;
    /// <summary>A click on the dot of an element (its place in the list).</summary>
    public event Action<int>? DotClicked;
    /// <summary>A click with the right button at a place (metres).</summary>
    public event Action<Point>? PlaceRightClicked;
    /// <summary>The plan was moved, zoomed or changed.</summary>
    public event Action? ViewChanged;

    public FloorPlan()
    {
        CachePlan = true;
        AddVisualChild(_plan);
        AddVisualChild(_top);
        ClipToBounds = true;
        SizeChanged += (_, _) => { if (!_fitted) Fit(); else Redraw(); };
    }

    private static Brush Fixed(byte r, byte g, byte b)
    {
        var x = new SolidColorBrush(Color.FromRgb(r, g, b));
        x.Freeze();
        return x;
    }

    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int index) => index == 0 ? _plan : _top;
    protected override void OnRender(DrawingContext dc) => dc.DrawRectangle(Paper, null, new Rect(RenderSize)); // catches the mouse

    /// <summary>
    /// The drawing of the plan is kept as a picture (by the graphics card) until it changes: while you walk, only the mark
    /// and the pins on top of it are drawn again, not the thousands of lines below them. Off only to measure the difference.
    /// </summary>
    internal bool CachePlan
    {
        get => _plan.CacheMode is not null;
        set => _plan.CacheMode = value ? new BitmapCache(VisualTreeHelper.GetDpi(this).DpiScaleX) { SnapsToDevicePixels = true } : null;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (CachePlan) CachePlan = true; // as sharp as the new screen
        Redraw();
    }

    // ---------- What is shown ----------
    internal PlanData? Data => _data;
    internal double Scale => _scale;
    internal IReadOnlyList<PlanPin> Pins => _pins;
    internal IReadOnlyList<PlanOverlay> Overlays => _overlays;

    internal void Show(PlanData? data, bool fit)
    {
        _data = data;
        if (fit) Fit(); else Redraw();
    }

    public bool ShowRooms
    {
        get => _showRooms;
        set { _showRooms = value; Redraw(); }
    }

    internal void ShowOverlays(IReadOnlyList<PlanOverlay> overlays)
    {
        if (overlays.Count == 0 && _overlays.Count == 0) return;
        _overlays = overlays;
        Redraw();
    }

    public void ShowPins(IReadOnlyList<PlanPin> pins) { _pins = pins; RedrawTop(); }

    public void ShowDots(IReadOnlyList<PlanDot> dots)
    {
        if (dots.Count == 0 && _dots.Count == 0) return;
        _dots = dots;
        RedrawTop();
    }

    /// <summary>Dots that would cover each other are one, with their number.</summary>
    internal sealed record Cluster(Point At, IReadOnlyList<PlanDot> Dots);

    internal List<Cluster> Clusters()
    {
        const double near = 17;
        var cells = new Dictionary<(int, int), List<(List<PlanDot> Dots, Point First)>>();
        var all = new List<(List<PlanDot> Dots, Point First)>();
        foreach (var d in _dots)
        {
            var p = ToScreen(new Point(d.At.X, d.At.Y));
            var (cx, cy) = ((int)Math.Floor(p.X / near), (int)Math.Floor(p.Y / near));
            List<PlanDot>? found = null;
            for (int i = cx - 1; i <= cx + 1 && found is null; i++)
                for (int j = cy - 1; j <= cy + 1 && found is null; j++)
                    if (cells.TryGetValue((i, j), out var list)) found = list.FirstOrDefault(c => (c.First - p).Length < near).Dots;
            if (found is not null) { found.Add(d); continue; }
            var entry = (new List<PlanDot> { d }, p);
            all.Add(entry);
            if (!cells.TryGetValue((cx, cy), out var here)) cells[(cx, cy)] = here = new();
            here.Add(entry);
        }
        return all.Select(c => new Cluster(ToScreen(new Point(c.Dots.Average(d => d.At.X), c.Dots.Average(d => d.At.Y))), c.Dots)).ToList();
    }

    private Cluster? ClusterAt(Point p) => _dots.Count == 0 ? null : Clusters().LastOrDefault(c => (c.At - p).Length <= PinDrawing.DotRadius(c.Dots.Count) + 3);

    /// <summary>Where the 3D view looks from (null: not shown).</summary>
    public void ShowCamera((Point At, Vector Look, double HalfAngle)? camera)
    {
        if (_camera == camera) return;
        _camera = camera;
        RedrawTop();
    }

    /// <summary>The pins of an order are larger while you point at it in the list.</summary>
    public void HighlightOrder(long? id)
    {
        if (_highlighted == id) return;
        _highlighted = id;
        RedrawTop();
    }
    private long? _highlighted;

    /// <summary>The chosen elements and room are orange.</summary>
    public void Choose(IEnumerable<int> elements, int? room)
    {
        var set = elements.ToHashSet();
        if (set.SetEquals(_chosen) && room == _chosenRoom) return;
        (_chosen, _chosenRoom) = (set, room);
        Redraw();
    }

    // ---------- View ----------
    public Point ToScreen(Point world) => new(ActualWidth / 2 + (world.X - _center.X) * _scale, ActualHeight / 2 - (world.Y - _center.Y) * _scale);
    public Point ToWorld(Point screen) => new(_center.X + (screen.X - ActualWidth / 2) / _scale, _center.Y - (screen.Y - ActualHeight / 2) / _scale);

    public void Fit()
    {
        if (_data is null || ActualWidth < 20 || ActualHeight < 20) { _fitted = false; Redraw(); return; }
        var b = _data.Bounds;
        _center = new Point(b.X + b.Width / 2, b.Y + b.Height / 2);
        _scale = Math.Min((ActualWidth - 60) / Math.Max(b.Width, 0.5), (ActualHeight - 90) / Math.Max(b.Height, 0.5));
        _scale = Math.Clamp(_scale, 0.05, 400);
        _fitted = true;
        Redraw();
    }

    /// <summary>Moves the plan so that a place is well inside it (only when it is not).</summary>
    public void Reveal(Point world)
    {
        if (ActualWidth < 20) return;
        var p = ToScreen(world);
        if (p.X > 12 && p.Y > 40 && p.X < ActualWidth - 12 && p.Y < ActualHeight - 12) return;
        _center = world;
        Redraw();
    }

    /// <summary>Zooms at a point of the plan, which stays where it is.</summary>
    public void ZoomAt(Point screen, double steps)
    {
        var world = ToWorld(screen);
        _scale = Math.Clamp(_scale * Math.Pow(1.25, steps), 0.05, 5000);
        _center = new Point(world.X - (screen.X - ActualWidth / 2) / _scale, world.Y + (screen.Y - ActualHeight / 2) / _scale);
        Redraw();
    }

    // ---------- Drawing ----------
    private void Redraw()
    {
        using (var dc = _plan.RenderOpen())
            if (_data is not null && ActualWidth > 1) DrawPlan(dc, _data);
        RedrawTop();
        ViewChanged?.Invoke();
    }

    /// <summary>What is shown has another text (a room was renamed).</summary>
    public void Refresh() => Redraw();

    private Pen Line(Brush b, double pixels, double unit)
    {
        var p = new Pen(b, pixels / unit) { LineJoin = PenLineJoin.Round };
        p.Freeze();
        return p;
    }

    private void DrawPlan(DrawingContext dc, PlanData d)
    {
        var world = new Matrix(_scale, 0, 0, -_scale, ActualWidth / 2 - _center.X * _scale, ActualHeight / 2 + _center.Y * _scale);
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight))); // the kept picture is as large as the view
        dc.PushTransform(new MatrixTransform(world));
        dc.DrawGeometry(Brushes.White, null, d.RoomFill);
        if (d.Rooms.FirstOrDefault(r => r.Element.Label == _chosenRoom) is { } room)
            dc.DrawGeometry(RoomChosen, null, PlanData.ToGeometry(new[] { room.Shape }));
        dc.DrawGeometry(null, Line(LowerBrush, 0.8, _scale), d.LowerLines);
        dc.DrawGeometry(OtherBrush, Line(LowerBrush, 1, _scale), d.Others);
        dc.DrawGeometry(WallBrush, Line(WallBrush, 0.8, _scale), d.Walls);
        dc.DrawGeometry(Brushes.White, Line(WallBrush, 1, _scale), d.Openings);
        if (_chosen.Count > 0)
        {
            var chosen = d.Elements.Concat(d.Lower).Where(e => _chosen.Contains(e.Element.Label)).Select(e => e.Shape).ToList();
            if (chosen.Count > 0) dc.DrawGeometry(ChosenBrush, Line(ChosenBrush, 2, _scale), PlanData.ToGeometry(chosen));
        }
        dc.Pop();

        foreach (var o in _overlays)
        {
            var m = o.Place;
            m.Append(world);
            var unit = Math.Sqrt(Math.Abs(m.Determinant)); // pixels per unit of the drawing
            if (unit <= 0 || !double.IsFinite(unit)) continue;
            dc.PushOpacity(o.Opacity);
            dc.PushTransform(new MatrixTransform(m));
            foreach (var (color, lines) in o.Lines) dc.DrawGeometry(null, Line(new SolidColorBrush(color), 1.2, unit), lines);
            if (o.Pictures.Count > 0)
            {
                // The smallest picture that is still as sharp as the screen; its first row is the top of the page
                var need = o.Size.Width * unit * VisualTreeHelper.GetDpi(this).DpiScaleX;
                var picture = o.Pictures.LastOrDefault(p => p.PixelWidth >= need) ?? o.Pictures[0];
                dc.PushTransform(new MatrixTransform(1, 0, 0, -1, 0, o.Size.Height));
                dc.DrawImage(picture, o.Size);
                dc.Pop();
            }
            dc.Pop();
            dc.Pop();
        }

        if (_showRooms)
        {
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            foreach (var r in d.Rooms)
            {
                double w = (r.Shape.MaxX - r.Shape.MinX) * _scale, h = (r.Shape.MaxY - r.Shape.MinY) * _scale;
                if (w < 36 || h < 20) continue;
                var name = new FormattedText(r.Title, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Bold, 12.5, RoomText, dpi)
                    { MaxTextWidth = Math.Max(30, w - 8), MaxLineCount = 2, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center };
                var area = new FormattedText(r.Below, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 11, AreaText, dpi)
                    { MaxTextWidth = Math.Max(30, w - 8), MaxLineCount = 1, TextAlignment = TextAlignment.Center };
                bool withArea = h > name.Height + area.Height + 6;
                var at = ToScreen(r.LabelAt);
                var top = at.Y - (name.Height + (withArea ? area.Height : 0)) / 2;
                dc.DrawText(name, new Point(at.X - name.MaxTextWidth / 2, top));
                if (withArea) dc.DrawText(area, new Point(at.X - area.MaxTextWidth / 2, top + name.Height));
            }
        }
        dc.Pop();
    }

    private List<(PlanPin Pin, Point Tip)> PinTips() => _pins.Select(p => (p, ToScreen(new Point(p.At.X, p.At.Y)))).ToList();

    private void RedrawTop()
    {
        using var dc = _top.RenderOpen();
        if (_data is null || ActualWidth < 1) return;
        if (_camera is { } c && c.Look.Length > 1e-6)
        {
            var at = ToScreen(c.At);
            var look = new Vector(c.Look.X, -c.Look.Y);
            look.Normalize();
            const double reach = 84;
            Point Edge(double a) => at + new Vector(look.X * Math.Cos(a) - look.Y * Math.Sin(a), look.X * Math.Sin(a) + look.Y * Math.Cos(a)) * reach;
            var cone = new StreamGeometry();
            using (var g = cone.Open())
            {
                g.BeginFigure(at, true, true);
                g.LineTo(Edge(-c.HalfAngle), true, false);
                g.ArcTo(Edge(c.HalfAngle), new Size(reach, reach), 0, false, SweepDirection.Clockwise, true, false);
            }
            cone.Freeze();
            dc.PushOpacity(0.15);
            dc.DrawGeometry(CameraBrush, null, cone);
            dc.Pop();
            dc.DrawEllipse(CameraBrush, new Pen(Brushes.White, 2), at, 7, 7);
        }
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var near in Clusters())
        {
            // The colour of most of them
            var color = near.Dots.GroupBy(d => d.Color).MaxBy(g => g.Count())!.Key;
            PinDrawing.DrawDot(dc, near.At, color, near.Dots.Count, dpi, _hoverCluster is { } h && ReferenceEquals(h.Dots[0], near.Dots[0]));
        }
        foreach (var (pin, tip) in PinTips()) PinDrawing.Draw(dc, tip, pin, dpi, ReferenceEquals(pin, _hover) || pin.Order.Id == _highlighted && !pin.IsDraft);
    }

    // ---------- Mouse ----------
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        ZoomAt(e.GetPosition(this), e.Delta / 120.0);
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (_down is not null) return;
        _down = e.GetPosition(this);
        _dragCenter = _center;
        _moved = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_down is { } down)
        {
            var d = p - down;
            if (!_moved && d.Length <= 4) return;
            _moved = true;
            Cursor = Cursors.SizeAll;
            _center = new Point(_dragCenter.X - d.X / _scale, _dragCenter.Y + d.Y / _scale);
            Redraw();
            return;
        }
        var pin = PinDrawing.At(PinTips(), p);
        var cluster = pin is null ? ClusterAt(p) : null;
        if (ReferenceEquals(pin, _hover) && ReferenceEquals(cluster?.Dots[0], _hoverCluster?.Dots[0])) return;
        (_hover, _hoverCluster) = (pin, cluster);
        Cursor = pin is null && cluster is null ? null : Cursors.Hand;
        ToolTip = pin?.ToolTip ?? (cluster is null ? null : cluster.Dots.Count == 1 ? cluster.Dots[0].ToolTip : $"{cluster.Dots.Count} elements – click to come nearer");
        RedrawTop();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (_down is null) return;
        _down = null;
        ReleaseMouseCapture();
        Cursor = null;
        e.Handled = true;
        if (_moved || _data is null) return;
        if (e.ChangedButton == MouseButton.Left) Click(e.GetPosition(this));
        else if (e.ChangedButton == MouseButton.Right) PlaceRightClicked?.Invoke(ToWorld(e.GetPosition(this)));
    }

    /// <summary>What a click at a point of the plan does (also for tests).</summary>
    internal void Click(Point p)
    {
        if (_data is null) return;
        if (PinDrawing.At(PinTips(), p) is { IsDraft: false } pin) PinClicked?.Invoke(pin);
        else if (ClusterAt(p) is { } c)
        {
            if (c.Dots.Count == 1 || _scale > 600) DotClicked?.Invoke(c.Dots[0].Index);
            else ZoomAt(c.At, 4); // 2.4 times nearer: they come apart
        }
        else PlaceClicked?.Invoke(ToWorld(p));
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => _down = null;

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_hover is null && _hoverCluster is null) return;
        (_hover, _hoverCluster) = (null, null);
        RedrawTop();
    }
}
