using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Fm.App;
using Fm.App.ViewModels;
using Fm.App.Views;
using Fm.Core;
using Fm.Ifc;

/// <summary>
/// Runs the real WPF window (without a user): checks that the XAML, dialogs and the 3D model load,
/// and saves screenshots to TestResults/screenshots.
/// </summary>
public class MainWindowTests
{
    /// <summary>A 12 x 10 m plan in millimetres: outline, an inner wall and a column.</summary>
    private static void WritePlan(string path)
    {
        var doc = new ACadSharp.CadDocument();
        doc.Header.InsUnits = ACadSharp.Types.Units.UnitsType.Millimeters;
        var walls = new ACadSharp.Tables.Layer("A-WALL") { Color = new ACadSharp.Color(1) };
        doc.Layers.Add(walls);
        doc.Entities.Add(new ACadSharp.Entities.LwPolyline(new[] { (0, 0), (12000, 0), (12000, 10000), (0, 10000) }
            .Select(p => new ACadSharp.Entities.LwPolyline.Vertex(new CSMath.XY(p.Item1, p.Item2)))) { IsClosed = true, Layer = walls });
        doc.Entities.Add(new ACadSharp.Entities.Line { StartPoint = new CSMath.XYZ(6000, 0, 0), EndPoint = new CSMath.XYZ(6000, 10000, 0), Layer = walls });
        doc.Entities.Add(new ACadSharp.Entities.Circle { Center = new CSMath.XYZ(3000, 5000, 0), Radius = 300 });
        ACadSharp.IO.DxfWriter.Write(path, doc);
    }

    /// <summary>A 160 x 100 m floor in millimetres: 1000 rooms, each with a door and a table with 4 chairs.</summary>
    private static void WriteHeavyPlan(string path)
    {
        var doc = new ACadSharp.CadDocument();
        doc.Header.InsUnits = ACadSharp.Types.Units.UnitsType.Millimeters;
        var walls = new ACadSharp.Tables.Layer("A-WALL") { Color = new ACadSharp.Color(1) };
        var furn = new ACadSharp.Tables.Layer("I-FURN") { Color = new ACadSharp.Color(8) };
        var doors = new ACadSharp.Tables.Layer("A-DOOR") { Color = new ACadSharp.Color(3) };
        doc.Layers.Add(walls); doc.Layers.Add(furn); doc.Layers.Add(doors);
        var door = new ACadSharp.Tables.BlockRecord("DOOR");
        door.Entities.Add(new ACadSharp.Entities.Line { StartPoint = new CSMath.XYZ(0, 0, 0), EndPoint = new CSMath.XYZ(900, 0, 0) });
        door.Entities.Add(new ACadSharp.Entities.Arc { Center = new CSMath.XYZ(0, 0, 0), Radius = 900, StartAngle = 0, EndAngle = Math.PI / 2 });
        doc.BlockRecords.Add(door);
        var table = new ACadSharp.Tables.BlockRecord("TABLE4");
        table.Entities.Add(new ACadSharp.Entities.LwPolyline(new[] { (-600, -400), (600, -400), (600, 400), (-600, 400) }
            .Select(p => new ACadSharp.Entities.LwPolyline.Vertex(new CSMath.XY(p.Item1, p.Item2)))) { IsClosed = true });
        foreach (var (x, y) in new[] { (-300, -650), (300, -650), (-300, 650), (300, 650) })
            table.Entities.Add(new ACadSharp.Entities.Circle { Center = new CSMath.XYZ(x, y, 0), Radius = 220 });
        doc.BlockRecords.Add(table);
        for (int i = 0; i < 40; i++)
            for (int j = 0; j < 25; j++)
            {
                double x = i * 4000, y = j * 4000;
                doc.Entities.Add(new ACadSharp.Entities.LwPolyline(new[] { (x, y), (x + 4000, y), (x + 4000, y + 4000), (x, y + 4000) }
                    .Select(p => new ACadSharp.Entities.LwPolyline.Vertex(new CSMath.XY(p.Item1, p.Item2)))) { IsClosed = true, Layer = walls });
                doc.Entities.Add(new ACadSharp.Entities.Insert(door) { InsertPoint = new CSMath.XYZ(x + 500, y, 0), Layer = doors });
                doc.Entities.Add(new ACadSharp.Entities.Insert(table) { InsertPoint = new CSMath.XYZ(x + 2000, y + 2200, 0), Layer = furn });
            }
        ACadSharp.IO.DxfWriter.Write(path, doc);
    }

    /// <summary>Measures the longest time the UI thread did not respond (a timer that should tick every 20 ms).</summary>
    private sealed class StallMeter : IDisposable
    {
        private readonly DispatcherTimer _timer;
        private DateTime _last = DateTime.UtcNow;
        public TimeSpan Longest { get; private set; }

        public StallMeter()
        {
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Input, (_, _) =>
            {
                var now = DateTime.UtcNow;
                if (now - _last > Longest) Longest = now - _last;
                _last = now;
            }, Dispatcher.CurrentDispatcher);
        }

