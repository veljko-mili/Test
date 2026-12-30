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
    /// <summary>Culling for the current camera, done now (not in the background).</summary>
    internal void CullNow()
    {
        if (!IsDirectX || !_cullingOn || CullCamera() is not { } cam || Viewport.Camera is not ProjectionCamera pc) return;
        UpdateSizeCulling();
        if (_occludersDirty || _occluders is null) CollectOccluders();
        var chunks = _chunks.Where(c => !c.Bounds.IsEmpty).ToList();
        var view = new DepthView(pc.Position, pc.LookDirection, pc.UpDirection, cam.Ortho, cam.PixelsPerMetre, Viewport.ActualWidth, Viewport.ActualHeight);
        var sw = Stopwatch.StartNew();
        var hidden = OcclusionTest(_occluders!, chunks.Select(c => c.Bounds).ToArray(), view);
        _occlusionMs = sw.Elapsed.TotalMilliseconds;
        for (int i = 0; i < chunks.Count; i++) { chunks[i].Occluded = hidden[i]; ApplyChunkCulling(chunks[i]); }
    }

    /// <summary>
    /// The share of pixels that differ between the view drawn with everything and drawn with less (far, small and
    /// hidden things left out): it should be tiny.
    /// </summary>
    internal double CullingPixelDifference(string? saveTo = null)
    {
        if (!IsDirectX) return 0;
        var was = _cullingOn;
        // The model alone: the edges rest while the view moves on a slow computer, which would differ between the two pictures
        var edges = _dxEdges.Visibility;
        _dxEdges.Visibility = System.Windows.Visibility.Collapsed;
        SetCulling(false);
        var all = HelixToolkit.Wpf.SharpDX.ViewportExtensions.RenderBitmap(DxView);
        SetCulling(true);
        CullNow();
        var less = HelixToolkit.Wpf.SharpDX.ViewportExtensions.RenderBitmap(DxView);
        SetCulling(was);
        _dxEdges.Visibility = edges;
        int w = all.PixelWidth, h = all.PixelHeight, stride = w * 4;
        var a = new byte[stride * h];
        var b = new byte[stride * h];
        all.CopyPixels(a, stride, 0);
        less.CopyPixels(b, stride, 0);
        int diff = 0;
        var marks = new byte[a.Length];
        for (int i = 0; i < a.Length; i += 4)
        {
            bool d = Math.Abs(a[i] - b[i]) > 40 || Math.Abs(a[i + 1] - b[i + 1]) > 40 || Math.Abs(a[i + 2] - b[i + 2]) > 40;
            if (d) diff++;
            // The difference picture: changed pixels red over a faint copy
            marks[i] = d ? (byte)0 : (byte)(200 + a[i] / 5); marks[i + 1] = d ? (byte)0 : (byte)(200 + a[i + 1] / 5);
            marks[i + 2] = d ? (byte)255 : (byte)(200 + a[i + 2] / 5); marks[i + 3] = 255;
        }
        if (saveTo is not null)
        {
            void Save(System.Windows.Media.Imaging.BitmapSource bmp, string name)
            {
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                using var fs = System.IO.File.Create(System.IO.Path.Combine(saveTo, name + ".png"));
                enc.Save(fs);
            }
            Save(all, "27-everything");
            Save(less, "27-less");
            Save(System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, marks, stride), "27-difference");
        }
        return diff / (double)(w * h);
    }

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
            CullNow(); // what the background check would decide for this view
            host.UpdateAndRender();
        }
        // The last frame must really be finished: reading it back waits for the graphics card
        _ = HelixToolkit.Wpf.SharpDX.ViewportExtensions.RenderBitmap(DxView);
        return frames / sw.Elapsed.TotalSeconds;
    }

    /// <summary>
    /// How many times a second the screen is drawn while only the mark of the camera moves on the plan: with the plan kept
    /// as a picture, or drawn again each time (as before v0.2.4).
    /// </summary>
    internal Task<double> MeasurePlanFpsAsync(bool cached, int frames = 40)
    {
        Plan.CachePlan = cached;
        var tcs = new TaskCompletionSource<double>();
        var sw = new Stopwatch();
        var middle = Plan.ToWorld(new System.Windows.Point(Plan.ActualWidth / 2, Plan.ActualHeight / 2));
        int n = -5;
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            if (++n == 0) sw.Start();
            if (n >= frames)
            {
                CompositionTarget.Rendering -= handler;
                Plan.CachePlan = true;
                tcs.TrySetResult(frames / sw.Elapsed.TotalSeconds);
                return;
            }
            var a = n * 0.12;
            Plan.ShowCamera((new System.Windows.Point(middle.X + Math.Cos(a) * 3, middle.Y + Math.Sin(a) * 3), new System.Windows.Vector(Math.Cos(a * 2), Math.Sin(a * 2)), 0.6));
        };
        CompositionTarget.Rendering += handler;
        return tcs.Task;
    }

    /// <summary>For measurements: seconds for rays as walking sends them, from many places on the plan.</summary>
    internal double MeasureRays(int rays)
    {
        var b = _root.Bounds;
        if (b.IsEmpty) return 0;
        var random = new Random(1);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < rays; i++)
        {
            var from = new Point3D(b.X + random.NextDouble() * b.SizeX, b.Y + random.NextDouble() * b.SizeY, b.Z + random.NextDouble() * b.SizeZ);
            var a = random.NextDouble() * 2 * Math.PI;
            Pick(from, i % 4 == 0 ? new Vector3D(0, 0, -1) : new Vector3D(Math.Cos(a), Math.Sin(a), 0), i % 4 == 0 ? 1000 : 0.6);
        }
        return sw.Elapsed.TotalSeconds;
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
