using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using HelixToolkit.Wpf;

namespace Fm.App.Views;

/// <summary>
/// The wheel zooms to what is under the mouse, and that point stays under the mouse. There is no limit: near a surface
/// the steps get a smallest size, so the view goes on through it (into the room behind a wall).
/// </summary>
public partial class ModelView
{
    /// <summary>One step of the wheel goes this part of the way to the point under the mouse.</summary>
    private const double ZoomPart = 0.2;
    /// <summary>The smallest step, in metres: small enough to look at a lock, large enough to get through a wall.</summary>
    private const double SmallestStep = 0.12;

    private void Viewport_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (_walking || e.Handled) return;
        StopCubeTurn();
        ZoomAt(e.GetPosition(Viewport.Viewport), e.Delta / 120.0);
        e.Handled = true;
    }

    /// <summary>Zooms in (steps &gt; 0) or out at a point of the view.</summary>
    internal void ZoomAt(Point screen, double steps)
    {
        if (steps == 0 || Viewport.Camera is not ProjectionCamera cam) return;
        // A move of the camera that is still going on (Fit, Zoom to…) ends where it is now
        var (position, look, up) = (cam.Position, cam.LookDirection, cam.UpDirection);
        cam.BeginAnimation(ProjectionCamera.PositionProperty, null);
        cam.BeginAnimation(ProjectionCamera.LookDirectionProperty, null);
        cam.BeginAnimation(ProjectionCamera.UpDirectionProperty, null);
        (cam.Position, cam.LookDirection, cam.UpDirection) = (position, look, up);

        if (cam is OrthographicCamera ortho)
        {
            var width = ortho.Width;
            ortho.BeginAnimation(OrthographicCamera.WidthProperty, null);
            ortho.Width = width;
            if (Viewport3DHelper.GetRay(Viewport.Viewport, screen) is not { } r) return;
            var newWidth = Math.Clamp(width * Math.Pow(1 - ZoomPart, steps), 0.01, 1e6);
            // The point under the mouse, moved into the plane of the camera
            var d = look;
            d.Normalize();
            var side = r.Origin - position;
            side -= d * Vector3D.DotProduct(side, d);
            ortho.Width = newWidth;
            ortho.Position = position + side * (1 - newWidth / width);
            return;
        }

        if (Viewport3DHelper.GetRay(Viewport.Viewport, screen) is not { } ray) return;
        var dir = ray.Direction;
        if (dir.LengthSquared < 1e-24) return;
        dir.Normalize();
        for (int i = 0, n = Math.Clamp((int)Math.Ceiling(Math.Abs(steps)), 1, 20); i < n; i++)
        {
            var part = Math.Min(1, Math.Abs(steps) - i);
            var distance = Pick(position, dir)?.Distance ?? DistanceToModel(position);
            position += dir * (steps > 0 ? part * Math.Max(distance * ZoomPart, SmallestStep)
                                         : -part * Math.Max(distance, 1) * (1 / (1 - ZoomPart) - 1));
        }
        cam.Position = position;
        if (steps < 0 && !_root.Bounds.IsEmpty && !_root.Bounds.Contains(position)) SetLens(inRoom: false); // out of the building
        var forward = look;
        forward.Normalize();
        // The length of the look direction is the distance of what you look at (panning uses it)
        var ahead = Pick(position, dir)?.Distance ?? DistanceToModel(position);
        cam.LookDirection = forward * Math.Max(ahead * Vector3D.DotProduct(dir, forward), 0.3);
    }

    /// <summary>With no element under the mouse: how far the model is (or 2 m inside it).</summary>
    private double DistanceToModel(Point3D p)
    {
        var b = _root.Bounds;
        if (b.IsEmpty) return 10;
        double dx = Math.Max(Math.Max(b.X - p.X, p.X - b.X - b.SizeX), 0),
               dy = Math.Max(Math.Max(b.Y - p.Y, p.Y - b.Y - b.SizeY), 0),
               dz = Math.Max(Math.Max(b.Z - p.Z, p.Z - b.Z - b.SizeZ), 0);
        return Math.Max(Math.Sqrt(dx * dx + dy * dy + dz * dz), 2);
    }

    /// <summary>Panning moves the point under the mouse with the mouse, near and far.</summary>
    private void PanDepthAtMouse(Point screen)
    {
        if (_walking || Viewport.Camera is not PerspectiveCamera cam || Pick(screen) is not { } hit) return;
        var forward = cam.LookDirection;
        if (forward.LengthSquared < 1e-24) return;
        forward.Normalize();
        var depth = Vector3D.DotProduct(hit.Point - cam.Position, forward);
        if (depth > 0.05) cam.LookDirection = forward * depth;
    }
}