        public void Reset() { _last = DateTime.UtcNow; Longest = TimeSpan.Zero; }
        public void Dispose() => _timer.Stop();
    }

    private static string? SamplePath()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var p = Path.Combine(dir, "tests", "data", "AC20-FZK-Haus.ifc");
            if (File.Exists(p)) return p;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    /// <summary>A large public IFC (downloaded by CI) to measure opening times; null when it is not there.</summary>
    private static string? BigSamplePath()
    {
        var sample = SamplePath();
        var p = sample is null ? null : Path.Combine(Path.GetDirectoryName(sample)!, "big.ifc");
        return p is not null && File.Exists(p) ? p : null;
    }

    /// <summary>A second public model (a different building), for showing several models together.</summary>
    private static string? SecondSamplePath()
    {
        var sample = SamplePath();
        var p = sample is null ? null : Path.Combine(Path.GetDirectoryName(sample)!, "second.ifc");
        return p is not null && File.Exists(p) ? p : null;
    }

    /// <summary>Opens the project's model twice: the first time builds the 3D geometry and saves it, the second reads it.</summary>
    private static (LoadTimings First, LoadTimings Second) MeasureOpening(MainWindow w, string name, TimeSpan timeout)
    {
        var mv = w.ModelView;
        var ifc = ((MainViewModel)w.DataContext).ModelPath!;
        Fm.Ifc.GeometryCache.Delete(ifc);
        var first = mv.ReloadModelAsync();
        PumpUntil(() => first.IsCompleted && mv.IsModelLoaded, timeout);
        var t1 = mv.LastLoadTimings!;
        Assert.False(t1.FromCache);
        Assert.NotNull(mv.CacheSaveTask);
        PumpUntil(() => mv.CacheSaveTask!.IsCompleted, timeout);
        Assert.True(mv.CacheSaveTask!.Result, "The 3D cache was not written");
        PumpUntil(() => !mv.IsBuildingEdges, timeout);
        Pump(200);
        var parts = mv.VisiblePartCount;
        var cacheSize = new FileInfo(Fm.Ifc.GeometryCache.PathFor(ifc)).Length;

        var second = mv.ReloadModelAsync();
        PumpUntil(() => second.IsCompleted && mv.IsModelLoaded, timeout);
        var t2 = mv.LastLoadTimings!;
        Assert.True(t2.FromCache, "The second opening did not use the 3D cache");
        Assert.Equal(parts, mv.VisiblePartCount);
        PumpUntil(() => !mv.IsBuildingEdges, timeout);
        Pump(200);
        Console.WriteLine($"=== Opening {name} ({new FileInfo(ifc).Length / 1048576.0:0.0} MB, 3D cache {cacheSize / 1048576.0:0.0} MB)");
        Console.WriteLine("--- first opening (no cache):\n" + t1);
        Console.WriteLine("--- second opening (cache):\n" + t2);
        Console.WriteLine($"=== {name}: {t1.Total.TotalSeconds:0.0} s -> {t2.Total.TotalSeconds:0.0} s");
        return (t1, t2);
    }

    private static double Fps(ModelView mv)
    {
        var t = mv.MeasureFps();
        PumpUntil(() => t.IsCompleted, TimeSpan.FromMinutes(5));
        return t.Result;
    }

    /// <summary>How smoothly the view turns: frames per second in several variants.</summary>
    private static void MeasureTurning(MainWindow w, string name)
    {
        var mv = w.ModelView;
        mv.FitSmart();
        Pump(500);
        Console.WriteLine($"=== Turning {name}: {mv.ScenePartCount} parts, {mv.EdgeSegmentCount} edge segments");
        var normal = Fps(mv);
        mv.ShowEdgeLines_ForTests(false);
        Pump(200);
        var noEdges = Fps(mv);
        mv.ShowEdgeLines_ForTests(true);
        Pump(200);
        // A click: the element turns blue (its chunk is merged again)
        var label = mv.ElementLabels().First();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        mv.SetSelection(new[] { label });
        mv.FlushDisplay_ForTests();
        var select = sw.Elapsed.TotalMilliseconds;
        // Everything changes colour (e.g. a section across the whole model)
        sw.Restart();
        mv.RedrawAll_ForTests();
        var all = sw.Elapsed.TotalMilliseconds;
        mv.ClearSelection_ForTests();
        Pump(200);
        Console.WriteLine($"Drawn as {mv.DisplayMeshCount} meshes; selecting one element {select:0} ms, redrawing everything {all:0} ms");
        Console.WriteLine($"FPS {name}: {normal:0.0} (edges hidden while turning) · without edges {noEdges:0.0}");
        Console.WriteLine($"Renderer: {mv.RendererInfo}; DirectX alone: {mv.MeasureDirectXFps():0.0} fps");

        // v0.1.7: drawing less (far and small, simplified, hidden behind others)
        if (mv.IsDirectX)
        {
            mv.FitSmart();
            Pump(300);
            mv.SetCulling(false);
            var everything = mv.MeasureDirectXFps();
            mv.SetCulling(true);
            var less = mv.MeasureDirectXFps();
            mv.FitSmart();
            Pump(300);
            mv.CullNow();
            var st = mv.CullingStats;
            Console.WriteLine($"Culling {name}: {st.Drawn} of {st.Chunks} pieces drawn, {st.TooSmall} far and small, {st.Occluded} hidden, {st.Coarse} simplified; "
                              + $"{st.Triangles / 1000}k of {st.AllTriangles / 1000}k triangles; hidden check {mv.OcclusionMs:0} ms");
            Console.WriteLine($"FPS {name} (DirectX): everything {everything:0.0} · drawing less {less:0.0}");
            var diff = mv.CullingPixelDifference(ScreenshotDir());
            Console.WriteLine($"Culling {name}: {diff:P2} of the pixels differ");
            Assert.True(st.Drawn > 0);
            Assert.True(diff < 0.03, $"Drawing less changed {diff:P1} of the picture");
            mv.ShowStatsBox.IsChecked = true;
            mv.CullNow();
            Pump(700);
            Screenshot((FrameworkElement)w.Content, "26-" + name.Replace(' ', '-') + "-stats");
            mv.ShowStatsBox.IsChecked = false;

            // v0.1.9: black edges, thinner with the distance and none far away
            var edges = mv.EdgeStats;
            Console.WriteLine($"Edges {name}: {edges.Drawn} of {edges.Chunks} pieces have edges, {edges.Thinner} of them thinner");
            Assert.True(edges.Chunks > 0);
            Assert.True(edges.Drawn < edges.Chunks || edges.Thinner > 0, "Far away every edge is still drawn in full");
            Screenshot((FrameworkElement)w.Content, "28-" + name.Replace(' ', '-') + "-edges");
            foreach (var (times, shot) in new[] { (2.5, "29-edges-near"), (2.5, "30-edges-nearer") })
            {
                var cam = (System.Windows.Media.Media3D.ProjectionCamera)mv.Viewport.Camera;
                var step = cam.LookDirection * (1 - 1 / times);
                cam.Position += step;
                cam.LookDirection -= step;
                Pump(500);
                var e2 = mv.EdgeStats;
                Console.WriteLine($"Edges {shot}: {e2.Drawn} of {e2.Chunks} drawn, {e2.Thinner} thinner");
                Screenshot((FrameworkElement)w.Content, shot);
            }
            mv.FitSmart();
            Pump(400);
        }
    }

    /// <summary>v0.1.9: clicks on the view cube turn the camera; the whole model stays in sight.</summary>
    private static void TestViewCube(MainWindow w)
    {
        var mv = w.ModelView;
        var cube = mv.Cube;
        Assert.False(mv.Viewport.ShowViewCube);
        Assert.False(mv.Viewport.ShowCoordinateSystem);
        void Click(Fm.App.Views.ViewCube.Part part, System.Windows.Media.Media3D.Vector3D dir, string? shot = null)
        {
            var wanted = new Fm.App.Views.ViewCube.Region(part, dir);
            Point? at = null;
            for (int y = 0; y < 160 && at is null; y++)
                for (int x = 0; x < 160 && at is null; x++)
                {
                    cube.MovedTo(new Point(x, y)); // the mouse over it (v0.1.8 failed here)
                    if (cube.RegionAt(new Point(x, y)) == wanted) at = new Point(x, y);
                }
            Assert.True(at is not null, $"{wanted} is not on the cube");
            cube.PressedAt(at!.Value);
            cube.ReleasedAt(at.Value);
            PumpUntil(() => !mv.IsCubeTurning, TimeSpan.FromSeconds(20));
            Pump(300);
            var look = ((System.Windows.Media.Media3D.ProjectionCamera)mv.Viewport.Camera).LookDirection;
            look.Normalize();
            if (dir.Length > 0)
            {
                dir.Normalize();
                Assert.True((look + dir).Length < 0.01, $"{wanted}: looks to {look}");
            }
            if (shot is not null) Screenshot((FrameworkElement)w.Content, shot);
        }
        // Start from the south-east, above
        var (l, u) = Fm.App.Views.ViewCube.Directions(125, -30);
        var cam = (System.Windows.Media.Media3D.ProjectionCamera)mv.Viewport.Camera;
        cam.LookDirection = l * 30;
        cam.UpDirection = u;
        mv.FitSmart();
        Pump(500);
        Click(Fm.App.Views.ViewCube.Part.Cube, new(1, -1, 1), "31-cube-corner");
        Click(Fm.App.Views.ViewCube.Part.Cube, new(0, -1, 0), "32-cube-front");
        Click(Fm.App.Views.ViewCube.Part.Neighbour, new(1, 0, 0));
        Click(Fm.App.Views.ViewCube.Part.Neighbour, new(0, 0, 1));
        Click(Fm.App.Views.ViewCube.Part.Turn, default);
        Click(Fm.App.Views.ViewCube.Part.Cube, new(0, 0, 1), "33-cube-top");
        Assert.Equal(90, cube.Yaw, 1); // north up
        // After all these clicks the whole model is still in sight, in the middle
        var all = mv.LoadedModel!.Elements.Keys.Where(k => mv.PartCountOf(k) > 0 && mv.LoadedModel.Elements[k].IfcType is not ("IFCSPACE" or "IFCGRID")).ToHashSet();
        var seen = mv.ElementsInBox(new Rect(0, 0, mv.Viewport.ActualWidth, mv.Viewport.ActualHeight), crossing: false).ToHashSet();
        Assert.True(all.IsSubsetOf(seen), $"{all.Count(k => !seen.Contains(k))} of {all.Count} elements are out of sight");
        // In a plan view the cube shows the top; another side goes back to 3D
        mv.PlanViewButton.IsChecked = true;
        Pump(500);
        Assert.Equal(-90, cube.Pitch, 1);
        Click(Fm.App.Views.ViewCube.Part.Cube, new(1, -1, 1));
        Assert.False(mv.PlanViewButton.IsChecked);
        mv.FitSmart();
        Pump(500);
    }

    private static string ScreenshotDir()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "FmMaintenance.sln"))) dir = Path.GetDirectoryName(dir);
        var target = Path.Combine(dir ?? Path.GetTempPath(), "TestResults", "screenshots");
        Directory.CreateDirectory(target);
        return target;
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            // As in the real program: async continuations return to the UI thread
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try { action(); }
            catch (Exception ex) { error = ex; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        if (!t.Join(TimeSpan.FromMinutes(25))) throw new TimeoutException("The UI test took too long.");
        if (error is not null) throw new Exception("The UI test failed", error);
    }

    /// <summary>Processes UI events until the condition is true.</summary>
    private static void PumpUntil(Func<bool> condition, TimeSpan timeout)
    {
        var end = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("The condition was not met in time.");
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }
    }

    private static void Pump(int ms = 300)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        PumpUntil(() => DateTime.UtcNow >= until, TimeSpan.FromSeconds(30));
    }

    private static void Screenshot(FrameworkElement element, string name)
    {
        // What the graphics card draws is put into the picture as an image (see ModelView.ShowDirectXSnapshot)
        var views = FindAll<ModelView>(element).Where(v => v.IsVisible).ToList();
        foreach (var v in views) v.ShowDirectXSnapshot(true);
        try { ScreenshotCore(element, name); }
        finally { foreach (var v in views) v.ShowDirectXSnapshot(false); }
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) yield return t;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
            foreach (var c in FindAll<T>(VisualTreeHelper.GetChild(root, i))) yield return c;
    }

    private static void ScreenshotCore(FrameworkElement element, string name)
    {
        // A dialog with its background and margins
        if (Window.GetWindow(element) is { } win and not MainWindow && ReferenceEquals(win.Content, element)) element = win;
        element.UpdateLayout();
        var w = (int)Math.Max(1, element.ActualWidth);
        var h = (int)Math.Max(1, element.ActualHeight);
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(element);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(Path.Combine(ScreenshotDir(), name + ".png"));
        enc.Save(fs);
    }

    /// <summary>The wheel zooms to what is under the mouse, without a limit.</summary>
    private static void TestZoom(MainWindow w)
    {
        var mv = w.ModelView;
        mv.ClearSelection_ForTests();
        mv.FitSmart();
        Pump(500);
        var vp = mv.Viewport;
        var at = new Point(vp.ActualWidth * 0.42, vp.ActualHeight * 0.5);
        var hit = mv.PickForTests(at);
        Assert.NotNull(hit);
        var cam = (System.Windows.Media.Media3D.ProjectionCamera)vp.Camera;
        double Away() => (hit!.Point - cam.Position).Length;
        Point OnScreen() => HelixToolkit.Wpf.Viewport3DHelper.Point3DtoPoint2D(vp.Viewport, hit!.Point);
        var before = Away();
        mv.ZoomAt(at, 1);
        Assert.InRange(Away(), before * 0.75, before * 0.85);
        mv.ZoomAt(at, 5);
        Pump(50);
        Assert.True((OnScreen() - at).Length < 1.5, $"The point under the mouse moved to {OnScreen()} from {at}");
        mv.ZoomAt(at, -6);
        Pump(50);
        Assert.True((OnScreen() - at).Length < 1.5);
        // On and on: through the surface instead of stopping in front of it
        var dir = hit!.Point - cam.Position;
        dir.Normalize();
        for (int i = 0; i < 60 && System.Windows.Media.Media3D.Vector3D.DotProduct(hit.Point - cam.Position, dir) > 0; i++) mv.ZoomAt(at, 1);
        Assert.True(System.Windows.Media.Media3D.Vector3D.DotProduct(hit.Point - cam.Position, dir) <= 0, "The zoom stopped in front of the surface");
        mv.FitSmart();
        Pump(500);
        // From above: the point under the mouse stays too
        mv.PlanViewButton.IsChecked = true;
        Pump(400);
        var ortho = (System.Windows.Media.Media3D.OrthographicCamera)vp.Camera;
        var width = ortho.Width;
        var ray = HelixToolkit.Wpf.Viewport3DHelper.GetRay(vp.Viewport, at)!.Origin;
        mv.ZoomAt(at, 3);
        Pump(50);
        Assert.True(ortho.Width < width * 0.6);
        var ray2 = HelixToolkit.Wpf.Viewport3DHelper.GetRay(vp.Viewport, at)!.Origin;
        Assert.True(Math.Abs(ray.X - ray2.X) + Math.Abs(ray.Y - ray2.Y) < 0.02, $"{ray} -> {ray2}");
        mv.PlanViewButton.IsChecked = false;
        Pump(300);
    }

    /// <summary>Levels and rooms of the list are folded and opened; the columns are parameters of the model.</summary>
    private static void TestFoldingAndColumns(MainWindow w, WorkOrder order)
    {
        var mv = w.ModelView;
        var vm = w.ViewModel;
        var list = mv.StepsList;
        int Shown() => list.Rows.OfType<ElementItem>().Count();
        Assert.Equal(5, Shown()); // few elements: everything is open
        Assert.Equal("Collapse all", list.FoldText);
        var room = list.Groups.First();
        list.SetGroupOpen(room, false);
        Assert.Equal(5 - room.Items.Count, Shown());
        list.Show(list.Items, $"order {order.Id}"); // shown again (e.g. after a tick): still folded
        Assert.Equal(5 - room.Items.Count, Shown());
        list.Reveal(room.Items[0].Index); // going to an element opens its room
        Assert.Equal(5, Shown());
        list.SetAllOpen(false);
        Assert.Single(list.Rows);
        Assert.Equal("Expand all", list.FoldText);
        list.SetAllOpen(true);
        Assert.Equal(5, Shown());

        // Only the name at first; then a parameter of the model too
        Assert.Equal(new[] { "Name" }, vm.ElementColumns);
        Assert.Equal(Visibility.Collapsed, list.HeaderRow.Visibility);
        var ask = vm.ParametersOf!(order.Elements.Select(e => e.Guid).ToList());
        PumpUntil(() => ask.IsCompleted, TimeSpan.FromSeconds(30));
        Assert.Contains("Category", ask.Result);
        var dialog = new ColumnsDialog(vm.ElementColumns, ask.Result) { ShowActivated = false };
        dialog.Toggle("Category");
        dialog.Toggle("Room");
        dialog.Move(2, 0);
        dialog.Show();
        Pump(300);
        Screenshot((FrameworkElement)dialog.Content, "57-columns");
        Assert.Equal(new[] { "Room", "Name", "Category" }, dialog.Result);
        dialog.Move(0, 2);
        vm.ElementColumns = dialog.Result;
        dialog.Close();
        PumpUntil(() => vm.ColumnText(order.Elements[0], "Category").Length > 0, TimeSpan.FromSeconds(10));
        Assert.Equal("Windows", vm.ColumnText(order.Elements[0], "Category"));
        Assert.Equal(Visibility.Visible, list.HeaderRow.Visibility);
        Assert.Equal(2, list.Items[0].Cells.Count); // a narrow list shows two
        Assert.Contains("Room: ", list.Items[0].ToolTip);
        var form = new WorkOrderDialog(vm.AllOrders.Single(o => o.Id == order.Id), null, vm) { ShowActivated = false };
        form.Show();
        Pump(300);
        Assert.Equal(3, form.ElementRows.Items[0].Cells.Count);
        Screenshot((FrameworkElement)form.Content, "58-order-dialog-columns");
        form.Close();
        var csv = Path.Combine(Path.GetTempPath(), $"elements-{Guid.NewGuid():N}.csv");
        vm.ExportElementsCsv(csv);
        var lines = File.ReadAllLines(csv);
        File.Delete(csv);
        Assert.Equal("Number;Title;Status;Level;Room;Name;Category;Done;GlobalId", lines[0].TrimStart('\uFEFF'));
        Assert.Equal(5, lines.Count(l => l.StartsWith($"{order.Number};") && l.Contains(";Windows;")));
        w.UndoOrRedo(redo: false);
        Assert.Equal(new[] { "Name" }, vm.ElementColumns);
        Assert.Equal(Visibility.Collapsed, list.HeaderRow.Visibility);

        // The element tree: right click folds
        var tree = ((System.Collections.IEnumerable)mv.Tree.ItemsSource).Cast<TreeNodeVm>().ToList();
        void Menu(TreeNodeVm node, string text) => mv.TreeMenu(node, mv.Tree).Items.OfType<System.Windows.Controls.MenuItem>().Single(i => (string)i.Header == text)
            .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
        Menu(tree[0], "Expand");
        Assert.True(tree[0].IsExpanded && tree[0].Children.All(c => c.IsExpanded));
        Menu(tree[0].Children[0].Children[0], "Collapse"); // on an element: its category
        Assert.False(tree[0].Children[0].IsExpanded);
        Assert.True(tree[0].IsExpanded);
        Menu(tree[0], "Collapse all");
        Assert.All(tree, t => Assert.False(t.IsExpanded));
    }

    /// <summary>In the smallest window the last of many elements can be reached, and the buttons below stay in sight.</summary>
    private static void TestLongListInSmallWindow(MainWindow w)
    {
        var vm = w.ViewModel;
        var (width, height) = (w.Width, w.Height);
        var order = new WorkOrder { Title = "Many lamps", Description = "Replace all of them.",
            Elements = Enumerable.Range(0, 169).Select(i => new OrderElement { Guid = $"lamp-{i:000}", Name = "EG_LightingFixtures_Downlight_IntraLighting - Flead D 210lm 2W", FmCode = $"{300 + i}", Level = i < 90 ? "Prizemlje" : "1.sprat", Room = $"K.{i / 15:00}" }).ToList() };
        vm.SaveOrder(order);
        w.Tabs.SelectedItem = w.OrdersTab;
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        vm.PanelOrder = vm.Row(vm.AllOrders.Single(o => o.Id == order.Id));
        Pump(400);
        var list = w.PanelElements;
        Assert.Empty(list.Rows.OfType<ElementItem>()); // many: only levels and rooms at first
        Assert.Equal(2, list.Levels.Count());
        Screenshot((FrameworkElement)w.Content, "59-small-window-folded");
        list.SetAllOpen(true);
        Pump(300);
        var inner = list.Scroll!;
        System.Windows.Controls.ScrollViewer? outer = null;
        for (DependencyObject? d = list; d is not null && outer is null; d = System.Windows.Media.VisualTreeHelper.GetParent(d)) outer = d as System.Windows.Controls.ScrollViewer;
        Assert.True(inner.ActualHeight < outer!.ActualHeight, $"The list ({inner.ActualHeight:0}) is higher than what is around it ({outer.ActualHeight:0})");
        // Only with the wheel over the list: first the list to its end, then what is around it
        for (int i = 0; i < 400; i++)
        {
            var wheel = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            list.List.RaiseEvent(wheel);
            if (!wheel.Handled) inner.ScrollToVerticalOffset(inner.VerticalOffset + 48); // what WPF does then
            inner.UpdateLayout();
            if (i % 40 == 0) Pump(1);
        }
        Pump(200);
        Assert.True(inner.VerticalOffset >= inner.ScrollableHeight - 1, "The list did not go to its end");
        var bottom = inner.TransformToAncestor(outer).Transform(new Point(0, inner.ActualHeight)).Y;
        Assert.True(bottom <= outer.ViewportHeight + 1, $"The end of the list is at {bottom:0}, below the visible {outer.ViewportHeight:0}");
        Screenshot((FrameworkElement)w.Content, "60-small-window-end");
        w.Width = width;
        w.Height = height;
        vm.DeleteOrder(vm.AllOrders.Single(o => o.Id == order.Id));
        Pump(300);
    }

    /// <summary>
    /// Lamps on the ceilings, from a model of their own with another name for the level (as electrical models have it):
    /// each is seen from inside its room, looking up, and the plan stays on the level of the architecture.
    /// </summary>
    private static void TestCeilingLamps(MainWindow w)
    {
        var mv = w.ModelView;
        var vm = w.ViewModel;
        mv.ClearSelection_ForTests();
        mv.SplitButton.IsChecked = true;
        PumpUntil(() => mv.IsPlanShown, TimeSpan.FromSeconds(30));
        var data = mv.Plan.Data!;
        Assert.Equal("Erdgeschoss", data.Level);
        var levels = mv.PlanLevels();
        var up = new System.Windows.Media.Media3D.Vector3D(0, 0, 1);
        var lamps = data.Rooms.Select(r =>
        {
            var from = new System.Windows.Media.Media3D.Point3D(r.LabelAt.X, r.LabelAt.Y, data.Floor + 1);
            var ceiling = mv.Pick(from, up)?.Point.Z ?? data.Floor + 2.5;
            return (Room: r.Label, At: new System.Windows.Media.Media3D.Point3D(from.X, from.Y, ceiling - 0.12) + mv.ViewOffset);
        }).ToList();

        static string G(int n) => n.ToString().PadLeft(22, '0');
        static string N(double v) => v.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture);
        var sb = new System.Text.StringBuilder($"""
            #1=IFCCARTESIANPOINT((0.,0.,0.));
            #2=IFCAXIS2PLACEMENT3D(#1,$,$);
            #3=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-5,#2,$);
            #4=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #5=IFCUNITASSIGNMENT((#4));
            #6=IFCPROJECT('{G(6)}',$,'Lamps',$,$,$,$,(#3),#5);
            #7=IFCLOCALPLACEMENT($,#2);
            #8=IFCBUILDING('{G(8)}',$,'Building',$,$,#7,$,$,.ELEMENT.,$,$,$);
            #9=IFCBUILDINGSTOREY('{G(9)}',$,'Prizemlje- DP',$,$,#7,$,$,.ELEMENT.,0.);
            #10=IFCRELAGGREGATES('{G(10)}',$,$,$,#6,(#8));
            #11=IFCRELAGGREGATES('{G(11)}',$,$,$,#8,(#9));
            #12=IFCCARTESIANPOINT((0.,0.));
            #13=IFCAXIS2PLACEMENT2D(#12,$);
            #14=IFCRECTANGLEPROFILEDEF(.AREA.,$,#13,0.3,0.3);
            #15=IFCDIRECTION((0.,0.,1.));

            """);
        for (int i = 0; i < lamps.Count; i++)
        {
            int k = 100 + i * 10;
            var p = lamps[i].At;
            sb.Append($"""
                #{k}=IFCCARTESIANPOINT(({N(p.X)},{N(p.Y)},{N(p.Z)}));
                #{k + 1}=IFCAXIS2PLACEMENT3D(#{k},$,$);
                #{k + 2}=IFCLOCALPLACEMENT($,#{k + 1});
                #{k + 3}=IFCEXTRUDEDAREASOLID(#14,#2,#15,0.1);
                #{k + 4}=IFCSHAPEREPRESENTATION(#3,'Body','SweptSolid',(#{k + 3}));
                #{k + 5}=IFCPRODUCTDEFINITIONSHAPE($,$,(#{k + 4}));
                #{k + 6}=IFCFLOWTERMINAL('{G(k + 6)}',$,'Lamp {i}',$,$,#{k + 2},#{k + 5},'{i}');

                """);
        }
        sb.Append($"#90=IFCRELCONTAINEDINSPATIALSTRUCTURE('{G(90)}',$,$,$,({string.Join(",", lamps.Select((_, i) => $"#{106 + i * 10}"))}),#9);\n");
        var file = Path.Combine(Path.GetTempPath(), "Lamps-ELE.ifc");
        File.WriteAllText(file, "ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION((''),'2;1');\nFILE_NAME('t','2026-01-01T00:00:00',(''),(''),'','','');\n"
            + "FILE_SCHEMA(('IFC2X3'));\nENDSEC;\nDATA;\n" + sb + "ENDSEC;\nEND-ISO-10303-21;\n");
        var add = mv.AddModelsAsync(new[] { file }, ask: false);
        PumpUntil(() => add.IsCompleted, TimeSpan.FromMinutes(2));
        Assert.True(add.Result, mv.LastAddReport);
        File.Delete(file);
        Assert.Equal(levels, mv.PlanLevels()); // "Prizemlje- DP" is the ground floor
        PumpUntil(() => mv.IsPlanShown, TimeSpan.FromSeconds(30));
        Assert.Equal("Erdgeschoss", mv.SplitLevelBox.SelectedItem);

        var model = mv.LoadedModel!;
        var guids = lamps.Select((_, i) => G(106 + i * 10)).ToList();
        var order = new WorkOrder { Title = "LED lamps", Elements = guids.Select(g => new OrderElement { Guid = g, Name = "LED lamp" }).ToList() };
        vm.SaveOrder(order);
        mv.ShowOrder(order);
        PumpUntil(() => mv.StepsLocated.IsCompleted, TimeSpan.FromSeconds(30));
        Console.WriteLine("Lamps: " + string.Join("; ", lamps.Select(l => $"{l.Room} at {l.At.Z - mv.ViewOffset.Z - data.Floor:0.00} m")));
        Assert.Equal(lamps.Count, mv.ShownDots.Count);
        Assert.Equal(lamps.Count, mv.StepsList.Groups.Count());
        for (int i = 0; i < lamps.Count; i++)
        {
            var label = model.ByGlobalId[guids[i]].Label;
            var look = mv.LookAtElementAsync(label);
            PumpUntil(() => look.IsCompleted, TimeSpan.FromSeconds(10));
            var (eye, seen, room) = mv.LastLook!.Value;
            Console.WriteLine($"Lamp in {lamps[i].Room}: from {eye.X:0.0},{eye.Y:0.0},{eye.Z:0.0} in {room}, seen {seen}, lamp at {mv.BoundsOfElement(label).Z:0.00}");
            Assert.True(seen, $"The lamp in {lamps[i].Room} is not seen from {eye}");
            Assert.Equal(lamps[i].Room, room);
            Assert.True(eye.Z < mv.BoundsOfElement(label).Z, "You are not below the lamp");
            Assert.Equal("Erdgeschoss", mv.SplitLevelBox.SelectedItem);
        }
        mv.GoToStep(1);
        Pump(900);
        Screenshot((FrameworkElement)w.Content, "55-lamps");
        vm.DeleteOrder(vm.AllOrders.Single(o => o.Id == order.Id));
        mv.ClearSelection_ForTests();
        mv.SplitButton.IsChecked = false;
        var remove = mv.RemoveModelAsync(vm.Models[1]);
        PumpUntil(() => remove.IsCompleted, TimeSpan.FromMinutes(2));
        Assert.Single(vm.Models);
    }

    /// <summary>A PDF with two A4 pages; the second one has the outline of a building of 200 × 160 mm.</summary>
    private static void WritePdf(string path)
    {
        var pages = new[] { "0 0 0 rg 100 100 50 50 re f",
            "1 1 1 rg 0 0 842 595 re f 0.1 0.25 0.75 RG 5 w 100 70 566.93 453.54 re S 2 w 100 300 m 666.93 300 l S 380 70 m 380 523.5 l S 0.8 0.1 0.1 RG 100 70 m 666.93 523.54 l S" };
        var sb = new System.Text.StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        void Obj(string body) { offsets.Add(sb.Length); sb.Append($"{offsets.Count} 0 obj\n{body}\nendobj\n"); }
        Obj("<</Type/Catalog/Pages 2 0 R>>");
        Obj("<</Type/Pages/Count 2/Kids[3 0 R 5 0 R]>>");
        for (int i = 0; i < 2; i++)
        {
            Obj($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 842 595]/Contents {4 + 2 * i} 0 R>>");
            Obj($"<</Length {pages[i].Length}>>stream\n{pages[i]}\nendstream");
        }
        int xref = sb.Length;
        sb.Append($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append($"{o:0000000000} 00000 n \n");
        sb.Append($"trailer<</Size {offsets.Count + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF");
        File.WriteAllText(path, sb.ToString(), System.Text.Encoding.ASCII);
    }

    /// <summary>The floor plan next to 3D, a work order made on it, and a PDF over it.</summary>
    private static void TestPlanAndOrderForm(MainWindow w, string folder)
    {
        var mv = w.ModelView;
        var vm = w.ViewModel;
        var model = mv.LoadedModel!;
        foreach (var d in vm.Db!.GetDrawings()) mv.SetDrawingVisible(d.Id, false);
        mv.ClearSelection_ForTests();
        mv.SplitButton.IsChecked = true;
        PumpUntil(() => mv.IsPlanShown, TimeSpan.FromSeconds(30));
        Pump(300);
        var plan = mv.Plan;
        var data = plan.Data!;
        Console.WriteLine($"Plan of {data.Level}: {data.Elements.Count} cut, {data.Lower.Count} lower, rooms {string.Join(", ", data.Rooms.Select(r => $"{r.Label} {r.Area:0.0}"))}; bounds {data.Bounds}");
        Assert.Equal("Erdgeschoss", data.Level);
        Assert.Contains(data.Elements, e => e.Kind == PlanKind.Wall);
        Assert.Contains(data.Elements, e => e.Element.IfcType == "IFCDOOR");
        Assert.InRange(data.Rooms.Count, 4, 9);
        Assert.All(data.Rooms, r => Assert.InRange(r.Area, 1, 60));
        Assert.True(plan.ActualWidth > 300);
        Assert.NotEmpty(mv.ShownPins); // the order that is linked to an element of this level
        Screenshot((FrameworkElement)w.Content, "40-plan-3d");

        // A place without an element, in a room; then a door
        int count = vm.AllOrders.Count;
        mv.StartOrderForm(new WorkOrder());
        Assert.True(mv.IsChoosingPlace);
        var room = data.Rooms.OrderByDescending(r => r.Area).First();
        plan.Click(plan.ToScreen(new Point(room.LabelAt.X + 0.4, room.LabelAt.Y + 0.3)));
        PumpUntil(() => !mv.IsChoosingPlace, TimeSpan.FromSeconds(10));
        var form = mv.OrderFormEditor!;
        Assert.Equal(room.Label, form.Order.Place!.Room);
        Assert.Equal("Erdgeschoss", form.Order.Place.Level);
        Assert.Empty(form.Elements);
        Assert.Equal($"Erdgeschoss, {room.Label}", form.Order.Location);
        form.Order.Title = "Stain on the ceiling";
        Assert.True(mv.SaveOrderForm());
        var stain = vm.AllOrders.Single(o => o.Title == "Stain on the ceiling");
        Assert.Equal(room.Label, stain.Place!.Room);
        Assert.Empty(stain.Elements);
        Assert.Contains(mv.ShownPins, p => p.Order.Id == stain.Id);

        var door = data.Elements.Where(e => e.Element.IfcType == "IFCDOOR").OrderByDescending(e => e.Shape.MaxY).First();
        mv.StartOrderForm(new WorkOrder { Priority = Priority.High });
        var box = mv.BoundsOfElement(door.Element.Label);
        plan.Click(plan.ToScreen(new Point(box.X + box.SizeX / 2, box.Y + box.SizeY / 2)));
        PumpUntil(() => !mv.IsChoosingPlace, TimeSpan.FromSeconds(10));
        form = mv.OrderFormEditor!;
        Assert.Equal(door.Element.GlobalId, Assert.Single(form.Elements).Guid);
        Assert.Equal(door.Element.DisplayName, form.Order.Equipment);
        Assert.NotNull(form.Order.Place!.Room);
        mv.FormTitleBox.Text = "Door does not close";
        form.Order.Description = "The lower hinge is loose.";
        Pump(900);
        Screenshot((FrameworkElement)w.Content, "41-order-form");

        // The same with a click in 3D: the pin moves to what is under the mouse
        mv.StartOrderForm(new WorkOrder(), form.Order.Clone(), choosePlace: true);
        var middle = new Point(mv.Viewport.Viewport.ActualWidth / 2, mv.Viewport.Viewport.ActualHeight / 2);
        var under = mv.PickForTests(middle);
        Assert.NotNull(under);
        var click = mv.FormClickedIn3DAsync(middle);
        PumpUntil(() => click.IsCompleted, TimeSpan.FromSeconds(10));
        Assert.False(mv.IsChoosingPlace);
        Assert.True(mv.SaveOrderForm());
        var doorOrder = vm.AllOrders.Single(o => o.Title == "Door does not close");
        Assert.NotNull(doorOrder.Place);
        Assert.False(mv.IsOrderFormOpen);
        Pump(300);

        // Showing an order brings the plan and the 3D view to it
        // From the list on the right: a click shows it there, with "Edit" for the whole form
        mv.ClearSelection_ForTests();
        Pump(100);
        Assert.Equal(vm.AllOrders.Count(o => o.IsOpen), mv.OrderLines.Count);
        mv.SetOrdersOfLevel(true);
        Assert.Contains(mv.OrderLines, l => l.Order.Id == stain.Id);
        Assert.True(mv.OrderLines.Count < vm.AllOrders.Count(o => o.IsOpen));
        Pump(200);
        Screenshot((FrameworkElement)w.Content, "56-order-list");
        mv.SetOrdersOfLevel(false);
        mv.ShowOrder(stain);
        Assert.Equal(Visibility.Visible, mv.StepsPanel.Visibility);
        Assert.Equal(Visibility.Visible, mv.StepsOrder.Visibility);
        Assert.Equal(Visibility.Collapsed, mv.OrdersPanel.Visibility);
        Assert.True(mv.HandleEscape()); // Esc: all orders again
        Assert.Equal(Visibility.Visible, mv.OrdersPanel.Visibility);
        plan.Click(plan.ToScreen(new Point(room.LabelAt.X + 0.4, room.LabelAt.Y + 0.3)) - new Vector(0, 20)); // its pin
        Assert.StartsWith(stain.Number.ToString(), mv.StepsTitle.Text);
        Pump(900);
        mv.PlacePinsNow();
        Assert.Contains(mv.Pins3D.Pins, p => p.Pin.Order.Id == stain.Id);
        Screenshot((FrameworkElement)w.Content, "42-show-order");

        // The room gets a name; the order in it too
        mv.RenameRoomsButton.IsChecked = true;
        Assert.True(mv.IsRenamingRooms);
        plan.Click(plan.ToScreen(room.LabelAt));
        Assert.True(mv.IsRoomEditorOpen);
        mv.RoomNameBox.Text = "Conference room";
        Pump(200);
        Screenshot((FrameworkElement)w.Content, "47-rename-room");
        mv.EndRoomEditor(save: true);
        Assert.Equal("Conference room", room.Title);
        stain = vm.AllOrders.Single(o => o.Id == stain.Id);
        Assert.Equal(room.Label, stain.Place!.Room);
        Assert.Equal($"Erdgeschoss, {room.Label}", stain.Location);
        Assert.Equal("Conference room", Assert.Single(vm.Db!.GetRoomNames()).Name);
        mv.RenameRoom(room, "");
        Assert.Empty(vm.Db.GetRoomNames());
        stain = vm.AllOrders.Single(o => o.Id == stain.Id);
        Assert.Equal(room.Label, stain.Place!.Room);
        mv.RenameRoomsButton.IsChecked = false;
        Assert.Equal(2, mv.PlanMenu(data, room.LabelAt).Items.OfType<System.Windows.Controls.MenuItem>().Count());

        // A click on the plan: you stand there and walk; in front of a door you look at it
        mv.PlanClicked(new Point(room.LabelAt.X + 0.4, room.LabelAt.Y + 0.3));
        Assert.True(mv.IsWalking);
        Assert.True(Math.Abs(mv.WalkEye.X - room.LabelAt.X - 0.4) + Math.Abs(mv.WalkEye.Y - room.LabelAt.Y - 0.3) < 0.05, $"Walking at {mv.WalkEye}");
        Pump(300);
        mv.PlanClicked(new Point(box.X + box.SizeX / 2 + 0.3, box.Y + box.SizeY / 2));
        Assert.True(mv.IsWalking);
        Assert.Contains(door.Element.Label, mv.Selection);
        Pump(400);
        Screenshot((FrameworkElement)w.Content, "48-plan-walk");
        mv.StopWalk();

        // The level of the plan stays, whatever is selected
        var upstairs = model.Elements.Values.First(e => e.Storey == "Dachgeschoss" && mv.PartCountOf(e.Label) > 0);
        mv.SetSelection(new[] { upstairs.Label });
        Pump(100);
        Assert.Equal("Erdgeschoss", mv.SplitLevelBox.SelectedItem);
        mv.FollowBox.IsChecked = false;
        mv.PlanClicked(new Point(room.LabelAt.X + 0.4, room.LabelAt.Y + 0.3));
        Assert.False(mv.IsWalking);
        mv.FollowBox.IsChecked = true;

        // A selection set, and its elements one by one
        var windows = model.Elements.Values.Where(e => e.Category == "Windows").ToList();
        mv.SetSelection(windows.Take(4).Select(e => e.Label));
        mv.AddToSet(new SelectionSet { Name = "Windows to clean" }, mv.SelectedOrderElements());
        var set = Assert.Single(vm.SelectionSets);
        Assert.Equal(4, set.Elements.Count);
        mv.SetSelection(windows.Skip(3).Take(2).Select(e => e.Label));
        mv.AddToSet(set, mv.SelectedOrderElements());
        set = Assert.Single(vm.SelectionSets);
        Assert.Equal(5, set.Elements.Count);
        mv.ShowSet(set);
        Assert.Equal(5, mv.StepCount);
        Assert.Equal(-1, mv.CurrentStep);
        Assert.Equal(5, mv.Selection.Count);
        Pump(500);
        Screenshot((FrameworkElement)w.Content, "49-selection-set");
        mv.GoToStep(0);
        mv.GoToStep(mv.CurrentStep + 1);
        Assert.Equal(1, mv.CurrentStep);
        Assert.Contains(windows.Take(5), x => x.Label == Assert.Single(mv.Selection));
        mv.SetSelection(new[] { upstairs.Label }); // something else: the list goes
        Assert.Equal(0, mv.StepCount);

        // A work order with several elements: all of them, then each
        var several = new WorkOrder { Title = "Clean the windows", Elements = set.Elements.ToList() };
        vm.SaveOrder(several);
        mv.ShowOrder(several);
        Assert.Equal(5, mv.Selection.Count);
        PumpUntil(() => mv.StepsLocated.IsCompleted, TimeSpan.FromSeconds(30));
        Assert.Equal(5, mv.ShownDots.Count); // each window has its dot
        Assert.True(mv.StepsList.Groups.Count() > 1, "The list is not by rooms");
        Assert.Equal("Erdgeschoss", Assert.Single(mv.StepsList.Levels).Title);
        Assert.Equal(5, mv.StepsList.Levels.Single().Items.Count);
        TestFoldingAndColumns(w, several);
        mv.GoToStep(2);
        Pump(900);
        Assert.Equal(Visibility.Visible, mv.StepsPanel.Visibility);
        Assert.Equal(4, mv.ShownDots.Count);
        Assert.Contains(mv.ShownPins, x => x.IsDraft && x.Text == "3");
        mv.PlacePinsNow();
        Screenshot((FrameworkElement)w.Content, "50-order-elements");

        // Every window and door of the floor is really seen, from inside a room it belongs to
        int framed = 0;
        foreach (var e in data.Elements.Where(e => e.Element.IfcType is "IFCWINDOW" or "IFCDOOR"))
        {
            var look = mv.LookAtElementAsync(e.Element.Label);
            PumpUntil(() => look.IsCompleted, TimeSpan.FromSeconds(10));
            Assert.True(mv.LastLook!.Value.Seen, $"{e.Element.Name} is not seen from {mv.LastLook.Value.Eye}");
            Assert.NotNull(mv.LastLook.Value.Room);
            mv.SetSelection(new[] { e.Element.Label });
            var again = mv.LookAtElementAsync(e.Element.Label);
            PumpUntil(() => again.IsCompleted, TimeSpan.FromSeconds(10));
            Pump(600);
            mv.PlacePinsNow();
            if (mv.Pins3D.Frame is not null) framed++;
        }
        Assert.True(framed > 3, $"Only {framed} elements got a frame");
        mv.ShowOrder(several);

        // Done, one by one and by room; green on the plan; the status follows after a question (the test says yes)
        var first = mv.StepsList.Groups.First();
        mv.StepsList.SetDone(first.Items.Take(1).ToList(), true);
        several = vm.AllOrders.Single(o => o.Id == several.Id);
        Assert.Equal(1, several.DoneElements);
        Assert.Equal(WorkOrderStatus.InProgress, several.Status);
        Assert.Equal("Model elements · 1 / 5 done", mv.StepsList.ProgressLine);
        mv.StepsList.SetDone(mv.StepsList.Groups.First().Items, true);
        mv.ShowAllSteps();
        Pump(700);
        Screenshot((FrameworkElement)w.Content, "52-order-done");
        vm.PanelOrder = vm.Row(vm.AllOrders.Single(o => o.Id == several.Id));
        w.Tabs.SelectedItem = w.OrdersTab;
        Pump(400);
        Assert.Equal(5, w.PanelElements.Items.Count);
        Assert.NotNull(w.PanelElements.Items[0].Room);
        Screenshot((FrameworkElement)w.Content, "53-order-panel");
        w.Tabs.SelectedItem = w.ModelTab;
        Pump(300);
        vm.SetElementsDone(vm.AllOrders.Single(o => o.Id == several.Id), several.Elements.Select(e => e.Guid).ToList(), true);
        Assert.Equal(WorkOrderStatus.Done, vm.AllOrders.Single(o => o.Id == several.Id).Status);
        w.UndoOrRedo(redo: false); // the elements and the status together
        Assert.Equal(WorkOrderStatus.InProgress, vm.AllOrders.Single(o => o.Id == several.Id).Status);
        vm.DeleteOrder(vm.AllOrders.Single(o => o.Id == several.Id));

        // Undo: the order is back, and gone again
        Assert.StartsWith("Delete work order", vm.Undo.NextUndo);
        w.UndoOrRedo(redo: false);
        Assert.Equal(5, vm.AllOrders.Single(o => o.Id == several.Id).Elements.Count);
        w.UndoOrRedo(redo: true);
        Assert.DoesNotContain(vm.AllOrders, o => o.Id == several.Id);

        // Undo of what is only in the view
        mv.SetSelection(new[] { windows[0].Label });
        mv.SetSelection(new[] { windows[1].Label, windows[2].Label });
        mv.HideSelected();
        Assert.Equal(2, mv.HiddenElements.Count);
        w.UndoOrRedo(redo: false);
        Assert.Empty(mv.HiddenElements);
        Assert.Equal(2, mv.Selection.Count);
        w.UndoOrRedo(redo: false);
        Assert.Equal(windows[0].Label, Assert.Single(mv.Selection));
        w.UndoOrRedo(redo: true);
        Assert.Equal(2, mv.Selection.Count);
        var cut = mv.SetSection(0, 0.5);
        mv.SetSection(1, 0.5);
        mv.DeleteSectionForTests(cut);
        Assert.Equal("Section 2", Assert.Single(mv.Sections).Name);
        w.UndoOrRedo(redo: false);
        Assert.Equal(new[] { "Section 1", "Section 2" }, mv.Sections.Select(x => x.Name));
        w.UndoOrRedo(redo: false);
        w.UndoOrRedo(redo: false);
        Assert.Empty(mv.Sections);
        PumpUntil(() => !mv.IsClipping, TimeSpan.FromMinutes(1));

        // Esc: first the selection, then walking
        mv.PlanClicked(new Point(box.X + box.SizeX / 2, box.Y + box.SizeY / 2));
        Assert.True(mv.IsWalking && mv.Selection.Count == 1);
        Assert.True(mv.HandleEscape());
        Assert.True(mv.IsWalking && mv.Selection.Count == 0);
        Assert.True(mv.HandleEscape());
        Assert.False(mv.IsWalking);
        Assert.False(mv.HandleEscape());

        // The plan never changes its level by a click or by walking; it says where you are
        foreach (var e in data.Elements.Concat(data.Lower).ToList())
        {
            mv.PlanClicked(new Point((e.Shape.MinX + e.Shape.MaxX) / 2, (e.Shape.MinY + e.Shape.MaxY) / 2));
            Pump(20);
            Assert.Equal("Erdgeschoss", mv.SplitLevelBox.SelectedItem);
        }
        Assert.Equal(Visibility.Collapsed, mv.PlanNote.Visibility);
        Assert.True(mv.WalkToLevel("Dachgeschoss"));
        Pump(200);
        Assert.Equal("Erdgeschoss", mv.SplitLevelBox.SelectedItem);
        Assert.Equal(Visibility.Visible, mv.PlanNote.Visibility);
        Assert.Equal("You are on Dachgeschoss", mv.PlanNoteText.Text);
        Screenshot((FrameworkElement)w.Content, "54-plan-note");
        mv.StopWalk();
        Pump(100);
        Assert.Equal(Visibility.Collapsed, mv.PlanNote.Visibility);
        mv.ClearSelection_ForTests();

        // The sets in the element tree
        mv.SplitButton.IsChecked = false;
        mv.SetTreeMode(ModelView.TreeMode.Sets);
        Assert.Equal("Windows to clean", ((System.Collections.IEnumerable)mv.Tree.ItemsSource).Cast<TreeNodeVm>().Single().Name);
        ((System.Collections.IEnumerable)mv.Tree.ItemsSource).Cast<TreeNodeVm>().Single().IsExpanded = true;
        mv.ClearSelection_ForTests();
        Pump(300);
        Screenshot((FrameworkElement)w.Content, "51-sets-tree");
        vm.DeleteSet(vm.SelectionSets[0]);
        Assert.Empty(((System.Collections.IEnumerable)mv.Tree.ItemsSource).Cast<TreeNodeVm>());
        Assert.Equal(Visibility.Visible, mv.SetsHint.Visibility);
        mv.SetTreeMode(byCategory: false);
        mv.SplitButton.IsChecked = true;
        PumpUntil(() => mv.IsPlanShown, TimeSpan.FromSeconds(30));
        Pump(300);

        // A page of a PDF over the plan, aligned with two points
        var pdf = Path.Combine(folder, "Ground floor.pdf");
        WritePdf(pdf);
        var add = mv.AddDrawingAsync(pdf, "Erdgeschoss", page: 1);
        PumpUntil(() => add.IsCompleted, TimeSpan.FromMinutes(1));
        var info = add.Result!;
        Assert.Equal(1, info.Page);
        Assert.False(info.Aligned);
        Console.WriteLine($"PDF: scale 1:{info.Scale * 1000:0}, {mv.LastDrawingTimings}");
        var b = data.Bounds;
        const double mm = 25.4 / 72;
        mv.ApplyAlignment(info.Id, Similarity2D.FromTwoPoints((100 * mm, 70 * mm), (666.93 * mm, 70 * mm), (b.Left, b.Top), (b.Right, b.Top)));
        Pump(300);
        Assert.Single(plan.Overlays);
        Assert.True(mv.IsDrawingShown(info.Id));
        mv.FitSmart();
        Pump(600);
        Screenshot((FrameworkElement)w.Content, "43-plan-pdf");
        var pages = new PdfPageDialog(pdf) { ShowActivated = false };
        pages.Show();
        PumpUntil(() => pages.PageList.Items.Count == 2, TimeSpan.FromSeconds(20));
        Pump(200);
        Screenshot((FrameworkElement)pages.Content, "44-pdf-pages");
        pages.Close();

        mv.PlanLevelBox.SelectedItem = "Erdgeschoss";
        mv.PlanViewButton.IsChecked = true;
        Pump(800);
        Assert.False(mv.IsSplit); // one plan at a time
        Screenshot((FrameworkElement)w.Content, "45-pdf-plan-view");
        mv.PlanViewButton.IsChecked = false;

        // Everything as it was
        mv.RemoveDrawing(info.Id);
        vm.DeleteOrder(stain);
        vm.DeleteOrder(doorOrder);
        Assert.Equal(count, vm.AllOrders.Count);
        foreach (var d in vm.Db!.GetDrawings()) mv.SetDrawingVisible(d.Id, true);
        mv.SplitButton.IsChecked = false;
        mv.ClearSelection_ForTests();
        Pump(300);
        Assert.Equal(0, mv.PlanColumn.ActualWidth);
        mv.FitSmart();
        Pump(500);
    }

    [Fact]
    public void Main_window_dialogs_and_model_work_end_to_end() => RunSta(() =>
    {
        Ui.TestMode = true;
        var app = new App();
        app.InitializeComponent(); // resources from App.xaml (StartupUri is not used because Run() is not called)

        var folder = Path.Combine(Path.GetTempPath(), "fm-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var project = Path.Combine(folder, "Test project.fmdb");
        AppSettings.FolderOverride = Path.Combine(folder, "settings"); // the start screen list of this test only
        AppSettings.LastProject = null;

        var w = new MainWindow { Width = 1400, Height = 860, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        w.Show();
        Pump();
        Screenshot((FrameworkElement)w.Content, "00-start");

        var vm = (MainViewModel)w.DataContext;
        vm.OpenProject(project);
        var today = DateTime.Today;

        // Companies and people
        var team = new Company { Name = "In-house maintenance", Phone = "011 555 100", Email = "maintenance@example.com" };
        vm.SaveCompany(team);
        var hvac = new Company { Name = "CoolAir Service", Phone = "011 555 200" };
        vm.SaveCompany(hvac);
        var marko = new Person { CompanyId = team.Id, Name = "Marko Petrović", Role = "Electrician", Phone = "064 111 222" };
        vm.SavePerson(marko);
        vm.SavePerson(new Person { CompanyId = team.Id, Name = "Ana Jovanović", Role = "Facility manager" });
        var tech = new Person { CompanyId = hvac.Id, Name = "Ivan Ilić", Role = "HVAC technician" };
        vm.SavePerson(tech);

        // Orders, one of them recurring
        vm.SaveOrder(new WorkOrder { Title = "Water leak in the toilet", Priority = Priority.Urgent, Location = "Ground floor", DueDate = today.AddDays(-2), PersonId = marko.Id });
        vm.SaveOrder(new WorkOrder { Title = "Replace corridor light bulbs", Priority = Priority.Low, Location = "Level 1", DueDate = today.AddDays(5), CompanyId = team.Id });
        vm.SaveOrder(new WorkOrder { Title = "Lift service", Type = WorkOrderType.Preventive, Status = WorkOrderStatus.Done, Cost = 18500m });
        var filter = new WorkOrder
        {
            Title = "Replace AHU filters", Type = WorkOrderType.Preventive, Equipment = "AHU-1", DueDate = today.AddDays(3),
            Recurrence = Recurrence.Quarterly, PersonId = tech.Id,
        };
        vm.SaveOrder(filter);
        vm.SaveOrder(new WorkOrder { Title = "Fire extinguisher inspection", Type = WorkOrderType.Preventive, DueDate = today.AddDays(12), Recurrence = Recurrence.HalfYearly, CompanyId = team.Id });
        Pump();
        Assert.Equal(4, vm.Stats.OpenOrders);
        Assert.Equal(1, vm.Stats.OverdueOrders);
        Assert.Equal(2, vm.UpcomingRecurring.Count);
        Screenshot((FrameworkElement)w.Content, "01-overview");

        // Completing the recurring order creates the next one
        var done = vm.AllOrders.Single(o => o.Title == "Replace AHU filters").Clone();
        done.Status = WorkOrderStatus.Done;
        var next = vm.SaveOrder(done);
        Assert.NotNull(next);
        Assert.Equal(filter.DueDate!.Value.AddMonths(3), next!.DueDate);
        Assert.Equal("Ivan Ilić (CoolAir Service)", next.AssigneeText);

        w.Tabs.SelectedItem = w.OrdersTab; Pump();
        Assert.Equal(4, vm.Orders.Count);
        Screenshot((FrameworkElement)w.Content, "02-orders");

        vm.FilterOrdersBy(team.Id, null); Pump();
        Assert.Equal(3, vm.Orders.Count); // water leak, light bulbs, fire extinguishers
        vm.FilterOrdersBy(null, null);


        // Chips: the numbers and what they show; an order in the side panel; its status
        Assert.Equal(5, vm.AllOrders.Count - 1);
        var overdue = vm.OrderChips.Single(c => c.Filter == OrderFilter.Overdue);
        Assert.Equal(1, overdue.Count);
        vm.ShowOrders(OrderFilter.Overdue);
        Assert.Equal("Water leak in the toilet", Assert.Single(vm.Orders).Title);
        vm.SelectedOrder = vm.Orders[0];
        Pump(300);
        Assert.NotNull(vm.PanelOrder);
        Screenshot((FrameworkElement)w.Content, "02-orders-panel");
        vm.SetStatus(vm.Orders[0].Order, WorkOrderStatus.InProgress);
        Pump();
        Assert.Equal(WorkOrderStatus.InProgress, vm.AllOrders.Single(o => o.Title == "Water leak in the toilet").Status);
        vm.ClosePanel();
        vm.ShowOrders(OrderFilter.Open);

        // Currency: one by default; with a second one both sums are on the Overview
        Assert.False(vm.UseSecondCurrency);
        vm.MainCurrency = "RSD";
        vm.UseSecondCurrency = true;
        Assert.Equal("EUR", vm.SecondCurrency);
        Assert.Equal("RSD + EUR", vm.CurrencyButtonText);
        Assert.Contains("18", vm.CostThisMonthText);
        Assert.EndsWith("RSD", vm.CostThisMonthText);
        w.Tabs.SelectedItem = w.OverviewTab; Pump(300);
        Screenshot((FrameworkElement)w.Content, "01-overview-currencies");
        w.CurrencyPopup.IsOpen = true; Pump(300);
        Screenshot((FrameworkElement)w.CurrencyPopup.Child, "01-currency-popup");
        w.CurrencyPopup.IsOpen = false;
        vm.UseSecondCurrency = false;

        w.Tabs.SelectedItem = w.PeopleTab; Pump();
        Assert.Equal(2, vm.People.Companies.Count);
        Screenshot((FrameworkElement)w.Content, "03-people");

        // Dialogs
        var od = new WorkOrderDialog(next, null, vm) { ShowActivated = false };
        od.Show(); Pump();
        Screenshot((FrameworkElement)od.Content, "04-order-dialog");
        od.Close();
        var cd = new CompanyDialog(team) { ShowActivated = false };
        cd.Show(); Pump(); cd.Close();
        var pd = new PersonDialog(marko, vm.Companies) { ShowActivated = false };
        pd.Show(); Pump(); pd.Close();

        // 3D model
        var sample = SamplePath();
        if (sample is not null)
        {
            vm.ImportModel(sample);
            Assert.True(File.Exists(Path.Combine(folder, "Models", "AC20-FZK-Haus.ifc")));
            w.Tabs.SelectedItem = w.ModelTab;
            PumpUntil(() => w.ModelView.IsModelLoaded, TimeSpan.FromMinutes(2));
            Pump(500);
            Assert.True(w.ModelView.MeshCount > 50, $"Too few 3D parts: {w.ModelView.MeshCount}");
            Screenshot((FrameworkElement)w.Content, "05-model");
            TestViewCube(w);

            // An order linked to a wall: the wall is coloured, and selecting shows the properties
            var model = w.ModelView.LoadedModel!;
            var wall = model.Tree[0].Categories.First(c => c.Name == "Walls").Elements[0];
            vm.SaveOrder(new WorkOrder { Title = "Crack in the wall", Priority = Priority.Urgent, Elements = { new() { Guid = wall.GlobalId, Name = wall.LongName } } });
            var roof = model.Elements.Values.First(e => e.IfcType == "IFCSLAB" && e.Storey == "Dachgeschoss");
            w.ModelView.SelectByGuids(new[] { roof.GlobalId });
            Pump(800);
            Assert.Equal(Visibility.Visible, w.ModelView.SelectionPanel.Visibility);
            Assert.NotNull(w.ModelView.PropertyGroups.ItemsSource);

            // The view rotates around the selected roof; Space zooms to it
            var rp = w.ModelView.RotationPoint;
            Assert.NotNull(rp);
            var roofBox = w.ModelView.BoundsOfElement(roof.Label);
            Assert.True(roofBox.Contains(rp!.Value), $"Rotation point {rp} is not inside the roof {roofBox}");
            w.ModelView.Viewport.SetView(new System.Windows.Media.Media3D.Point3D(60, -80, 60), new System.Windows.Media.Media3D.Vector3D(-60, 80, -60),
                new System.Windows.Media.Media3D.Vector3D(0, 0, 1)); // look from far away first
            w.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(w)!, 0, System.Windows.Input.Key.Space)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
            Pump(600);
            var cam = (System.Windows.Media.Media3D.ProjectionCamera)w.ModelView.Viewport.Camera;
            var target = cam.Position + cam.LookDirection;
            Assert.True((target - rp.Value).Length < Math.Max(roofBox.SizeX, roofBox.SizeY), $"Space did not zoom to the roof: looking at {target}");
            w.ModelView.Viewport.ZoomExtents(0);
            Pump(500);
            Screenshot((FrameworkElement)w.Content, "06-model-selection");

            // Select by parameters: all walls
            var walls = model.Elements.Values.Count(e => e.Category == "Walls");
            var task = w.ModelView.SelectByFilterAsync(new ElementFilter
            {
                Conditions = { new() { Parameter = Fm.Ifc.ParameterIndex.CategoryParam, Value = "Walls" } },
            });
            PumpUntil(() => task.IsCompleted, TimeSpan.FromMinutes(1));
            Assert.Equal(walls, task.Result);
            Assert.Equal(walls, w.ModelView.Selection.Count);
            Pump(500);
            Assert.Equal(Visibility.Visible, w.ModelView.MultiPanel.Visibility);
            Screenshot((FrameworkElement)w.Content, "07-model-filter");
            w.ModelView.SetTreeMode(byCategory: true);
            var railings = ((System.Collections.IEnumerable)w.ModelView.Tree.ItemsSource).Cast<TreeNodeVm>().Single(n => n.Name == "Railings");
            w.ModelView.ToggleHidden(railings);
            Pump(400);
            Screenshot((FrameworkElement)w.Content, "07-model-category");
            w.ModelView.ToggleHidden(railings);
            w.ModelView.SetTreeMode(byCategory: false);

            // Pick mode from the order form: the picked elements come back to the order
            var draft = new WorkOrder { Title = "Paint the walls" };
            List<OrderElement>? picked = null;
            w.ModelView.StartPicking(draft, r => picked = r);
            Assert.True(w.ModelView.IsPicking);
            w.ModelView.SetSelection(model.Elements.Values.Where(e => e.Category == "Walls").Take(3).Select(e => e.Label));
            Pump(300);
            Screenshot((FrameworkElement)w.Content, "08-model-pick");
            w.ModelView.FinishPicking(accept: true);
            Assert.NotNull(picked);
            Assert.Equal(3, picked!.Count);

            // A DXF floor plan on the ground floor, aligned with 2 points, seen in plan view
            var level = model.Tree[0].Name;
            var dxf = Path.Combine(Path.GetTempPath(), $"fm-ground-floor-{Guid.NewGuid():N}.dxf");
            WritePlan(dxf);
            var add = w.ModelView.AddDrawingAsync(dxf, level);
            PumpUntil(() => add.IsCompleted, TimeSpan.FromMinutes(1));
            var drawing = add.Result;
            Assert.NotNull(drawing);
            Assert.True(File.Exists(Path.Combine(folder, "Drawings", Path.GetFileName(dxf))));
            Assert.Equal(1, w.ModelView.DrawingCount);
            Assert.Equal(0.001, drawing!.Scale, 6);
            var b = w.ModelView.LevelBounds(level);
            var t = Similarity2D.FromTwoPoints((0, 0), (12000, 0), (b.Left, b.Top), (b.Right, b.Top));
            w.ModelView.ApplyAlignment(drawing.Id, t);
            Assert.True(vm.Db!.GetDrawings().Single().Aligned);
            File.Delete(dxf);

            w.ModelView.PlanLevelBox.SelectedItem = level;
            w.ModelView.PlanViewButton.IsChecked = true;
            Pump(800);
            Assert.True(w.ModelView.IsDrawingShown(drawing.Id));
            Console.WriteLine($"Plan: floor {w.ModelView.LevelFloor(level):0.###} m, shown at {w.ModelView.ShownElevationOf(drawing.Id):0.###} m, level bounds {b}");
            Screenshot((FrameworkElement)w.Content, "09-plan-view");

            // A heavy plan (a floor of 1000 furnished rooms): the window must keep responding while it loads and zooms.
            var heavy = Path.Combine(Path.GetTempPath(), $"fm-heavy-{Guid.NewGuid():N}.dxf");
            WriteHeavyPlan(heavy);
            using (var stalls = new StallMeter())
            {
                var addHeavy = w.ModelView.AddDrawingAsync(heavy, level);
                PumpUntil(() => addHeavy.IsCompleted && !w.ModelView.IsDrawingBusy, TimeSpan.FromMinutes(2));
                Assert.NotNull(addHeavy.Result);
                Console.WriteLine($"Heavy plan: {w.ModelView.LastDrawingTimings}; longest UI stall while loading {stalls.Longest.TotalMilliseconds:0} ms");
                var loadStall = stalls.Longest;
                stalls.Reset();
                for (int i = 0; i < 6; i++)
                {
                    if (w.ModelView.Viewport.Camera is System.Windows.Media.Media3D.OrthographicCamera o) o.Width *= i % 2 == 0 ? 0.3 : 3;
                    Pump(400);
                }
                Pump(600); // the line width is adapted shortly after zooming stops
                PumpUntil(() => !w.ModelView.IsDrawingBusy, TimeSpan.FromMinutes(1));
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Screenshot((FrameworkElement)w.Content, "10-heavy-plan");
                Console.WriteLine($"Heavy plan: longest UI stall while zooming {stalls.Longest.TotalMilliseconds:0} ms; one software frame {sw.ElapsedMilliseconds} ms");
                Assert.True(loadStall < TimeSpan.FromSeconds(1.5), $"The window froze for {loadStall.TotalMilliseconds:0} ms while loading the plan");
                Assert.True(stalls.Longest < TimeSpan.FromSeconds(1.5), $"The window froze for {stalls.Longest.TotalMilliseconds:0} ms while zooming");
            }
            File.Delete(heavy);

            // Plan view is cut like a Revit view range: parts are cut at the cut height
            Assert.True(w.ModelView.CutPartCount > 0, "Nothing was cut in plan view");
            w.ModelView.PlanViewButton.IsChecked = false;
            PumpUntil(() => !w.ModelView.IsClipping, TimeSpan.FromMinutes(1));
            Pump(300);
            var allParts = w.ModelView.VisiblePartCount;
            Assert.Equal(0, w.ModelView.CutPartCount);

            // A section plane across the house (along X, in the middle)
            var clipWatch = System.Diagnostics.Stopwatch.StartNew();
            w.ModelView.SetSection(0, 0.5);
            Pump(100);
            PumpUntil(() => !w.ModelView.IsClipping, TimeSpan.FromMinutes(1));
            Console.WriteLine($"Section: {w.ModelView.CutPartCount} parts cut, {w.ModelView.VisiblePartCount} of {allParts} shown, {clipWatch.ElapsedMilliseconds} ms");
            Assert.True(w.ModelView.CutPartCount > 0);
            Assert.InRange(w.ModelView.VisiblePartCount, 1, allParts - 1);
            w.ModelView.Viewport.SetView(new System.Windows.Media.Media3D.Point3D(25, -20, 15), new System.Windows.Media.Media3D.Vector3D(-25, 20, -15),
                new System.Windows.Media.Media3D.Vector3D(0, 0, 1));
            w.ModelView.FitSmart();
            Pump(800);
            Screenshot((FrameworkElement)w.Content, "11-section");
            w.ModelView.ClearSections();
            PumpUntil(() => !w.ModelView.IsClipping, TimeSpan.FromMinutes(1));
            Pump(300);
            Assert.Equal(allParts, w.ModelView.VisiblePartCount);
            Assert.Equal(0, w.ModelView.CutPartCount);
            w.ModelView.PlanViewButton.IsChecked = false;
            Pump(300);

            // ---- v0.1.3: the model alone (without the test plans) for the 3D checks ----
            var mv = w.ModelView;
            mv.Viewport.Children.Remove(mv.DrawingRoot);
            mv.ClearSelection_ForTests();
            mv.Viewport.SetView(new System.Windows.Media.Media3D.Point3D(25, -20, 15), new System.Windows.Media.Media3D.Vector3D(-25, 20, -15),
                new System.Windows.Media.Media3D.Vector3D(0, 0, 1));
            mv.FitSmart();
            Pump(800);

            // Edges
            PumpUntil(() => !mv.IsBuildingEdges && mv.EdgeSegmentCount > 0, TimeSpan.FromMinutes(1));
            Console.WriteLine($"Edges: {mv.EdgeSegmentCount} segments");
            Assert.True(mv.EdgeSegmentCount > 100);
            mv.ShowEdgesBox.IsChecked = false;
            Pump(100);
            Assert.Equal(0, mv.EdgeSegmentCount);
            mv.ShowEdgesBox.IsChecked = true;
            PumpUntil(() => mv.EdgeSegmentCount > 0, TimeSpan.FromSeconds(30));

            // Box selection: a window around the whole view takes everything shown; a small crossing box in the middle some
            var view = new Rect(0, 0, mv.Viewport.Viewport.ActualWidth, mv.Viewport.Viewport.ActualHeight);
            var all = mv.ElementsInBox(view, crossing: false);
            var middle = new Rect(view.Width / 2 - 20, view.Height / 2 - 20, 40, 40);
            var crossing = mv.ElementsInBox(middle, crossing: true);
            var window = mv.ElementsInBox(middle, crossing: false);
            Console.WriteLine($"Box: {all.Count} in the view, {crossing.Count} crossing the middle, {window.Count} inside the middle");
            Assert.True(all.Count > 30);
            Assert.NotEmpty(crossing);
            Assert.True(window.Count < crossing.Count);

            // Select similar, hide, isolate, show all
            var aWall = model.Elements.Values.First(e => e.IfcType.StartsWith("IFCWALL") && model.RevitType(e.Label) is not null);
            mv.SetSelection(new[] { aWall.Label });
            mv.SelectSimilar();
            Console.WriteLine($"Similar to {aWall.Name}: {mv.Selection.Count}");
            Assert.Contains(aWall.Label, mv.Selection);
            var menu = mv.BuildContextMenu();
            Assert.True(menu.Items.OfType<System.Windows.Controls.MenuItem>().All(i => i.IsEnabled || ((string)i.Header).StartsWith("Show all")));
            var shownBefore = mv.VisiblePartCount;
            mv.HideSelected();
            Assert.True(mv.VisiblePartCount < shownBefore);
            Assert.Empty(mv.Selection);
            Assert.Equal(Visibility.Visible, mv.HiddenStatus.Visibility);
            mv.SetSelection(new[] { roof.Label });
            mv.IsolateSelected();
            Assert.Equal(mv.PartCountOf(roof.Label), mv.VisiblePartCount);
            Pump(300);
            Screenshot((FrameworkElement)w.Content, "15-isolate");
            mv.ShowAllElements();
            Assert.Equal(shownBefore, mv.VisiblePartCount);
            Assert.Equal(Visibility.Collapsed, mv.HiddenStatus.Visibility);
            mv.ClearSelection_ForTests();

            // The tree by category; the eye hides a whole category and shows it again
            mv.SetTreeMode(byCategory: true);
            Pump(300);
            var roots = ((System.Collections.IEnumerable)mv.Tree.ItemsSource).Cast<TreeNodeVm>().ToList();
            var windows = roots.Single(n => n.Name == "Windows");
            Assert.Equal(model.Elements.Values.Count(e => e.Category == "Windows"), windows.Count);
            windows.IsExpanded = true;
            mv.ToggleHidden(windows);
            Assert.True(windows.IsHidden);
            Assert.All(windows.Descendants().Where(n => n.CanHide), n => Assert.True(n.IsHidden));
            Assert.True(mv.VisiblePartCount < shownBefore);
            Assert.Equal("1 category hidden", mv.HiddenRun.Text);
            Pump(400);
            Screenshot((FrameworkElement)w.Content, "15-category-hidden");
            mv.ToggleHidden(windows.Children[0]); // one level of it is shown again
            Assert.False(windows.IsHidden);
            mv.ToggleHidden(windows.Children[0]);
            mv.ToggleHidden(windows);
            Assert.False(windows.IsHidden);
            Assert.Equal(shownBefore, mv.VisiblePartCount);
            Assert.Equal(Visibility.Collapsed, mv.HiddenStatus.Visibility);
            mv.SetTreeMode(byCategory: false);

            // Sections: one placed by a click on the house, one across Y; the selected one is blue, arrows keep their size
            mv.FitSmart();
            Pump(500);
            var placed = mv.PlaceSectionAt(new Point(view.Width / 2, view.Height / 2));
            Assert.NotNull(placed);
            Assert.False(mv.IsPlacingSection);
            // The arrows are where the click was
            Assert.True((mv.ArrowsAt - new Point(view.Width / 2, view.Height / 2)).Length < 2, $"The arrows are at {mv.ArrowsAt}");
            Assert.Equal("Section 1", placed!.Name);
            var second = mv.SetSection(1, 0.6);
            PumpUntil(() => !mv.IsClipping, TimeSpan.FromMinutes(1));
            Assert.Equal(2, mv.Sections.Count);
            Assert.Same(second, mv.ActiveSection);
            Assert.True(mv.CutPartCount > 0);
            Pump(300);
            var arrowNear = mv.ArrowPixelLength();
            var rb = mv.BoundsOfElement(roof.Label);
            var far = new System.Windows.Media.Media3D.Rect3D(rb.X - 2 * rb.SizeX, rb.Y - 2 * rb.SizeY, rb.Z - 2 * rb.SizeZ, 5 * rb.SizeX, 5 * rb.SizeY, 5 * rb.SizeZ);
            mv.Viewport.ZoomExtents(far, 0); // zoom out
            Pump(300);
            var arrowFar = mv.ArrowPixelLength();
            Console.WriteLine($"Arrow on screen: {arrowNear:0.0} px, after zooming out {arrowFar:0.0} px; placed normal {placed!.Normal}");
            Assert.InRange(arrowNear, 25, 45);
            Assert.InRange(arrowFar, 25, 45);
            Assert.True(mv.ArrowsVisible, "The selected section has no arrows");
            mv.FitSmart();
            Pump(500);
            mv.RightTabs.SelectedItem = mv.SectionsTab;
            mv.SetHover(aWall.Label);
            Pump(300);
            Screenshot((FrameworkElement)w.Content, "16-sections");
            mv.SetHover(null);
            second.IsOn = false;
            PumpUntil(() => !mv.IsClipping, TimeSpan.FromMinutes(1));
            Assert.Null(mv.ActiveSection);
            // The number of a deleted section is free again
            Assert.Equal("Section 2", second.Name);
            mv.DeleteSectionForTests(placed);
            Assert.Equal("Section 1", mv.SetSection(0, 0.5).Name);
            Assert.Equal("Section 3", mv.SetSection(0, 0.6).Name);
            mv.ClearSections();
            PumpUntil(() => !mv.IsClipping, TimeSpan.FromMinutes(1));
            Assert.Equal(allParts, mv.VisiblePartCount);
            mv.Viewport.Children.Add(mv.DrawingRoot);

            TestZoom(w);
            TestPlanAndOrderForm(w, folder);

            // ---- v0.1.6: walking through the building ----
            Console.WriteLine($"Renderer: {mv.RendererInfo}");
            var slab = model.Elements.Values
                .Where(e => e.IfcType.StartsWith("IFCSLAB") && mv.PartCountOf(e.Label) > 0)
                .Select(e => (El: e, Box: mv.BoundsOfElement(e.Label)))
                .Where(x => !x.Box.IsEmpty && x.Box.SizeX > 3 && x.Box.SizeY > 3)
                .OrderBy(x => x.Box.Z).First();
            var floorTop = slab.Box.Z + slab.Box.SizeZ;
            var mid = new System.Windows.Media.Media3D.Point3D(slab.Box.X + slab.Box.SizeX / 2, slab.Box.Y + slab.Box.SizeY / 2, floorTop + 1.2);
            Assert.True(mv.StartWalkAt(mid, new System.Windows.Media.Media3D.Vector3D(1, 0, 0)));
            Assert.True(mv.IsWalking);
            for (int i = 0; i < 40; i++) mv.WalkStep(0, 0, 0.05);
            Console.WriteLine($"Walk: floor {floorTop:0.00}, eye {mv.WalkEye.Z:0.00}, level {mv.WalkLevel}");
            Assert.InRange(mv.WalkEye.Z - 1.7, floorTop - 0.05, floorTop + 0.05); // standing on the floor
            Assert.False(string.IsNullOrEmpty(mv.WalkLevel));
            // Walls stop you (most of them: a door in the middle of a wall lets you through)
            int walkWalls = 0, walkStopped = 0, ghostThrough = 0;
            foreach (var walkWall in model.Elements.Values.Where(e => e.IfcType.StartsWith("IFCWALL") && mv.PartCountOf(e.Label) > 0))
            {
                var wb = mv.BoundsOfElement(walkWall.Label);
                if (wb.IsEmpty || Math.Max(wb.SizeX, wb.SizeY) < 2 || wb.SizeZ < 2) continue;
                bool alongY = wb.SizeX < wb.SizeY;
                var normal = alongY ? new System.Windows.Media.Media3D.Vector3D(1, 0, 0) : new System.Windows.Media.Media3D.Vector3D(0, 1, 0);
                var c = new System.Windows.Media.Media3D.Point3D(wb.X + wb.SizeX / 2, wb.Y + wb.SizeY / 2, wb.Z + 0.3);
                var start = c - normal * 1.5;
                mv.StartWalkAt(start, normal);
                var from = mv.WalkEye;
                for (int i = 0; i < 50; i++) mv.WalkStep(1, 0, 0.05);
                var went = System.Windows.Media.Media3D.Vector3D.DotProduct(mv.WalkEye - from, normal);
                walkWalls++;
                if (went < 1.5) walkStopped++;
                else continue;
                // v0.1.7: as a ghost the same wall lets you through
                mv.SetGhost(true);
                mv.StartWalkAt(start, normal);
                from = mv.WalkEye;
                for (int i = 0; i < 50; i++) mv.WalkStep(1, 0, 0.05);
                ghostThrough += System.Windows.Media.Media3D.Vector3D.DotProduct(mv.WalkEye - from, normal) >= 1.5 ? 1 : 0;
                mv.SetGhost(false);
            }
            Console.WriteLine($"Ghost: through {ghostThrough} of {walkStopped} walls that stop a person");
            Assert.Equal(walkStopped, ghostThrough);
            Console.WriteLine($"Walk: walkStopped by {walkStopped} of {walkWalls} walkWalls");
            Assert.True(walkWalls > 0 && walkStopped * 2 >= walkWalls, $"Walls did not stop the person ({walkStopped} of {walkWalls})");
            // v0.1.9: every door lets you through, also closed ones
            var doorways = mv.DoorwaysForTests;
            Console.WriteLine($"Doors: {doorways.Count} doorways");
            Assert.NotEmpty(doorways);
            int throughDoors = 0;
            foreach (var d in doorways)
            {
                var into = new System.Windows.Media.Media3D.Vector3D(-d.Along.Y, d.Along.X, 0);
                mv.StartWalkAt(new System.Windows.Media.Media3D.Point3D(d.Center.X, d.Center.Y, d.Bottom + 0.2) - into * 0.9, into);
                var from = mv.WalkEye;
                for (int i = 0; i < 24; i++) mv.WalkStep(1, 0, 0.05);
                var went = System.Windows.Media.Media3D.Vector3D.DotProduct(mv.WalkEye - from, into);
                Console.WriteLine($"  door at {d.Center.X:0.0},{d.Center.Y:0.0}: went {went:0.00} m");
                if (went > 1.3) throughDoors++;
            }
            Assert.Equal(doorways.Count, throughDoors);
            // Look around the ground floor and take a picture with the banner
            mv.StartWalkAt(mid, new System.Windows.Media.Media3D.Vector3D(1, 0.3, 0));
            for (int i = 0; i < 10; i++) mv.WalkStep(-1, 0, 0.05);
            Pump(400);
            Assert.Equal(Visibility.Visible, mv.WalkBanner.Visibility);
            Screenshot((FrameworkElement)w.Content, "24-walk");

            // v0.1.7: choosing the level; Page Up / Page Down
            var walkLevels = model.Tree.Where(t => t.Name != IfcModel.NoLevel).Select(t => t.Name).ToList();
            Assert.True(walkLevels.Count >= 2);
            Assert.True(mv.WalkToLevel(walkLevels[1]));
            Assert.Equal(walkLevels[1], mv.WalkLevel);
            for (int i = 0; i < 40; i++) mv.WalkStep(0, 0, 0.05);
            var upperEye = mv.WalkEye.Z;
            Console.WriteLine($"Walk on {walkLevels[1]}: eye {upperEye:0.00} (ground floor eye {floorTop + 1.7:0.00})");
            Assert.True(upperEye > floorTop + 1.7 + 2, "Not on the upper level");
            Assert.True(mv.HandleWalkKey(System.Windows.Input.Key.PageDown));
            Assert.Equal(walkLevels[0], mv.WalkLevel);
            Assert.True(mv.WalkEye.Z < upperEye - 2);
            // Ghost: Q goes down through the floor; off again, you fall to the floor below
            Assert.True(mv.HandleWalkKey(System.Windows.Input.Key.G));
            Assert.True(mv.IsGhost);
            var ghostFrom = mv.WalkEye.Z;
            for (int i = 0; i < 20; i++) mv.WalkStep(0, 0, 0.1, up: -1);
            Assert.True(mv.WalkEye.Z < ghostFrom - 2.5, "Ghost did not go down");
            for (int i = 0; i < 20; i++) mv.WalkStep(0, 0, 0.1, up: 1);
            mv.SetGhost(false);
            for (int i = 0; i < 60; i++) mv.WalkStep(0, 0, 0.05);
            Console.WriteLine($"Ghost: from {ghostFrom:0.00} down and up, then standing at {mv.WalkEye.Z:0.00}");
            Assert.InRange(mv.WalkEye.Z, ghostFrom - 0.3, ghostFrom + 0.3);
            mv.StopWalk();
            Assert.False(mv.IsWalking);
            Assert.True(mv.Viewport.IsRotationEnabled);
            Assert.Equal(Visibility.Collapsed, mv.WalkBanner.Visibility);
            mv.FitSmart();
            Pump(300);

            // ---- v0.1.4: Documentation ----
            var incoming = Path.Combine(folder, "incoming");
            Directory.CreateDirectory(incoming);
            string NewFile(string name, int kb = 40)
            {
                var path = Path.Combine(incoming, name);
                File.WriteAllBytes(path, new byte[kb * 1024]);
                return path;
            }
            var manualFile = NewFile("AHU-1 manual.pdf", 2300);
            var warrantyFile = NewFile("Boiler warranty.pdf");
            var certFile = NewFile("Fire certificate.docx");
            var photoFile = NewFile("Roof photo.jpg", 900);
            var invoiceFile = NewFile("Invoice.pdf");
            var docs = vm.Documents;
            var dv = w.DocumentsView;
            DocumentFolder FolderNamed(string n) => docs.AllFolders.Single(f => f.Name == n);
            DocumentInfo Doc(long id) => docs.AllDocuments.Single(d => d.Id == id);

            w.Tabs.SelectedItem = w.DocumentsTab;
            Pump(300);
            Assert.Equal(8, docs.AllFolders.Count);
            Assert.Equal(Visibility.Visible, dv.DropHint.Visibility);
            Screenshot((FrameworkElement)w.Content, "17-documentation-empty");

            docs.SelectedFolder = docs.Folders.Single(f => f.Name == "Manuals");
            var manualId = Assert.Single(dv.AddFiles(new[] { manualFile })).Id;
            Assert.True(File.Exists(Path.Combine(folder, "Documents", "Manuals", "AHU-1 manual.pdf")));
            var warrantyId = Assert.Single(dv.AddFiles(new[] { warrantyFile }, FolderNamed("Warranties"))).Id;
            var certId = Assert.Single(dv.AddFiles(new[] { certFile }, FolderNamed("Certificates"))).Id;
            dv.AddFiles(new[] { photoFile }, FolderNamed("Photos"));
            Assert.Equal(4, docs.AllDocuments.Count);
            // The same name in the same folder: replaced (test mode answers Yes), links and expiry kept
            dv.SetExpiry(Doc(manualId), today.AddYears(2));
            var replaced = Assert.Single(dv.AddFiles(new[] { manualFile }, FolderNamed("Manuals")));
            Assert.Equal(manualId, replaced.Id);
            Assert.Equal(4, docs.AllDocuments.Count);
            Assert.Equal(today.AddYears(2), Doc(manualId).ExpiresAt);

            // Expiry: one expires in 10 days, one expired 5 days ago
            dv.SetExpiry(Doc(warrantyId), today.AddDays(10));
            dv.SetExpiry(Doc(certId), today.AddDays(-5));
            Assert.Equal(2, docs.Expiring.Count);
            Assert.True(docs.Expiring[0].IsExpired);
            Assert.True(docs.HasExpiring);

            // Links to model elements: from the element's Properties and from the model selection
            Assert.Equal(1, mv.LinkDocuments(aWall, new[] { Doc(manualId) }));
            mv.SetSelection(new[] { roof.Label });
            Assert.Equal(1, docs.LinkElements(Doc(certId), mv.SelectedOrderElements()));
            Assert.Single(docs.ForElement(aWall.GlobalId));
            Assert.Equal("AHU-1 manual.pdf", docs.ForElement(aWall.GlobalId).Single().Name);
            Assert.NotNull(Doc(manualId).Elements.Single().FmCode ?? Doc(manualId).Elements.Single().Name);

            // Attachments to a work order: a new file goes to "Work orders" as "#N name"
            var leak = vm.AllOrders.Single(o => o.Title == "Water leak in the toilet");
            var od2 = new WorkOrderDialog(leak, null, vm) { ShowActivated = false };
            od2.Show(); Pump();
            od2.AttachNewFiles(new[] { invoiceFile });
            od2.AttachDocuments(new[] { Doc(warrantyId) });
            Assert.Equal(2, od2.AttachedDocumentCount);
            Assert.True(File.Exists(Path.Combine(folder, "Documents", "Work orders", $"#{leak.Number} Invoice.pdf")));
            Pump(200);
            Screenshot((FrameworkElement)od2.Content, "19-order-documents");
            var savedLeak = od2.SaveForTests();
            od2.Close();
            vm.SaveOrder(savedLeak!);
            Assert.Equal(2, docs.ForOrder(leak.Id).Count);
            Assert.Equal($"{leak.Number}", docs.Row(Doc(warrantyId)).OrdersText);

            // The element's Properties show its documents
            w.Tabs.SelectedItem = w.ModelTab;
            mv.SetSelection(new[] { aWall.Label });
            mv.RightTabs.SelectedItem = mv.PropertiesTab;
            Pump(400);
            Assert.Single(((System.Collections.IEnumerable)mv.DocumentsList.ItemsSource).Cast<object>());
            Screenshot((FrameworkElement)w.Content, "18-model-documents");
            mv.ClearSelection_ForTests();

            // Search
            w.Tabs.SelectedItem = w.DocumentsTab;
            docs.SelectedFolder = docs.Folders[0];
            docs.Search = "warranty";
            Assert.Single(docs.Documents);
            docs.Search = "";
            docs.Filter = DocumentFilter.Expiring;
            Assert.Single(docs.Documents);
            docs.Filter = DocumentFilter.Expired;
            Assert.Single(docs.Documents);
            docs.Filter = DocumentFilter.All;
            Assert.Equal(5, docs.Documents.Count);

            // Folders: new, move, rename, delete (documents go to Other)
            var fire = vm.Db!.SaveDocumentFolder(new DocumentFolder { Name = "Fire safety" });
            vm.NotifyChanged();
            dv.MoveTo(Doc(certId), fire);
            Assert.True(File.Exists(Path.Combine(folder, "Documents", "Fire safety", "Fire certificate.docx")));
            dv.RenameFolder(docs.AllFolders.Single(f => f.Id == fire.Id), "Fire protection");
            Assert.True(File.Exists(docs.FullPath(Doc(certId))));
            Assert.Contains("Fire protection", Doc(certId).Path);
            dv.DeleteFolder(docs.AllFolders.Single(f => f.Id == fire.Id));
            Assert.Equal(DocumentFolder.Other, docs.AllFolders.Single(f => f.Id == Doc(certId).FolderId).Name);
            Assert.True(File.Exists(docs.FullPath(Doc(certId))));
            Assert.Equal(today.AddDays(-5), Doc(certId).ExpiresAt); // the expiry date stays
            Assert.Single(Doc(certId).Elements);

            // v0.1.5: a folder tree, as in Explorer (the same tree on disk)
            var designs = dv.CreateFolder("Building services", null);
            var hvacFolder = dv.CreateFolder("HVAC", designs);
            var docsDir = Path.Combine(folder, "Documents");
            Assert.True(Directory.Exists(Path.Combine(docsDir, "Building services", "HVAC")));
            var designsNode = docs.FolderTree.Single(n => n.Folder?.Id == designs.Id);
            Assert.Equal("HVAC", Assert.Single(designsNode.Children).Name);
            Assert.True(designsNode.IsExpanded);
            var photoId = docs.AllDocuments.Single(d => d.Name == "Roof photo.jpg").Id;
            Assert.Equal(2, dv.MoveDocuments(new[] { manualId, photoId }, hvacFolder));
            Assert.True(File.Exists(Path.Combine(docsDir, "Building services", "HVAC", "AHU-1 manual.pdf")));
            Assert.True(File.Exists(Path.Combine(docsDir, "Building services", "HVAC", "Roof photo.jpg")));
            docs.SelectedFolder = docs.Folders.Single(n => n.Folder?.Id == hvacFolder.Id);
            Assert.Equal(2, docs.Documents.Count);  // a folder shows only its own documents
            Assert.Equal("Building services / HVAC", docs.Documents[0].FolderName);
            docs.SelectedFolder = docs.Folders.Single(n => n.Folder?.Id == designs.Id);
            Assert.Empty(docs.Documents);
            docs.Search = "roof";                   // a search looks in all folders
            Assert.Single(docs.Documents);
            docs.Search = "";
            // A folder moves with its documents; not into its own sub-folder
            dv.MoveFolder(docs.AllFolders.Single(f => f.Id == hvacFolder.Id), null);
            Assert.True(File.Exists(Path.Combine(docsDir, "HVAC", "AHU-1 manual.pdf")));
            Assert.True(File.Exists(docs.FullPath(Doc(manualId))));
            dv.MoveFolder(docs.AllFolders.Single(f => f.Id == hvacFolder.Id), docs.AllFolders.Single(f => f.Id == designs.Id));
            Assert.True(File.Exists(Path.Combine(docsDir, "Building services", "HVAC", "AHU-1 manual.pdf")));
            Assert.Throws<ArgumentException>(() => dv.MoveFolder(docs.AllFolders.Single(f => f.Id == designs.Id), docs.AllFolders.Single(f => f.Id == hvacFolder.Id)));
            Assert.Contains(docs.FolderOptions, o => o.Path == "Building services / HVAC" && o.Depth == 1);
            // Deleting a folder: its documents go to Other and its directory goes
            var old = dv.CreateFolder("Old", docs.AllFolders.Single(f => f.Id == designs.Id));
            var oldNote = NewFile("Old note.txt", 1);
            var oldId = Assert.Single(dv.AddFiles(new[] { oldNote }, old)).Id;
            Assert.Equal(old.Id, docs.SelectedFolder?.Folder?.Id); // shows the folder the file went to
            dv.DeleteFolder(docs.AllFolders.Single(f => f.Id == old.Id));
            Assert.Equal(DocumentFolder.Other, docs.PathOf(Doc(oldId).FolderId));
            Assert.False(Directory.Exists(Path.Combine(docsDir, "Building services", "Old")));
            docs.SelectedFolder = docs.Folders.Single(n => n.Folder?.Id == hvacFolder.Id);
            docs.SelectedDocument = docs.Documents.Single(r => r.Document.Id == manualId);
            Pump(400);
            Assert.Equal("Building services / HVAC", ((FolderOption)dv.DetailFolder.SelectedItem).Path);
            Screenshot((FrameworkElement)w.Content, "23-folder-tree");

            // Open (nothing starts in test mode)
            DocumentUi.LastOpened = null;
            DocumentUi.Open(w, vm, Doc(manualId));
            Assert.EndsWith("AHU-1 manual.pdf", DocumentUi.LastOpened);

            // Picker dialog
            var pick = new DocumentPickerDialog(vm, $"Link documents to {aWall.DisplayName}", new[] { manualId }) { ShowActivated = false };
            pick.Show();
            pick.Check(warrantyId);
            Pump(300);
            Screenshot((FrameworkElement)pick.Content, "20-document-picker");
            pick.Close();

            docs.SelectedFolder = docs.Folders[0];
            docs.SelectedDocument = docs.Documents.Single(r => r.Document.Id == warrantyId);
            Pump(400);
            Screenshot((FrameworkElement)w.Content, "17-documentation");
            w.Tabs.SelectedItem = w.Tabs.Items[0];
            Pump(400);
            Screenshot((FrameworkElement)w.Content, "21-overview-documents");
            w.Tabs.SelectedItem = w.ModelTab;
            Pump(200);

            // Models tab: what is loaded, then an update to a new export and back to the earlier version
            w.ModelView.RightTabs.SelectedItem = w.ModelView.ModelsTab;
            PumpUntil(() => w.ModelView.Summary is not null, TimeSpan.FromMinutes(1));
            Assert.True(w.ModelView.Summary!.Elements > 50);
            Assert.Single(w.ModelView.ModelRows);
            Pump(300);
            Screenshot((FrameworkElement)w.Content, "12-models");

            var export2 = Path.Combine(Path.GetTempPath(), "AC20-FZK-Haus-new.ifc");
            File.Copy(sample, export2, overwrite: true);
            var update = w.ModelView.UpdateModelAsync(export2, confirm: false);
            PumpUntil(() => update.IsCompleted, TimeSpan.FromMinutes(2));
            Assert.True(update.Result);
            PumpUntil(() => w.ModelView.IsModelLoaded, TimeSpan.FromMinutes(2));
            Assert.True(w.ModelView.LastChanges!.IsEmpty, "The same model must show no changes");
            Assert.EndsWith("AC20-FZK-Haus-new.ifc", vm.ModelPath);
            var versions = vm.ModelVersions();
            Assert.Single(versions);
            Assert.True(File.Exists(vm.ProjectPath(versions[0].Path)));
            Console.WriteLine($"Update: {w.ModelView.StatusText.Text}");

            var restored = vm.RestoreModelVersion(versions[0]);
            Assert.True(File.Exists(restored));
            Assert.Single(vm.ModelVersions()); // the replaced file became the version
            var reload = w.ModelView.EnsureLoadedAsync();
            PumpUntil(() => reload.IsCompleted && w.ModelView.IsModelLoaded, TimeSpan.FromMinutes(2));
            w.ModelView.RefreshModelPanel();
            Pump(300);
            Screenshot((FrameworkElement)w.Content, "13-models-versions");
            File.Delete(export2);
            Assert.True(File.Exists(ProjectCard.ThumbnailPath(project)), "No picture of the model for the start screen");

            // ---- v0.1.6: several models at once ----
            Assert.Throws<InvalidOperationException>(() => vm.ImportModel(sample)); // same file name: that is an update
            var secondIfc = SecondSamplePath();
            if (secondIfc is not null)
            {
                var first = w.ModelView.LoadedModel!.Models[0];
                int firstElements = first.Elements.Count, firstMeshes = w.ModelView.MeshCount;
                // Several files chosen at once; one of them is not an IFC: the others are added, it is reported
                var broken = Path.Combine(Path.GetTempPath(), "broken-export.ifc");
                File.WriteAllText(broken, "ISO-10303-21;\nthis is not a model\n");
                var adding = w.ModelView.AddModelsAsync(new[] { secondIfc, broken }, ask: false);
                PumpUntil(() => adding.IsCompleted, TimeSpan.FromMinutes(5));
                Assert.True(adding.Result);
                Console.WriteLine($"Add models: {w.ModelView.LastAddReport}");
                Assert.Contains("broken-export.ifc", w.ModelView.LastAddReport);
                Assert.Equal(2, vm.Models.Count); // the broken file was taken out of the project again
                File.Delete(broken);
                var set = w.ModelView.LoadedModel!;
                Assert.Equal(2, set.Models.Count);
                Assert.Same(first, set.Models[0]); // the open model is kept, only the new one is read
                Assert.Equal(firstElements + set.Models[1].Elements.Count, set.Elements.Count);
                Assert.True(w.ModelView.MeshCount > firstMeshes, "The second model has no 3D parts");
                Assert.Equal(2, w.ModelView.Tree.Items.Count); // a branch per model
                Assert.Equal(2, w.ModelView.ModelRows.Count);
                Console.WriteLine($"Two models: {w.ModelView.StatusText.Text}");

                // The levels of one model are used for both; the other model can be chosen
                var lists = w.ModelView.PlanLevels();
                Console.WriteLine($"Levels: {string.Join(", ", lists)} (from model {w.ModelView.LevelSource}); all: {string.Join(", ", set.Tree.Select(x => x.Name))}");
                var ownLevels = set.Models[w.ModelView.LevelSource].Tree.Select(x => x.Name).Where(n => n != IfcModel.NoLevel).ToList();
                Assert.All(ownLevels, l => Assert.Contains(l, lists));
                Assert.True(lists.Count < set.Tree.Count(x => x.Name != IfcModel.NoLevel), "The levels were not put together");
                int otherModel = 1 - w.ModelView.LevelSource;
                w.ModelView.UseLevelsOf(w.ModelView.ModelRows[otherModel].Info);
                Assert.Equal(otherModel, w.ModelView.LevelSource);
                Assert.All(set.Models[otherModel].Tree.Select(x => x.Name).Where(n => n != IfcModel.NoLevel), l => Assert.Contains(l, w.ModelView.PlanLevels()));
                w.UndoOrRedo(redo: false);
                Assert.Equal(lists, w.ModelView.PlanLevels());

                // An element of the second model: selected by its GlobalId (as from a work order), with its properties
                var other = set.Models[1].Elements.Values.First(e => w.ModelView.BoundsOfElement(e.Label) is { IsEmpty: false });
                w.ModelView.SelectByGuids(new[] { other.GlobalId });
                Pump(300);
                Assert.Equal(new[] { other.Label }, w.ModelView.Selection);
                Assert.Equal(1, ModelSet.IndexOf(other.Label));
                Assert.Contains(w.ModelView.ModelRows[1].Name, w.ModelView.ElSub.Text);
                Assert.NotEmpty(set.GetProperties(other.Label));
                w.ModelView.FitSmart();
                w.ModelView.ClearSelection_ForTests();
                Pump(300);
                w.ModelView.RightTabs.SelectedItem = w.ModelView.ModelsTab;
                w.ModelView.FitSmart();
                Pump(500);
                Screenshot((FrameworkElement)w.Content, "25-two-models");

                // Switching the second model off hides its elements (and is remembered)
                var everything = new Rect(0, 0, w.ModelView.Viewport.ActualWidth, w.ModelView.Viewport.ActualHeight);
                Assert.Contains(w.ModelView.ElementsInBox(everything, crossing: true), l => ModelSet.IndexOf(l) == 1);
                w.ModelView.SetModelVisible(w.ModelView.ModelRows[1].Info, false);
                Pump(300);
                Assert.DoesNotContain(w.ModelView.ElementsInBox(everything, crossing: true), l => ModelSet.IndexOf(l) == 1);
                Assert.Contains(w.ModelView.ElementsInBox(everything, crossing: true), l => ModelSet.IndexOf(l) == 0);
                Assert.False(vm.Models[1].Visible);
                w.ModelView.SetModelVisible(w.ModelView.ModelRows[1].Info, true);
                Pump(300);
                Assert.Contains(w.ModelView.ElementsInBox(everything, crossing: true), l => ModelSet.IndexOf(l) == 1);

                var remove = w.ModelView.RemoveModelAsync(vm.Models[1]);
                PumpUntil(() => remove.IsCompleted, TimeSpan.FromMinutes(2));
                Assert.Single(w.ModelView.LoadedModel!.Models);
                Assert.Same(first, w.ModelView.LoadedModel!.Models[0]);
                Assert.Equal(firstElements, w.ModelView.LoadedModel!.Elements.Count);
                Assert.Single(vm.Models);
            }
            TestLongListInSmallWindow(w);
            w.Tabs.SelectedItem = w.ModelTab;
            Pump(300);
            TestCeilingLamps(w);
        }

        // ---- v0.1.5: the 3D cache, and opening times ----
        if (sample is not null)
        {
            w.Tabs.SelectedItem = w.ModelTab;
            MeasureOpening(w, "sample", TimeSpan.FromMinutes(2));
            var big = BigSamplePath();
            if (big is not null)
            {
                foreach (var m in vm.Models) vm.RemoveModel(m); // the big model alone
                vm.ImportModel(big);
                MeasureOpening(w, "big model", TimeSpan.FromMinutes(15));
                MeasureTurning(w, "big model");
                Screenshot((FrameworkElement)w.Content, "22-big-model");
                using (var stalls = new StallMeter())
                {
                    var time = System.Diagnostics.Stopwatch.StartNew();
                    w.ModelView.SplitButton.IsChecked = true;
                    PumpUntil(() => w.ModelView.IsPlanShown, TimeSpan.FromMinutes(1));
                    var made = time.Elapsed.TotalSeconds;
                    Pump(500);
                    for (int i = 0; i < 6; i++) { w.ModelView.Plan.ZoomAt(new Point(200, 200), i < 3 ? 1 : -1); Pump(60); }
                    var d = w.ModelView.Plan.Data!;
                    Console.WriteLine($"Plan of the big model: {made:0.00} s, {d.Elements.Count} cut, {d.Lower.Count} lower, {d.Rooms.Count} rooms; longest stall {stalls.Longest.TotalMilliseconds:0} ms");
                    foreach (var cached in new[] { false, true, false, true })
                    {
                        var plan = w.ModelView.MeasurePlanFpsAsync(cached);
                        PumpUntil(() => plan.IsCompleted, TimeSpan.FromMinutes(2));
                        Console.WriteLine($"Plan of the big model while the camera mark moves, {(cached ? "kept as a picture" : "drawn each time (as before)")}: {plan.Result:0.0} fps");
                    }
                    w.ModelView.MeasureRays(200);
                    Console.WriteLine($"Rays for walking, big model: {w.ModelView.MeasureRays(400) / 400 * 1000:0.000} ms each");
                    var levels = w.ModelView.SplitLevelBox.Items;
                    w.ModelView.SplitLevelBox.SelectedIndex = levels.Count / 2;
                    PumpUntil(() => w.ModelView.IsPlanShown, TimeSpan.FromMinutes(1));
                    w.ModelView.Plan.Fit();
                    Pump(500);
                    Screenshot((FrameworkElement)w.Content, "46-big-plan");
                    w.ModelView.SplitButton.IsChecked = false;
                    Pump(300);
                }
            }
        }

        // Start screen: the project is a card with its numbers; a moved project shows a warning
        AppSettings.RecentProjects.Touch(Path.Combine(folder, "Moved project.fmdb"), DateTime.Now.AddDays(-3));
        vm.CloseProject();
        w.RefreshStartScreen();
        PumpUntil(() => w.StartCards.Where(c => c.Exists).All(c => c.Loaded), TimeSpan.FromSeconds(30));
        Pump(300);
        Assert.Equal(2, w.StartCards.Count);
        var card = w.StartCards.First(c => c.Exists);
        Assert.Equal("Test project", card.Name);
        Assert.Contains("open order", card.OrdersText);
        Assert.True(w.StartCards.Single(c => !c.Exists).Missing);
        AppSettings.RecentProjects.SetPinned(project, true);
        w.RefreshStartScreen();
        PumpUntil(() => w.StartCards.Where(c => c.Exists).All(c => c.Loaded), TimeSpan.FromSeconds(30));
        Pump(300);
        Assert.True(w.StartCards[0].Pinned);
        Screenshot((FrameworkElement)w.Content, "14-start-projects");

        // A picture of your own on the card, and back to the picture of the model
        var picture = Path.Combine(folder, "own picture.png");
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(new WriteableBitmap(40, 20, 96, 96, PixelFormats.Bgr32, null)));
        using (var fs = File.Create(picture)) enc.Save(fs);
        ProjectCard.SetOwnPicture(project, picture);
        Assert.NotNull(ProjectCard.OwnPicture(project));
        ProjectCard.RemoveOwnPicture(project);
        Assert.Null(ProjectCard.OwnPicture(project));

        // The size of a small laptop screen
        vm.OpenProject(project);
        w.Width = 1280; w.Height = 720;
        foreach (var (tab, name) in new[] { (w.OverviewTab, "overview"), (w.OrdersTab, "orders"), (w.PeopleTab, "people"), (w.DocumentsTab, "documents") })
        {
            w.Tabs.SelectedItem = tab;
            Pump(300);
            Screenshot((FrameworkElement)w.Content, "30-small-" + name);
        }
        vm.CloseProject();

        // Renamed: the file, the card with its star and picture, and the project opened last
        w.RefreshStartScreen();
        w.RenameProject(w.StartCards.First(c => c.Exists), "BioSense");
        var renamed = w.StartCards.First(c => c.Exists);
        Assert.Equal("BioSense", renamed.Name);
        Assert.True(renamed.Pinned);
        Assert.False(File.Exists(project));
        vm.OpenProject(renamed.Path);
        Assert.NotEmpty(vm.AllOrders);
        vm.CloseProject();

        w.Close();
        vm.CloseProject();
        AppSettings.LastProject = null;
        AppSettings.FolderOverride = null;
    });
}
