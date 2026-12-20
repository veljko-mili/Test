using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Fm.App.Views;

/// <summary>Measuring how smoothly the view turns, and drawing the model with few large meshes.</summary>
public partial class ModelView
{
    /// <summary>Turns the camera around its target for a number of frames and returns frames per second.</summary>
    internal Task<double> MeasureFps(int frames = 90, double degreesPerFrame = 2)
    {
        var tcs = new TaskCompletionSource<double>();
        var cam = Viewport.Camera as ProjectionCamera;
        if (cam is null) { tcs.SetResult(0); return tcs.Task; }
        var target = cam.Position + cam.LookDirection;
        int n = -5; // a few frames to settle first
        var sw = new Stopwatch();
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            if (n == 0) sw.Start();
            if (n++ >= frames)
            {
                CompositionTarget.Rendering -= handler;
                tcs.TrySetResult(frames / sw.Elapsed.TotalSeconds);
                return;
            }
            var rot = new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 0, 1), degreesPerFrame), target);
            var pos = rot.Transform(cam.Position);
            cam.Position = pos;
            cam.LookDirection = target - pos;
        };
        CompositionTarget.Rendering += handler;
        return tcs.Task;
    }

    /// <summary>
    /// Frames per second of the graphics card alone: the camera turns and DirectX draws a frame each step
    /// (without waiting for the screen). 0 when WPF draws the model.
    /// </summary>
    internal double MeasureDirectXFps(int frames = 60, double degreesPerFrame = 2)
    {
        if (!IsDirectX || DxView.RenderHost is not { } host || Viewport.Camera is not ProjectionCamera cam) return 0;
        var target = cam.Position + cam.LookDirection;
        var sw = new Stopwatch();
        for (int i = -3; i < frames; i++)
        {
            if (i == 0) sw.Start();
            var rot = new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 0, 1), degreesPerFrame), target);
            var pos = rot.Transform(cam.Position);
            cam.Position = pos;
            cam.LookDirection = target - pos;
            SyncDxCamera();
            host.UpdateAndRender();
        }
        // The last frame must really be finished: reading it back waits for the graphics card
        _ = HelixToolkit.Wpf.SharpDX.ViewportExtensions.RenderBitmap(DxView);
        return frames / sw.Elapsed.TotalSeconds;
    }

    internal IEnumerable<int> ElementLabels() => _parts.Keys;
    internal void FlushDisplay_ForTests() => FlushDisplay();

    /// <summary>For measurements: merges every chunk again.</summary>
    internal void RedrawAll_ForTests()
    {
        foreach (var c in _chunkOf.Values.Distinct()) MergeChunk(c);
    }

    /// <summary>For measurements: shows or hides the edge lines without rebuilding them.</summary>
    internal void ShowEdgeLines_ForTests(bool show)
    {
        if (IsDirectX) { _dxEdges.Visibility = show ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed; return; }
        if (show && !Viewport.Children.Contains(_edgeLines)) Viewport.Children.Add(_edgeLines);
        if (!show) Viewport.Children.Remove(_edgeLines);
    }
}
