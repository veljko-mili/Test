using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Fm.App.Views;

/// <summary>Moves the camera when the view cube (ViewCube.cs) asks for a view.</summary>
public partial class ModelView
{
    private const double CubeTurnMs = 350;

    private sealed record CubeTurn(double Yaw0, double Pitch0, double Yaw1, double Pitch1, Point3D Target0, Point3D Target1, double Distance0, double Distance1);

    private CubeTurn? _cubeTurn;
    private readonly Stopwatch _cubeClock = new();
    private (Point3D Target, double Distance)? _cubeDrag;

    // For tests
    internal bool IsCubeTurning => _cubeTurn is not null;

    private void InitViewCube()
    {
        Cube.ViewWanted += CubeWantsView;
        Viewport.CameraChanged += (_, _) => UpdateCube();
        Viewport.Loaded += (_, _) => UpdateCube();
        // The mouse in the 3D view takes over from a turn that is still going on
        Viewport.PreviewMouseDown += (_, _) => StopCubeTurn();
        Viewport.PreviewMouseWheel += (_, _) => StopCubeTurn();
        Unloaded += (_, _) => StopCubeTurn();
    }

    private void UpdateCube()
    {
        if (Viewport.Camera is ProjectionCamera cam) Cube.SetCamera(cam.LookDirection, cam.UpDirection);
    }

    private void CubeWantsView(double yaw, double pitch, ViewCube.RequestKind kind)
    {
        if (Viewport.Camera is not ProjectionCamera) return;
        StopCubeTurn();
        if (_walking)
        {
            // Walking: you stay where you are and turn your head
            _yaw = yaw;
            _pitch = Math.Clamp(pitch, -85, 85);
            ApplyWalkCamera();
            return;
        }
        SetLens(inRoom: false);
        if (PlanViewButton.IsChecked == true && pitch > -89.9) PlanViewButton.IsChecked = false; // other views are in 3D
        var cam = (ProjectionCamera)Viewport.Camera;
        if (kind == ViewCube.RequestKind.DragStart) { _cubeDrag = CubeTarget(cam); return; }
        if (kind == ViewCube.RequestKind.Drag)
        {
            var (target, distance) = _cubeDrag ??= CubeTarget(cam);
            LookAtFrom(cam, target, distance, yaw, pitch);
            return;
        }

        var (t0, d0) = CubeTarget(cam);
        var t1 = t0;
        var d1 = d0;
        if (_selection.Count > 0 && BoundsOf(_selection) is { IsEmpty: false } box) t1 = Center(box);
        else if (WholeModelDistance(cam) is { } whole)
        {
            // Around the middle of the model, far enough to see all of it from the new side
            t1 = Center(_root.Bounds);
            var look = cam.LookDirection;
            look.Normalize();
            d0 = Math.Max(Vector3D.DotProduct(t1 - cam.Position, look), 0.1);
            t0 = cam.Position + look * d0;
            d1 = Math.Max(d0, whole);
        }
        var (yaw0, pitch0) = ViewCube.Angles(cam.LookDirection, cam.UpDirection);
        yaw = yaw0 + Math.IEEERemainder(yaw - yaw0, 360); // the short way round
        _cubeTurn = new CubeTurn(yaw0, pitch0, yaw, pitch, t0, t1, d0, OutsideModel(t1, d1, yaw, pitch));
        _cubeClock.Restart();
        CompositionTarget.Rendering += CubeTurnTick;
    }

    private void CubeTurnTick(object? sender, EventArgs e)
    {
        if (_cubeTurn is not { } t || Viewport.Camera is not ProjectionCamera cam) { StopCubeTurn(); return; }
        var f = Math.Min(1, _cubeClock.Elapsed.TotalMilliseconds / CubeTurnMs);
        var s = f * f * (3 - 2 * f);
        LookAtFrom(cam, t.Target0 + (t.Target1 - t.Target0) * s, t.Distance0 + (t.Distance1 - t.Distance0) * s,
            t.Yaw0 + (t.Yaw1 - t.Yaw0) * s, t.Pitch0 + (t.Pitch1 - t.Pitch0) * s);
        if (f >= 1) StopCubeTurn();
    }

    private void StopCubeTurn()
    {
        if (_cubeTurn is null) return;
        _cubeTurn = null;
        CompositionTarget.Rendering -= CubeTurnTick;
    }

    private static void LookAtFrom(ProjectionCamera cam, Point3D target, double distance, double yaw, double pitch)
    {
        var (look, up) = ViewCube.Directions(yaw, pitch);
        cam.Position = target - look * distance;
        cam.LookDirection = look * distance;
        cam.UpDirection = up;
    }

    /// <summary>
    /// The point the view turns around, on the line of sight: next to the selection, or else what is in the middle of
    /// the view, or else next to the middle of the model.
    /// </summary>
    private (Point3D Target, double Distance) CubeTarget(ProjectionCamera cam)
    {
        var look = cam.LookDirection;
        var length = Math.Max(look.Length, 0.1);
        look.Normalize();
        double d = 0;
        if (_selection.Count > 0 && BoundsOf(_selection) is { IsEmpty: false } sel)
            d = Vector3D.DotProduct(Center(sel) - cam.Position, look);
        if (d <= 0.1 && Pick(cam.Position, look) is { } hit) d = hit.Distance;
        if (d <= 0.1 && !_root.Bounds.IsEmpty) d = Vector3D.DotProduct(Center(_root.Bounds) - cam.Position, look);
        if (d <= 0.1) d = length;
        return (cam.Position + look * d, d);
    }

    /// <summary>
    /// Zoomed out to (about) the whole model: the distance at which all of it is in sight; null when looking at a detail.
    /// </summary>
    private double? WholeModelDistance(ProjectionCamera cam)
    {
        var b = _root.Bounds;
        if (b.IsEmpty || b.Contains(cam.Position)) return null;
        var radius = new Vector3D(b.SizeX, b.SizeY, b.SizeZ).Length / 2;
        var distance = (Center(b) - cam.Position).Length;
        if (cam is OrthographicCamera o) return o.Width > radius ? distance : null;
        // The field of view is that of the width; the height may be the smaller one
        var half = Math.Tan(((cam as PerspectiveCamera)?.FieldOfView ?? 45) * Math.PI / 360);
        half *= Math.Min(1, Viewport.ActualHeight / Math.Max(Viewport.ActualWidth, 1));
        var fit = radius / Math.Sin(Math.Atan(half));
        return distance > fit * 0.6 ? fit : null;
    }

    /// <summary>A distance from the target at which the eye is not inside the model (e.g. TOP while close to a wall).</summary>
    private double OutsideModel(Point3D target, double distance, double yaw, double pitch)
    {
        var b = _root.Bounds;
        if (b.IsEmpty) return distance;
        var back = -ViewCube.Directions(yaw, pitch).Look;
        if (!b.Contains(target + back * distance)) return distance;
        double exit = double.PositiveInfinity;
        Side(target.X, back.X, b.X, b.X + b.SizeX);
        Side(target.Y, back.Y, b.Y, b.Y + b.SizeY);
        Side(target.Z, back.Z, b.Z, b.Z + b.SizeZ);
        return double.IsInfinity(exit) ? distance : Math.Max(distance, exit * 1.05 + 2);

        void Side(double o, double d, double min, double max)
        {
            if (Math.Abs(d) > 1e-9) exit = Math.Min(exit, ((d > 0 ? max : min) - o) / d);
        }
    }
}
