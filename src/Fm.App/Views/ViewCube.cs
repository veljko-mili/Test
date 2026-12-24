using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Fm.App.Views;

/// <summary>
/// The view cube in the corner of the 3D view: a light cube with TOP, FRONT, … standing on a compass ring.
/// A click on a side, an edge or a corner asks for that view; dragging the ring turns the view around the vertical;
/// seen straight from one side, small triangles lead to the neighbouring sides, and from above an arrow turns by 90°.
/// North is the Y axis of the model, FRONT is seen from the south. It only draws and asks: ModelView moves the camera.
/// </summary>
public sealed class ViewCube : FrameworkElement
{
    internal enum Part { None, Cube, Ring, Neighbour, Turn }

    /// <summary>What is at a point: a piece of the cube (Direction has -1, 0 or 1 per axis), a triangle, the ring…</summary>
    internal readonly record struct Region(Part Part, Vector3D Direction)
    {
        public static readonly Region None = new(Part.None, default);
    }

    /// <summary>Wanted view: yaw and pitch of the look direction in degrees (yaw 90 = to the north, pitch -90 = down).</summary>
    internal event Action<double, double, RequestKind>? ViewWanted;
    internal enum RequestKind { Click, DragStart, Drag }

    private const double Half = 0.78;               // half the cube, in units of Scale
    private const double RingInner = 1.62, RingOuter = 2.05;
    private const double EdgePart = 0.6;            // beyond this part of a side: the edge or the corner
    private const double TriangleAt = 1.2;

    private sealed record Side(string Name, Vector3D Normal, Vector3D U, Vector3D V, Brush Fill); // U to the right, V up in the text

    private static readonly Brush TopFill = Frozen(0xF3, 0xF5, 0xF8), SideFill = Frozen(0xE1, 0xE5, 0xEA), SideFill2 = Frozen(0xD2, 0xD7, 0xDE),
        HoverFill = Frozen(0x8F, 0xBC, 0xFF), RingFill = Frozen(0xBF, 0xC8, 0xD3), InkBrush = Frozen(0x3A, 0x44, 0x50), ArrowBrush = Frozen(0x5B, 0x68, 0x78),
        ArrowHover = Frozen(0x2F, 0x80, 0xFF);
    private static readonly Pen LinePen = FrozenPen(Frozen(0x8A, 0x96, 0xA3), 1);
    private static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private static readonly Side[] Sides =
    {
        new("TOP", new(0, 0, 1), new(1, 0, 0), new(0, 1, 0), TopFill),
        new("BOTTOM", new(0, 0, -1), new(1, 0, 0), new(0, -1, 0), SideFill2),
        new("FRONT", new(0, -1, 0), new(1, 0, 0), new(0, 0, 1), SideFill),
        new("BACK", new(0, 1, 0), new(-1, 0, 0), new(0, 0, 1), SideFill),
        new("RIGHT", new(1, 0, 0), new(0, 1, 0), new(0, 0, 1), SideFill2),
        new("LEFT", new(-1, 0, 0), new(0, -1, 0), new(0, 0, 1), SideFill2),
    };

    // The camera: right, up, and towards the viewer
    private Vector3D _right = new(1, 0, 0), _up = new(0, 0, 1), _near = new(0, -1, 0);
    private Region _hover = Region.None, _pressed = Region.None;
    private double _dragAngle;

    public ViewCube()
    {
        Width = Height = 160;
        ToolTip = "Click a side, an edge or a corner to look from there. Drag the ring to turn the view.";
        System.Windows.Controls.ToolTipService.SetInitialShowDelay(this, 1200);
    }

    private double Scale => Math.Min(ActualWidth, ActualHeight) / 4.45;
    private Point Middle => new(ActualWidth / 2, ActualHeight / 2);

    internal double Yaw { get; private set; } = 90;
    internal double Pitch { get; private set; }

    /// <summary>The camera moved: draw the cube as seen from there.</summary>
    internal void SetCamera(Vector3D look, Vector3D up)
    {
        if (look.LengthSquared < 1e-18) return;
        look.Normalize();
        var right = Vector3D.CrossProduct(look, up);
        if (right.LengthSquared < 1e-12) return;
        right.Normalize();
        up = Vector3D.CrossProduct(right, look);
        if ((right - _right).LengthSquared + (up - _up).LengthSquared < 1e-12) return;
        _right = right;
        _up = up;
        _near = -look;
        (Yaw, Pitch) = Angles(look, up);
        InvalidateVisual();
    }

