using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Fm.App.Views;

/// <summary>
/// Walking through the building as a person: Alt (or 🚶 Walk) puts you on the floor under the mouse with your eyes
/// at 1.7 m. W A S D or the arrows walk, Shift runs, a left drag looks around, the wheel changes the speed.
/// You stay on the floor (stairs and ramps up and down), walls stop you, doors and windows let you through.
/// </summary>
public partial class ModelView
{
    private const double EyeHeight = 1.7;
    private const double BodyRadius = 0.25;
    private const double MaxStep = 0.45;          // higher than a stair step, lower than a table
    private const double WalkSpeed = 1.6;         // m/s
    private const double RunFactor = 2.5;
    private const double LookDegreesPerPixel = 0.25;
    private static readonly double[] BodyRayHeights = { 0.55, 1.1, 1.6 }; // above the feet: knees, waist, head

    private static readonly HashSet<string> PassableTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "IFCSPACE", "IFCDOOR", "IFCWINDOW", "IFCOPENINGELEMENT", "IFCVIRTUALELEMENT", "IFCANNOTATION", "IFCGRID", "IFCSITE",
    };

    private bool _walking;
    private Point3D _eye;
    private double _yaw, _pitch;                  // degrees; yaw 0 = +X, pitch 0 = level
    private double _walkSpeedFactor = 1;
    private double _fallSpeed;
    private Point? _lookFrom;
    private readonly Stopwatch _walkClock = new();
    private TimeSpan _lastWalkTick;
    private HashSet<GeometryModel3D>? _passable;
    private string? _walkLevel;
    private (bool Rotate, bool Pan, bool Zoom, bool Move, double Fov)? _beforeWalk;
    private bool _altAlone;

    // For tests
    internal bool IsWalking => _walking;
    internal Point3D WalkEye => _eye;
    internal string? WalkLevel => _walkLevel;

    // ---------- Start and stop ----------

    private void WalkButton_Click(object sender, RoutedEventArgs e)
    {
        if (_walking) StopWalk();
        else
        {
            var center = new Point(Viewport.Viewport.ActualWidth / 2, Viewport.Viewport.ActualHeight / 2);
            var mouse = Mouse.GetPosition(Viewport.Viewport);
            bool over = mouse.X >= 0 && mouse.Y >= 0 && mouse.X <= Viewport.Viewport.ActualWidth && mouse.Y <= Viewport.Viewport.ActualHeight;
            StartWalk(over ? mouse : center);
        }
        WalkButton.IsChecked = _walking;
    }

    /// <summary>Alt (alone, with the mouse over the 3D view) switches walking on and off. Called by the main window.</summary>
    internal bool HandleAltKey(KeyEventArgs e, bool down)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool isAlt = key is Key.LeftAlt or Key.RightAlt;
        if (!isAlt)
        {
            if (down) _altAlone = false; // Alt + another key: not ours (Alt+F, Alt+Tab…)
            return false;
        }
        if (_model is null || !(Viewport.IsMouseOver || _walking)) { _altAlone = false; return false; }
        if (down)
        {
            if (!e.IsRepeat) _altAlone = true;
            return true; // no menu
        }
        if (_altAlone)
        {
            _altAlone = false;
            if (_walking) StopWalk();
            else StartWalk(Mouse.GetPosition(Viewport.Viewport));
            WalkButton.IsChecked = _walking;
        }
        return true; // the menu does not open on Alt
    }

    /// <summary>Starts walking on the floor under a point of the 3D view.</summary>
    internal bool StartWalk(Point screen)
    {
        if (_model is null || Viewport.Camera is not ProjectionCamera cam) return false;
        var dir = cam.LookDirection;
        Point3D at;
        if (Pick(screen) is { } hit)
        {
            at = hit.Point;
            // On a wall (or a door): stand half a metre in front of it, on your side
            if (Math.Abs(hit.Normal.Z) < 0.7)
            {
                var n = new Vector3D(hit.Normal.X, hit.Normal.Y, 0);
                if (Vector3D.DotProduct(n, dir) > 0) n = -n;
                if (n.LengthSquared > 1e-9) { n.Normalize(); at += n * 0.5; }
            }
        }
        else at = cam.Position + dir;
        return StartWalkAt(at, dir);
    }

    /// <summary>Starts walking at a point (the floor below it), looking in a direction (also for tests).</summary>
    internal bool StartWalkAt(Point3D at, Vector3D look)
    {
        if (_model is null) return false;
        if (PlanViewButton.IsChecked == true) PlanViewButton.IsChecked = false; // walking is in 3D
        _passable = null;
        var ground = FloorBelow(new Point3D(at.X, at.Y, at.Z + 0.3), 1000)
                     ?? (_root.Bounds.IsEmpty ? at.Z : Math.Min(at.Z, _root.Bounds.Z));
        _eye = new Point3D(at.X, at.Y, ground + EyeHeight);
        _yaw = Math.Atan2(look.Y, look.X) * 180 / Math.PI;
        _pitch = 0;
        _fallSpeed = 0;

        if (!_walking)
        {
            _beforeWalk = (Viewport.IsRotationEnabled, Viewport.IsPanEnabled, Viewport.IsZoomEnabled, Viewport.IsMoveEnabled,
                (Viewport.Camera as PerspectiveCamera)?.FieldOfView ?? 45);
            Viewport.IsRotationEnabled = false;
            Viewport.IsPanEnabled = false;
            Viewport.IsZoomEnabled = false;
            Viewport.IsMoveEnabled = false;
            Viewport.Orthographic = false;
            if (Viewport.Camera is PerspectiveCamera p) p.FieldOfView = 70;
            _walking = true;
            _walkClock.Restart();
            _lastWalkTick = TimeSpan.Zero;
            CompositionTarget.Rendering += WalkTick;
            PreviewMouseWheel += WalkWheel;
        }
        ApplyWalkCamera();
        UpdateWalkLevel(ground);
        UpdateWalkBanner();
        WalkButton.IsChecked = true;
        Keyboard.Focus(Viewport);
        return true;
    }

    internal void StopWalk()
    {
        if (!_walking) return;
        _walking = false;
        _lookFrom = null;
        CompositionTarget.Rendering -= WalkTick;
        PreviewMouseWheel -= WalkWheel;
        if (Viewport.IsMouseCaptured) Viewport.ReleaseMouseCapture();
        if (_beforeWalk is { } b)
        {
            Viewport.IsRotationEnabled = b.Rotate;
            Viewport.IsPanEnabled = b.Pan;
            Viewport.IsZoomEnabled = b.Zoom;
            Viewport.IsMoveEnabled = b.Move;
            if (Viewport.Camera is PerspectiveCamera p) p.FieldOfView = b.Fov;
        }
        // The view now turns around a point a few metres in front of you
        if (Viewport.Camera is ProjectionCamera cam)
        {
            var d = cam.LookDirection;
            if (d.LengthSquared > 1e-12) { d.Normalize(); cam.LookDirection = d * 5; }
        }
        UpdateRotationPoint();
        WalkButton.IsChecked = false;
        UpdateWalkBanner();
    }

    // ---------- Each frame ----------

    private void WalkTick(object? sender, EventArgs e)
    {
        if (!_walking) return;
        var now = _walkClock.Elapsed;
        var dt = Math.Clamp((now - _lastWalkTick).TotalSeconds, 0, 0.1);
        _lastWalkTick = now;
        if (!IsVisible) return;
        double forward = 0, right = 0;
        bool active = Window.GetWindow(this)?.IsActive == true;
        if (active && !IsTyping())
        {
            if (Keyboard.IsKeyDown(Key.W) || Keyboard.IsKeyDown(Key.Up)) forward += 1;
            if (Keyboard.IsKeyDown(Key.S) || Keyboard.IsKeyDown(Key.Down)) forward -= 1;
            if (Keyboard.IsKeyDown(Key.D) || Keyboard.IsKeyDown(Key.Right)) right += 1;
            if (Keyboard.IsKeyDown(Key.A) || Keyboard.IsKeyDown(Key.Left)) right -= 1;
        }
        bool run = active && (Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift));
        WalkStep(forward, right, dt, run);
    }

    private static bool IsTyping() =>
        Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox or ComboBox { IsEditable: true };

    /// <summary>One step: move (stopped by walls), then stay on the floor (stairs up and down, falling).</summary>
    internal void WalkStep(double forward, double right, double dt, bool run = false)
    {
        if (!_walking) return;
        var before = _eye;
        var yaw = _yaw * Math.PI / 180;
        var f = new Vector3D(Math.Cos(yaw), Math.Sin(yaw), 0);
        var r = new Vector3D(Math.Sin(yaw), -Math.Cos(yaw), 0);
        var wish = f * forward + r * right;
        if (wish.LengthSquared > 1e-12 && dt > 0)
        {
            wish.Normalize();
            var move = wish * WalkSpeed * _walkSpeedFactor * (run ? RunFactor : 1) * dt;
            _eye += Collide(move);
        }
        Gravity(dt);
        if (_eye != before) ApplyWalkCamera();
    }

    /// <summary>The part of a horizontal move that is free; along a wall you slide.</summary>
    private Vector3D Collide(Vector3D move)
    {
        for (int attempt = 0; attempt < 3 && move.LengthSquared > 1e-12; attempt++)
        {
            var len = move.Length;
            var dir = move / len;
            ModelHit? nearest = null;
            foreach (var h in BodyRayHeights)
            {
                var from = new Point3D(_eye.X, _eye.Y, _eye.Z - EyeHeight + h);
                if (Pick(from, dir, len + BodyRadius, IsPassable) is { } hit && (nearest is null || hit.Distance < nearest.Distance))
                    nearest = hit;
            }
            if (nearest is null) return move;
            var free = Math.Max(0, nearest.Distance - BodyRadius);
            var n = new Vector3D(nearest.Normal.X, nearest.Normal.Y, 0);
            if (n.LengthSquared < 1e-9) return dir * Math.Min(free, len);
            n.Normalize();
            if (Vector3D.DotProduct(n, dir) > 0) n = -n;
            // Go up to the wall, then slide along it with what is left
            var slide = move - n * Vector3D.DotProduct(move, n);
            if (free > 1e-4)
                return dir * Math.Min(free, len);
            move = slide;
        }
        return move.LengthSquared > 1e-12 ? new Vector3D() : move;
    }

    private void Gravity(double dt)
    {
        var feet = _eye.Z - EyeHeight;
        var ground = FloorBelow(new Point3D(_eye.X, _eye.Y, feet + MaxStep), 1000);
        if (ground is not { } g)
        {
            _fallSpeed = 0; // nothing below (outside the model): stay at this height
            return;
        }
        if (g > feet + 1e-3)
        {
            feet = Math.Min(g, feet + Math.Max(2.5 * dt, 0.05)); // up a step or a ramp
            _fallSpeed = 0;
        }
        else if (g < feet - 1e-3)
        {
            _fallSpeed = Math.Min(_fallSpeed + 9.81 * dt, 30);
            feet = Math.Max(g, feet - Math.Max(_fallSpeed * dt, 0.01));
        }
        else _fallSpeed = 0;
        _eye.Z = feet + EyeHeight;
        UpdateWalkLevel(g);
    }

    /// <summary>Height of the floor under a point (doors, windows and rooms are not floors).</summary>
    private double? FloorBelow(Point3D from, double maxDistance)
    {
        var hit = Pick(from, new Vector3D(0, 0, -1), maxDistance, IsPassable);
        return hit?.Point.Z;
    }

    private bool IsPassable(GeometryModel3D gm)
    {
        if (_passable is null)
        {
            _passable = new HashSet<GeometryModel3D>(_gridModels);
            if (_model is not null)
                foreach (var (label, parts) in _parts)
                    if (_model.Elements.TryGetValue(label, out var el) && PassableTypes.Contains(el.IfcType))
                        foreach (var (m, _) in parts) _passable.Add(m);
        }
        return _passable.Contains(gm);
    }

    private void UpdateWalkLevel(double ground)
    {
        var hit = Pick(new Point3D(_eye.X, _eye.Y, ground + 0.05), new Vector3D(0, 0, -1), 0.5, IsPassable);
        var level = hit is not null && _labelByModel.TryGetValue(hit.Part, out var label) ? _model?.Find(label)?.Storey : null;
        if (level is not null && level != _walkLevel)
        {
            _walkLevel = level;
            UpdateWalkBanner();
        }
    }

    private void ApplyWalkCamera()
    {
        if (Viewport.Camera is not ProjectionCamera cam) return;
        var yaw = _yaw * Math.PI / 180;
        var pitch = _pitch * Math.PI / 180;
        var look = new Vector3D(Math.Cos(pitch) * Math.Cos(yaw), Math.Cos(pitch) * Math.Sin(yaw), Math.Sin(pitch));
        cam.Position = _eye;
        cam.LookDirection = look * 2;
        cam.UpDirection = new Vector3D(0, 0, 1);
    }

    // ---------- Looking around (left drag) and speed (wheel) ----------

    /// <summary>Left button pressed while walking: looking around starts. Returns true when used.</summary>
    private bool WalkMouseDown(MouseButtonEventArgs e)
    {
        if (!_walking || SectionButton.IsChecked == true || IsAligning) return false;
        _lookFrom = e.GetPosition(Viewport);
        Viewport.CaptureMouse();
        Keyboard.Focus(Viewport);
        return true;
    }

    private bool WalkMouseMove(MouseEventArgs e)
    {
        if (_lookFrom is not { } from) return false;
        if (e.LeftButton != MouseButtonState.Pressed) { _lookFrom = null; return false; }
        var p = e.GetPosition(Viewport);
        var d = p - from;
        _lookFrom = p;
        _yaw -= d.X * LookDegreesPerPixel;
        _pitch = Math.Clamp(_pitch - d.Y * LookDegreesPerPixel, -85, 85);
        ApplyWalkCamera();
        e.Handled = true;
        return true;
    }

    private void WalkMouseUp()
    {
        if (_lookFrom is null) return;
        _lookFrom = null;
        if (Viewport.IsMouseCaptured) Viewport.ReleaseMouseCapture();
    }

    private void WalkWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_walking || !Viewport.IsMouseOver) return;
        _walkSpeedFactor = Math.Clamp(_walkSpeedFactor * (e.Delta > 0 ? 1.25 : 0.8), 0.25, 8);
        UpdateWalkBanner();
        e.Handled = true;
    }

    /// <summary>Keys the walk uses are not passed on (no rotation, no tree navigation). Esc stops walking.</summary>
    internal bool HandleWalkKey(Key key)
    {
        if (!_walking) return false;
        switch (key)
        {
            case Key.Escape: StopWalk(); return true;
            case Key.W or Key.A or Key.S or Key.D or Key.Up or Key.Down or Key.Left or Key.Right: return !IsTyping();
            case Key.Space: return true; // no "fit" while walking
            default: return false;
        }
    }

    private void UpdateWalkBanner()
    {
        WalkBanner.Visibility = _walking ? Visibility.Visible : Visibility.Collapsed;
        HintText.Visibility = _walking ? Visibility.Collapsed : Visibility.Visible;
        if (!_walking) return;
        WalkTitle.Text = "🚶 Walking" + (_walkLevel is { } l ? " · " + l : "") + (Math.Abs(_walkSpeedFactor - 1) > 0.01 ? $" · speed ×{_walkSpeedFactor:0.##}" : "");
    }
}