    /// <summary>Yaw and pitch of a view; looking straight up or down, the yaw comes from what is up on the screen.</summary>
    internal static (double Yaw, double Pitch) Angles(Vector3D look, Vector3D up)
    {
        look.Normalize();
        var flat = Math.Sqrt(look.X * look.X + look.Y * look.Y);
        var pitch = Math.Atan2(look.Z, flat) * 180 / Math.PI;
        var h = flat > 1e-4 ? look : look.Z < 0 ? up : -up;
        return (Math.Atan2(h.Y, h.X) * 180 / Math.PI, pitch);
    }

    /// <summary>Look and up directions for a yaw and pitch (never tilted sideways).</summary>
    internal static (Vector3D Look, Vector3D Up) Directions(double yaw, double pitch)
    {
        double y = yaw * Math.PI / 180, p = pitch * Math.PI / 180;
        return (new(Math.Cos(p) * Math.Cos(y), Math.Cos(p) * Math.Sin(y), Math.Sin(p)),
                new(-Math.Sin(p) * Math.Cos(y), -Math.Sin(p) * Math.Sin(y), Math.Cos(p)));
    }

    // ---------- Geometry ----------

    private Point Project(Vector3D p) =>
        Middle + new Vector(Vector3D.DotProduct(p, _right), -Vector3D.DotProduct(p, _up)) * Scale;

    private bool Visible(Side s) => Vector3D.DotProduct(s.Normal, _near) > 1e-3;

    /// <summary>The side looked at straight on, if any.</summary>
    private Side? Facing => Sides.FirstOrDefault(s => Vector3D.DotProduct(s.Normal, _near) > 0.9999);

    /// <summary>The four neighbours of the side looked at: where their triangle is, and where they lead.</summary>
    private IEnumerable<(Vector Offset, double Angle, Vector3D Direction)> Triangles()
    {
        if (Facing is null) yield break;
        yield return (new Vector(0, -1), 0, Axis(_up));
        yield return (new Vector(1, 0), 90, Axis(_right));
        yield return (new Vector(0, 1), 180, Axis(-_up));
        yield return (new Vector(-1, 0), 270, Axis(-_right));
    }

    /// <summary>The axis nearest to a direction.</summary>
    private static Vector3D Axis(Vector3D d) => Sides.MaxBy(s => Vector3D.DotProduct(s.Normal, d))!.Normal;

    internal Region RegionAt(Point p)
    {
        var rel = (p - Middle) / Scale;
        foreach (var t in Triangles())
            if ((rel - t.Offset * TriangleAt).Length < 0.25) return new(Part.Neighbour, t.Direction);
        if (Facing is { Normal.Z: not 0 } && rel.X > 1.2 && rel.Y < -1.2 && rel.Length > RingOuter + 0.06) return new(Part.Turn, default);
        bool below = _near.Z < 0; // seen from below the ring is in front of the cube
        if (below && OnRing(rel)) return new(Part.Ring, default);
        foreach (var s in Sides)
        {
            if (!Visible(s)) continue;
            var o = new Vector(Vector3D.DotProduct(s.Normal, _right), -Vector3D.DotProduct(s.Normal, _up)) * Half;
            var u = new Vector(Vector3D.DotProduct(s.U, _right), -Vector3D.DotProduct(s.U, _up)) * Half;
            var v = new Vector(Vector3D.DotProduct(s.V, _right), -Vector3D.DotProduct(s.V, _up)) * Half;
            var det = u.X * v.Y - u.Y * v.X;
            if (Math.Abs(det) < 1e-6) continue;
            var d = rel - o;
            double a = (d.X * v.Y - d.Y * v.X) / det, b = (u.X * d.Y - u.Y * d.X) / det;
            if (Math.Abs(a) > 1 || Math.Abs(b) > 1) continue;
            return new(Part.Cube, s.Normal + s.U * Cell(a) + s.V * Cell(b));
        }
        return OnRing(rel) ? new(Part.Ring, default) : Region.None;

        static int Cell(double x) => x > EdgePart ? 1 : x < -EdgePart ? -1 : 0;
    }

    private bool OnRing(Vector rel)
    {
        // The point of the ring's plane (z = -Half) under the mouse
        double x = rel.X + Half * _right.Z, y = -rel.Y + Half * _up.Z;
        var det = _right.X * _up.Y - _right.Y * _up.X;
        if (Math.Abs(det) < 0.15) return Math.Abs(y) < 0.25 && Math.Abs(x) < RingOuter; // seen from the side: a line
        double gx = (x * _up.Y - y * _right.Y) / det, gy = (_right.X * y - _up.X * x) / det;
        var r = Math.Sqrt(gx * gx + gy * gy);
        return r > RingInner - 0.05 && r < RingOuter + 0.05;
    }

    /// <summary>Angle of the mouse around the ring as seen on the screen (0 = right, 90 = away from you), in degrees.</summary>
    private double RingAngle(Point p)
    {
        var rel = (p - Middle) / Scale;
        double y = -rel.Y + Half * _up.Z;
        var s = Math.Max(Math.Abs(_near.Z), 0.35) * (_near.Z < 0 ? -1 : 1);
        return Math.Abs(_near.Z) < 0.15 ? rel.X / RingOuter * 90 : Math.Atan2(y / s, rel.X) * 180 / Math.PI;
    }

    // ---------- Mouse ----------

    protected override HitTestResult? HitTestCore(PointHitTestParameters p) =>
        IsMouseCaptured || RegionAt(p.HitPoint).Part != Part.None ? new PointHitTestResult(this, p.HitPoint) : null; // elsewhere: the 3D view

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        MovedTo(e.GetPosition(this));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_pressed.Part == Part.None) SetHover(Region.None);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        PressedAt(e.GetPosition(this));
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleasedAt(e.GetPosition(this)); // before the capture goes, which forgets what was pressed
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _pressed = Region.None;
    }

    internal void MovedTo(Point p)
    {
        if (_pressed.Part != Part.Ring) { SetHover(RegionAt(p)); return; }
        var now = RingAngle(p);
        var delta = Math.IEEERemainder(now - _dragAngle, 360);
        if (Math.Abs(delta) < 0.1) return;
        _dragAngle = now;
        ViewWanted?.Invoke(Yaw - delta, Pitch, RequestKind.Drag); // the ring follows the mouse
    }

    internal void PressedAt(Point p)
    {
        _pressed = RegionAt(p);
        if (_pressed.Part != Part.Ring) return;
        _dragAngle = RingAngle(p);
        ViewWanted?.Invoke(Yaw, Pitch, RequestKind.DragStart);
    }

    internal void ReleasedAt(Point p)
    {
        var pressed = _pressed;
        _pressed = Region.None;
        var at = RegionAt(p);
        if (pressed == at && WantedFor(at) is { } w) ViewWanted?.Invoke(w.Yaw, w.Pitch, RequestKind.Click);
        SetHover(at);
    }

    /// <summary>The view a click on a region leads to.</summary>
    internal (double Yaw, double Pitch)? WantedFor(Region r)
    {
        switch (r.Part)
        {
            case Part.Turn: return (Yaw + (_near.Z > 0 ? 90 : -90), Pitch); // the picture turns clockwise, like the arrow
            case Part.Cube:
            case Part.Neighbour:
                var d = r.Direction;
                if (d.X == 0 && d.Y == 0) return (r.Part == Part.Cube ? 90 : Yaw, d.Z > 0 ? -90 : 90); // from above: north up
                return (Math.Atan2(-d.Y, -d.X) * 180 / Math.PI, Math.Atan2(-d.Z, Math.Sqrt(d.X * d.X + d.Y * d.Y)) * 180 / Math.PI);
            default: return null;
        }
    }

    private void SetHover(Region r)
    {
        if (_hover == r) return;
        _hover = r;
        Cursor = r.Part switch { Part.None => null, Part.Ring => Cursors.SizeWE, _ => Cursors.Hand };
        InvalidateVisual();
    }

    // ---------- Drawing ----------

    protected override void OnRender(DrawingContext dc)
    {
        if (Scale <= 0) return;
        bool below = _near.Z < 0;
        if (!below) DrawRing(dc);
        DrawLetters(dc, behind: true);
        foreach (var s in Sides.Where(Visible)) DrawSide(dc, s);
        if (below) DrawRing(dc);
        DrawLetters(dc, behind: false);
        foreach (var t in Triangles())
        {
            var at = Middle + t.Offset * TriangleAt * Scale;
            dc.PushTransform(new TranslateTransform(at.X, at.Y));
            dc.PushTransform(new RotateTransform(t.Angle));
            dc.DrawGeometry(_hover == new Region(Part.Neighbour, t.Direction) ? ArrowHover : ArrowBrush, null, Triangle);
            dc.Pop();
            dc.Pop();
        }
        if (Facing is { Normal.Z: not 0 }) DrawTurnArrow(dc);
    }

    private static readonly Geometry Triangle = FrozenGeometry("M-6,4 L6,4 L0,-4 Z");

    private void DrawRing(DrawingContext dc)
    {
        var g = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var c = g.Open())
            foreach (var r in new[] { RingOuter, RingInner })
            {
                var pts = Enumerable.Range(0, 72).Select(i => i * Math.PI / 36)
                    .Select(a => Project(new Vector3D(r * Math.Cos(a), r * Math.Sin(a), -Half))).ToList();
                c.BeginFigure(pts[0], true, true);
                c.PolyLineTo(pts.Skip(1).ToList(), true, true);
            }
        g.Freeze();
        dc.DrawGeometry(_hover.Part == Part.Ring ? HoverFill : RingFill, LinePen, g);
    }

    private void DrawLetters(DrawingContext dc, bool behind)
    {
        foreach (var (letter, d) in new[] { ("N", new Vector3D(0, 1, 0)), ("E", new Vector3D(1, 0, 0)), ("S", new Vector3D(0, -1, 0)), ("W", new Vector3D(-1, 0, 0)) })
        {
            if (Vector3D.DotProduct(d, _near) < -1e-6 != behind) continue;
            // Seen from the side the ring is a line: the letter behind the cube would be drawn over the one in front
            if (behind && Math.Abs(_near.Z) < 0.15 && Vector3D.DotProduct(d, _near) < -0.5) continue;
            var at = Project(d * ((RingInner + RingOuter) / 2) + new Vector3D(0, 0, -Half));
            var text = Text(letter, 14);
            dc.DrawText(text, new Point(at.X - text.Width / 2, at.Y - text.Height / 2));
        }
    }

    private void DrawSide(DrawingContext dc, Side s)
    {
        // Side coordinates: 100 x 100, y down
        var o = Project((s.Normal - s.U + s.V) * Half);
        var u = (Project((s.Normal + s.U + s.V) * Half) - o) / 100;
        var v = (Project((s.Normal - s.U - s.V) * Half) - o) / 100;
        dc.PushTransform(new MatrixTransform(u.X, u.Y, v.X, v.Y, o.X, o.Y));
        dc.DrawRectangle(s.Fill, null, new Rect(0, 0, 100, 100));
        if (_hover.Part == Part.Cube)
            for (int i = -1; i <= 1; i++)
                for (int j = -1; j <= 1; j++)
                    if (s.Normal + s.U * i + s.V * j == _hover.Direction)
                        dc.DrawRectangle(HoverFill, null, new Rect(Start(i), Start(-j), Size(i), Size(j)));
        var text = Text(s.Name, s.Name.Length > 5 ? 20 : s.Name.Length > 4 ? 23 : 27);
        dc.DrawText(text, new Point(50 - text.Width / 2, 50 - text.Height / 2));
        dc.Pop();
        // The outline outside the transform, so it is equally thin everywhere
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(o, true, true);
            c.PolyLineTo(new[] { o + u * 100, o + u * 100 + v * 100, o + v * 100 }, true, true);
        }
        g.Freeze();
        dc.DrawGeometry(null, LinePen, g);

        static double Start(int i) => i < 0 ? 0 : i == 0 ? 50 * (1 - EdgePart) : 50 * (1 + EdgePart);
        static double Size(int i) => i == 0 ? 100 * EdgePart : 50 * (1 - EdgePart);
    }

    private void DrawTurnArrow(DrawingContext dc)
    {
        var brush = _hover.Part == Part.Turn ? ArrowHover : ArrowBrush;
        dc.PushTransform(new TranslateTransform(ActualWidth - 26, 26));
        dc.DrawGeometry(null, FrozenPen(brush, 2.5), TurnArc);
        dc.DrawGeometry(brush, null, TurnHead);
        dc.Pop();
    }

    private static readonly Geometry TurnArc = FrozenGeometry("M-12,-16 A 28,28 0 0 1 16,9");
    private static readonly Geometry TurnHead = FrozenGeometry("M10,8 L22,8 L16,17 Z");

    private FormattedText Text(string s, double size) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Bold, size, InkBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var x = new SolidColorBrush(Color.FromRgb(r, g, b));
        x.Freeze();
        return x;
    }

    private static Pen FrozenPen(Brush b, double w)
    {
        var p = new Pen(b, w) { LineJoin = PenLineJoin.Round };
        p.Freeze();
        return p;
    }

    private static Geometry FrozenGeometry(string path)
    {
        var g = Geometry.Parse(path);
        g.Freeze();
        return g;
    }
}
