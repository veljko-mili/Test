using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Fm.Core;
using Fm.Drawings;
using Fm.Ifc;
using HelixToolkit.Wpf;
using Microsoft.Win32;

namespace Fm.App.Views;

/// <summary>A drawing in the list of the drawings panel.</summary>
public sealed class DrawingRow
{
    public DrawingRow(DrawingInfo info) => Info = info;
    public DrawingInfo Info { get; }
    public string Name => Info.Name;
    public string? Level => Info.Level;
    public bool Visible => Info.Visible;
    public string StateText => Info.Aligned ? "" : "not aligned";
}

/// <summary>A layer in the layers list.</summary>
public sealed class LayerRow
{
    public required string Name { get; init; }
    public required bool IsOn { get; init; }
    public required Brush Brush { get; init; }
    public required int Count { get; init; }
    public string CountText => Count.ToString();
}

/// <summary>DWG, DXF and PDF floor plans shown in the model view, aligned with the model like in Dalux.</summary>
public partial class ModelView
{
    private const double SnapPixels = 14;

    /// <summary>A drawing that has been read from its file and placed in the scene.</summary>
    private sealed class LoadedDrawing
    {
        public required DrawingInfo Info { get; set; }
        public required Drawing2D Data { get; init; }
        public required SnapIndex Snap { get; init; }
        /// <summary>The plan's lines in the scene (one model per colour), placed by <see cref="Model3D.Transform"/>.</summary>
        public Model3DGroup Group { get; } = new();
        public List<Color> Colors { get; } = new();
        /// <summary>Line width the meshes were built with, in drawing units.</summary>
        public double Thickness { get; set; }
        public int Version { get; set; }
        /// <summary>The picture of a PDF page, in several sizes (each half of the one before); empty for a CAD drawing.</summary>
        public IReadOnlyList<System.Windows.Media.Imaging.BitmapSource> Pictures { get; init; } = Array.Empty<System.Windows.Media.Imaging.BitmapSource>();
        public bool IsPicture => Data.Image is not null;
        /// <summary>The lines for the floor plan next to 3D, with the layers that were off when they were made.</summary>
        public IReadOnlyList<(Color, Geometry)>? PlanLines { get; set; }
        public string? PlanLinesHidden { get; set; }
    }

    private sealed record PlanFile(Drawing2D Data, SnapIndex Snap, IReadOnlyList<System.Windows.Media.Imaging.BitmapSource> Pictures, double Seconds);

    private enum AlignStep { None, DrawingA, ModelA, DrawingB, ModelB }

    private readonly Dictionary<long, LoadedDrawing> _drawings = new();
    private readonly Model3DGroup _drawingGroup = new();
    private AlignStep _alignStep;
    private bool IsAligning => _alignStep != AlignStep.None;
    private (double X, double Y) _dA, _dB, _mA, _mB;
    private SphereVisual3D? _cursor;
    private bool _updatingDrawingUi;
    private System.Windows.Threading.DispatcherTimer? _penTimer;

    private string? PlanLevel => PlanViewButton.IsChecked == true ? PlanLevelBox.SelectedItem as string : null;
    private LoadedDrawing? SelectedDrawing =>
        DrawingList.SelectedItem is DrawingRow r && _drawings.TryGetValue(r.Info.Id, out var d) ? d : null;

    // For tests
    internal int DrawingCount => _drawings.Count;
    internal double? ShownElevationOf(long id) => _drawings.TryGetValue(id, out var d) ? ShownElevation(d) : null;
    internal double LevelFloor(string level) => LevelElevation(level);
    internal bool IsDrawingShown(long id) => _drawings.TryGetValue(id, out var d) && d.Group.Children.Count > 0 && _drawingGroup.Children.Contains(d.Group);
    internal string LastDrawingTimings { get; private set; } = "";
    internal bool IsDrawingBusy => _busyDrawings > 0;
    private int _busyDrawings;
    private readonly Dictionary<string, double> _levelTop = new();

    /// <summary>Hit tests look only at the model, not at the plans' many line strips or the markers.</summary>
    private HitTestFilterBehavior ModelOnly(DependencyObject o) =>
        ReferenceEquals(o, DrawingRoot) || ReferenceEquals(o, MarkerRoot) || ReferenceEquals(o, _sectionVisual) || ReferenceEquals(o, _edgeLines)
            ? HitTestFilterBehavior.ContinueSkipSelfAndChildren
            : HitTestFilterBehavior.Continue;

    /// <summary>Reads a plan and prepares it for snapping, on a background thread.</summary>
    private static PlanFile ReadPlan(string path, int page)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var data = PdfPlan.IsPdf(path) ? PdfPlan.Read(path, page) : DrawingReader.Read(path);
        var cell = Math.Max(data.Width, data.Height) / 200;
        var snap = new SnapIndex(data.Vertices(), cell > 0 ? cell : 1);
        return new PlanFile(data, snap, Pictures(data.Image), sw.Elapsed.TotalSeconds);
    }

    private static List<System.Windows.Media.Imaging.BitmapSource> Pictures(PlanImage? image)
    {
        var result = new List<System.Windows.Media.Imaging.BitmapSource>();
        if (image is null) return result;
        System.Windows.Media.Imaging.BitmapSource b = ToBitmap(image);
        result.Add(b);
        while (Math.Max(b.PixelWidth, b.PixelHeight) > 700)
        {
            b = new System.Windows.Media.Imaging.WriteableBitmap(new System.Windows.Media.Imaging.TransformedBitmap(b, new ScaleTransform(0.5, 0.5)));
            b.Freeze();
            result.Add(b);
        }
        return result;
    }

    internal static System.Windows.Media.Imaging.BitmapSource ToBitmap(PlanImage image)
    {
        var b = System.Windows.Media.Imaging.BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Bgra32, null, image.Bgra, image.Width * 4);
        b.Freeze();
        return b;
    }

    private void InitDrawings()
    {
        DrawingRoot.Content = IsDirectX ? null : _drawingGroup; // with DirectX, the plans are drawn as lines there
        Viewport.CameraChanged += (_, _) => OnCameraChanged();
        Viewport.SizeChanged += (_, _) => OnCameraChanged();
    }

    private void ClearDrawingScene()
    {
        _levelTop.Clear();
        CancelAlignment();
        _drawingGroup.Children.Clear();
        _drawings.Clear();
        DxSyncDrawings();
        SyncPlanDrawings();
        DrawingList.ItemsSource = null;
        DrawingList.Visibility = Visibility.Collapsed;
        UpdateDrawingDetails();
    }

    /// <summary>Reads the project's drawings from their files (after a model or project change).</summary>
    private async void ReloadDrawings()
    {
        ClearDrawingScene();
        if (_vm?.Db is null) return;
        foreach (var info in _vm.Db.GetDrawings())
        {
            var path = _vm.ProjectPath(info.Path);
            if (path is null || !File.Exists(path)) continue;
            try
            {
                _busyDrawings++;
                var file = await Task.Run(() => ReadPlan(path, info.Page));
                await AddLoadedAsync(info, file);
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Drawing \"{info.Name}\" could not be read: {ex.Message}";
            }
            finally { _busyDrawings--; }
        }
        RefreshDrawingList();
    }

    /// <summary>After undo: the plans as they are in the project now. Only a plan that came back is read from its file.</summary>
    private async void SyncDrawingsWithProject()
    {
        if (_vm?.Db is not { } db || _model is null) return;
        var now = db.GetDrawings();
        foreach (var gone in _drawings.Keys.Where(id => now.All(d => d.Id != id)).ToList())
        {
            _drawingGroup.Children.Remove(_drawings[gone].Group);
            _drawings.Remove(gone);
        }
        foreach (var info in now)
        {
            if (_drawings.TryGetValue(info.Id, out var d) && d.Info.Path == info.Path && d.Info.Page == info.Page)
            {
                bool layers = d.Info.HiddenLayers != info.HiddenLayers;
                d.Info = info;
                ApplyMaterials(d);
                PlacePlan(d);
                if (layers) _ = RebuildAsync(d);
                continue;
            }
            var path = _vm.ProjectPath(info.Path);
            if (path is null || !File.Exists(path)) continue;
            _busyDrawings++;
            try
            {
                var file = await Task.Run(() => ReadPlan(path, info.Page));
                if (!ReferenceEquals(db, _vm.Db)) return;
                await AddLoadedAsync(info, file);
            }
            catch (Exception ex) { StatusText.Text = $"Drawing \"{info.Name}\" could not be read: {ex.Message}"; }
            finally { _busyDrawings--; }
        }
        UpdateDrawingVisibility();
        DxSyncDrawings();
        SyncPlanDrawings();
        RefreshDrawingList();
    }

    private async Task<LoadedDrawing> AddLoadedAsync(DrawingInfo info, PlanFile file)
    {
        var d = new LoadedDrawing { Info = info, Data = file.Data, Snap = file.Snap, Pictures = file.Pictures };
        _drawings[info.Id] = d;
        PlacePlan(d);
        await RebuildAsync(d);
        return d;
    }

    private void RefreshDrawingList(long? select = null)
    {
        var keep = select ?? (DrawingList.SelectedItem as DrawingRow)?.Info.Id;
        var rows = _drawings.Values.Select(d => new DrawingRow(d.Info)).OrderBy(r => r.Level).ThenBy(r => r.Name).ToList();
        DrawingList.ItemsSource = rows;
        DrawingList.SelectedItem = rows.FirstOrDefault(r => r.Info.Id == keep) ?? rows.FirstOrDefault();
        NoDrawingsText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DrawingList.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateDrawingDetails();
    }

    private void Save(LoadedDrawing d, string what, string? mergeKey = null) =>
        _vm?.Change($"{what} \"{d.Info.Name}\"", () => _vm.Db?.SaveDrawing(d.Info), mergeKey is null ? null : $"{mergeKey}{d.Info.Id}");

    // ---------- Panel ----------
    private void Drawings_Click(object sender, RoutedEventArgs e)
    {
        RightTabs.SelectedItem = DrawingsTab;
        RefreshDrawingList();
    }

    private async void AddDrawing_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.Db is null) return;
        if (_model is null)
        {
            Ui.Show(Owner, "Load the IFC model first, so the plan can be placed on it.", "Drawings", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new OpenFileDialog { Filter = "Floor plans (*.dwg;*.dxf;*.pdf)|*.dwg;*.dxf;*.pdf", Title = "Choose a floor plan" };
        if (dlg.ShowDialog(Owner) != true) return;
        int page = 0;
        if (PdfPlan.IsPdf(dlg.FileName))
        {
            try
            {
                if (PdfPlan.PageCount(dlg.FileName) > 1)
                {
                    var pages = new PdfPageDialog(dlg.FileName) { Owner = Owner };
                    if (pages.ShowDialog() != true) return;
                    page = pages.Page;
                }
            }
            catch (Exception ex)
            {
                Ui.Show(Owner, "The plan could not be read:\n" + ex.Message, "Drawings", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
        }
        await AddDrawingAsync(dlg.FileName, PlanLevel ?? SplitLevel ?? (_focused is { } f ? _model.Find(f)?.Storey : null), page);
    }

    /// <summary>Copies a plan (DWG, DXF or a page of a PDF) into the project, reads it and places it roughly on the model.</summary>
    internal async Task<DrawingInfo?> AddDrawingAsync(string file, string? level, int page = 0)
    {
        if (_vm?.Db is null) return null;
        // The program stays usable while the plan is read: everything heavy runs in the background.
        Mouse.OverrideCursor = Cursors.AppStarting;
        _busyDrawings++;
        try
        {
            StatusText.Text = $"Reading {Path.GetFileName(file)}…";
            var target = await Task.Run(() => _vm.CopyIntoProject(file, "Drawings"));
            var plan = await Task.Run(() => ReadPlan(target, page));
            var data = plan.Data;
            if (data.IsEmpty)
            {
                Ui.Show(Owner, "No lines were found in the model space of this drawing.", "Drawings", MessageBoxButton.OK, MessageBoxImage.Information);
                return null;
            }
            level = ListName(level) ?? PlanLevels().FirstOrDefault();
            var info = new DrawingInfo
            {
                Path = Path.GetRelativePath(_vm.Db.ProjectFolder, target),
                Name = page > 0 ? $"{Path.GetFileNameWithoutExtension(target)} – page {page + 1}" : "",
                Page = page,
                Level = level,
                Elevation = LevelElevation(level) + 0.02,
                HiddenLayerSet = data.Layers.Where(l => !l.IsOn).Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase),
            };
            info.Transform = RoughPlacement(data, level);
            _vm.Change(() => $"Add plan \"{info.Name}\"", () => _vm.Db.SaveDrawing(info));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await AddLoadedAsync(info, plan);
            RightTabs.SelectedItem = DrawingsTab;
            RefreshDrawingList(info.Id);
            LastDrawingTimings = $"read {plan.Seconds:0.00} s, shown {sw.Elapsed.TotalSeconds:0.00} s"
                                 + (data.Image is null ? $", {data.Lines.Count} lines, {data.PointCount} points (from {data.RawPointCount})" : "");
            StatusText.Text = data.Image is null
                ? $"Plan \"{info.Name}\" added ({data.Lines.Count} lines, {data.Layers.Count} layers; {LastDrawingTimings}). Align it with 2 points."
                : $"Plan \"{info.Name}\" added. A PDF has no size in metres: align it with 2 points.";
            return info;
        }
        catch (Exception ex)
        {
            Ui.Show(Owner, "The drawing could not be read:\n" + ex.Message, "Drawings", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        finally
        {
            _busyDrawings--;
            Mouse.OverrideCursor = null;
        }
    }

    private void DrawingList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        CancelAlignment();
        UpdateDrawingDetails();
    }

    private void UpdateDrawingDetails()
    {
        var d = SelectedDrawing;
        DrawingDetails.Visibility = d is null ? Visibility.Collapsed : Visibility.Visible;
        LayersPanel.Visibility = d is null || d.IsPicture ? Visibility.Collapsed : Visibility.Visible;
        if (d is null) return;

        _updatingDrawingUi = true;
        try
        {
            DrawingLevelBox.ItemsSource = PlanLevels();
            DrawingLevelBox.SelectedItem = ListName(d.Info.Level);
            DrawingElevationBox.Text = d.Info.Elevation.ToString("0.###");
            DrawingOpacity.Value = d.Info.Opacity;
            KeepScaleBox.IsEnabled = d.Data.MetersPerUnit > 0;
            var units = d.Data.MetersPerUnit > 0 ? $"Drawing units: {d.Data.UnitsName}. " : "The drawing has no units. ";
            if (d.IsPicture)
                DrawingScaleText.Text = $"PDF, 1 : {d.Info.Scale * 1000:0.#} on paper, rotation {d.Info.Rotation * 180 / Math.PI:0.##}°"
                                        + (d.Info.Aligned ? "" : " (a guess – align it with 2 points)");
            else DrawingScaleText.Text = units + $"1 unit = {d.Info.Scale:0.######} m, rotation {d.Info.Rotation * 180 / Math.PI:0.##}°"
                                    + (d.Info.Aligned ? "" : " (placed roughly – align it with 2 points)");

            var hidden = d.Info.HiddenLayerSet;
            var counts = d.Data.Lines.GroupBy(l => l.Layer).ToDictionary(g => g.Key, g => g.Count());
            LayerList.ItemsSource = d.Data.Layers.Select((l, i) => new LayerRow
            {
                Name = l.Name,
                IsOn = !hidden.Contains(l.Name),
                Brush = new SolidColorBrush(Color.FromRgb(l.R, l.G, l.B)),
                Count = counts.GetValueOrDefault(i),
            }).Where(r => r.Count > 0).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        finally { _updatingDrawingUi = false; }
    }

    private void DrawingVisible_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: DrawingRow row } || !_drawings.TryGetValue(row.Info.Id, out var d)) return;
        SetDrawingVisible(d.Info.Id, !d.Info.Visible);
    }

    internal void SetDrawingVisible(long id, bool visible)
    {
        if (!_drawings.TryGetValue(id, out var d)) return;
        d.Info.Visible = visible;
        Save(d, visible ? "Show plan" : "Hide plan");
        UpdateDrawingVisibility();
        RefreshDrawingList(id);
    }

    private void DrawingLevel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingDrawingUi || SelectedDrawing is not { } d || DrawingLevelBox.SelectedItem is not string level) return;
        d.Info.Level = level;
        d.Info.Elevation = LevelElevation(level) + 0.02;
        Save(d, "Level of plan");
        PlacePlan(d);
        RefreshDrawingList(d.Info.Id);
    }

    private void DrawingElevation_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) DrawingElevation_Changed(sender, e);
    }

    private void DrawingElevation_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingDrawingUi || SelectedDrawing is not { } d) return;
        if (double.TryParse(DrawingElevationBox.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var z)
            || double.TryParse(DrawingElevationBox.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out z))
        {
            d.Info.Elevation = z;
            Save(d, "Height of plan");
            PlacePlan(d);
        }
        else DrawingElevationBox.Text = d.Info.Elevation.ToString("0.###");
    }

    private void DrawingOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingDrawingUi || SelectedDrawing is not { } d) return;
        d.Info.Opacity = e.NewValue;
        ApplyMaterials(d);
        DxSyncDrawings();
        SyncPlanDrawings();
        Save(d, "Opacity of plan", "opacity");
    }

    private void Layer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: LayerRow row } || SelectedDrawing is not { } d) return;
        var hidden = d.Info.HiddenLayerSet;
        if (!hidden.Remove(row.Name)) hidden.Add(row.Name);
        SetHiddenLayers(d, hidden);
    }

    private void LayersAll_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDrawing is { } d) SetHiddenLayers(d, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
    }

    private void LayersNone_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDrawing is { } d) SetHiddenLayers(d, d.Data.Layers.Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    private void SetHiddenLayers(LoadedDrawing d, HashSet<string> hidden)
    {
        d.Info.HiddenLayerSet = hidden;
        Save(d, "Layers of plan");
        _ = RebuildAsync(d);
        UpdateDrawingDetails();
    }

    private void FitDrawing_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDrawing is not { } d) return;
        d.Info.Transform = RoughPlacement(d.Data, d.Info.Level);
        d.Info.Aligned = false;
        Save(d, "Place plan");
        PlacePlan(d);
        RefreshDrawingList(d.Info.Id);
    }

    private void RemoveDrawing_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDrawing is not { } d) return;
        if (Ui.Show(Owner, $"Remove the plan \"{d.Info.Name}\" from the project?", "Drawings", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        RemoveDrawing(d.Info.Id);
    }

    internal void RemoveDrawing(long id)
    {
        if (!_drawings.TryGetValue(id, out var d)) return;
        _vm?.Change($"Remove plan \"{d.Info.Name}\"", () => _vm.Db?.DeleteDrawing(id));
        _drawingGroup.Children.Remove(d.Group);
        _drawings.Remove(d.Info.Id);
        DxSyncDrawings();
        SyncPlanDrawings();
        RefreshDrawingList();
    }

    // ---------- Placement ----------

    /// <summary>
    /// Height of a level's floor in the 3D view, taken from the geometry (works whatever the IFC coordinate system is):
    /// the bottom of its doors, or else the lower part of where its walls and columns start.
    /// </summary>
    private double LevelElevation(string? level)
    {
        if (_model is null || level is null) return 0;
        var doors = new List<double>();
        var walls = new List<double>();
        var any = new List<double>();
        foreach (var el in _model.Elements.Values.Where(e => e.Storey == level))
        {
            if (!_parts.TryGetValue(el.Label, out var parts)) continue;
            var z = parts.Min(p => p.Model.Bounds.Z);
            any.Add(z);
            if (el.IfcType == "IFCDOOR") doors.Add(z);
            else if (el.IfcType.StartsWith("IFCWALL") || el.IfcType == "IFCCOLUMN") walls.Add(z);
        }
        var list = doors.Count > 0 ? doors : walls.Count > 0 ? walls : any;
        if (list.Count == 0) return 0;
        list.Sort();
        return doors.Count > 0 ? list[list.Count / 2] : list[list.Count / 10];
    }

    /// <summary>
    /// Height the plan is drawn at. In plan view it lies at the cut height, over the cut model (as in Dalux);
    /// in 3D it lies on the floor of its level.
    /// </summary>
    private double ShownElevation(LoadedDrawing d)
    {
        if (PlanLevel is not { } level || !SameFloor(d.Info.Level, level)) return d.Info.Elevation;
        if (!_levelTop.TryGetValue(level, out var z)) _levelTop[level] = z = LevelZ(level);
        return z + PlanCutHeight + 0.01;
    }

    /// <summary>Bounds (x, y) of a level's elements, or of the whole model.</summary>
    internal Rect LevelBounds(string? level)
    {
        var box = Rect3D.Empty;
        foreach (var (label, parts) in _parts)
        {
            if (level is not null && _model?.Elements.TryGetValue(label, out var el) == true && el.Storey != level) continue;
            foreach (var (m, _) in parts) box.Union(m.Bounds);
        }
        return box.IsEmpty ? new Rect(-5, -5, 10, 10) : new Rect(box.X, box.Y, box.SizeX, box.SizeY);
    }

    /// <summary>Centres the plan on the model, scaled by its units (or a guess if it has none).</summary>
    private Similarity2D RoughPlacement(Drawing2D data, string? level)
    {
        var target = LevelBounds(level);
        double scale = data.MetersPerUnit;
        if (data.Image is not null)
        {
            // Millimetres of paper: the usual scale that makes the page a little larger than the building
            var raw = 1.25 * Math.Max(target.Width / Math.Max(data.Width, 1e-9), target.Height / Math.Max(data.Height, 1e-9)) * 1000;
            scale = new[] { 10.0, 20, 25, 50, 100, 200, 250, 500, 1000, 2000 }.MinBy(n => Math.Abs(Math.Log(n / raw))) / 1000;
        }
        else if (scale <= 0)
        {
            // No units: choose the common unit that makes the plan about as big as the model.
            var raw = Math.Max(target.Width, target.Height) / Math.Max(Math.Max(data.Width, data.Height), 1e-9);
            scale = new[] { 0.001, 0.01, 0.1, 1.0, 0.0254, 0.3048 }.MinBy(u => Math.Abs(Math.Log(u / raw)));
        }
        double cx = (data.MinX + data.MaxX) / 2, cy = (data.MinY + data.MaxY) / 2;
        return new Similarity2D(scale, 0, target.X + target.Width / 2 - cx * scale, target.Y + target.Height / 2 - cy * scale);
    }

    // ---------- Rendering ----------

    /// <summary>Builds the plan's line strips in the background and swaps them in (newest request wins).</summary>
    private async Task RebuildAsync(LoadedDrawing d)
    {
        var version = ++d.Version;
        var width = LineThickness(d);
        var hidden = d.Info.HiddenLayerSet;
        var data = d.Data;
        _busyDrawings++;
        try
        {
            if (d.IsPicture)
            {
                d.Thickness = 0; // no lines to keep thin
                d.Group.Children = new Model3DCollection { PictureQuad(d) };
                UpdateDrawingVisibility();
                return;
            }
            var meshes = await Task.Run(() => PlanMesh.Build(data, hidden, width));
            if (version != d.Version || !_drawings.ContainsKey(d.Info.Id)) return;
            d.Thickness = width;
            d.Colors.Clear();
            var children = new Model3DCollection(meshes.Count);
            foreach (var (color, mesh) in meshes)
            {
                d.Colors.Add(color);
                var mat = PlanMesh.Material(color, d.Info.Opacity);
                children.Add(new GeometryModel3D(mesh, mat) { BackMaterial = mat });
            }
            d.Group.Children = children;
            UpdateDrawingVisibility();
        }
        finally { _busyDrawings--; }
    }

    /// <summary>A PDF page as a rectangle with its picture (what WPF draws; DirectX has its own, see DxPlanPicture).</summary>
    private static GeometryModel3D PictureQuad(LoadedDrawing d)
    {
        double w = d.Data.Width, h = d.Data.Height;
        var mesh = new MeshGeometry3D
        {
            Positions = { new Point3D(0, 0, 0), new Point3D(w, 0, 0), new Point3D(w, h, 0), new Point3D(0, h, 0) },
            TextureCoordinates = { new Point(0, 1), new Point(1, 1), new Point(1, 0), new Point(0, 0) },
            TriangleIndices = { 0, 1, 2, 0, 2, 3 },
        };
        var mat = PictureMaterial(d);
        return new GeometryModel3D(mesh, mat) { BackMaterial = mat };
    }

    private static Material PictureMaterial(LoadedDrawing d) =>
        new DiffuseMaterial(new ImageBrush(d.Pictures[Math.Min(1, d.Pictures.Count - 1)]) { Opacity = d.Info.Opacity });

    private static void ApplyMaterials(LoadedDrawing d)
    {
        if (d.IsPicture)
        {
            if (d.Group.Children.FirstOrDefault() is GeometryModel3D page) page.Material = page.BackMaterial = PictureMaterial(d);
            return;
        }
        for (int i = 0; i < d.Group.Children.Count && i < d.Colors.Count; i++)
            if (d.Group.Children[i] is GeometryModel3D gm)
            {
                var mat = PlanMesh.Material(d.Colors[i], d.Info.Opacity);
                gm.Material = mat;
                gm.BackMaterial = mat;
            }
    }

    /// <summary>Line width (in drawing units) that is about 1.5 pixels on screen at the current zoom.</summary>
    private double LineThickness(LoadedDrawing d)
    {
        var fallback = Math.Max(d.Data.Width, d.Data.Height) / 1500;
        if (Viewport.ActualWidth < 1 || d.Info.Scale <= 0) return fallback;
        var t = d.Info.Transform;
        var c = t.Apply((d.Data.MinX + d.Data.MaxX) / 2, (d.Data.MinY + d.Data.MaxY) / 2);
        var at = new Point3D(c.X, c.Y, ShownElevation(d));
        double metresPerPixel;
        switch (Viewport.Camera)
        {
            case OrthographicCamera o:
                metresPerPixel = o.Width / Viewport.ActualWidth;
                break;
            case PerspectiveCamera p:
                var dist = Math.Max((at - p.Position).Length, 0.1);
                metresPerPixel = 2 * dist * Math.Tan(p.FieldOfView * Math.PI / 360) / Viewport.ActualWidth;
                break;
            default:
                return fallback;
        }
        var units = 1.5 * metresPerPixel / d.Info.Scale;
        return double.IsFinite(units) && units > 0 ? units : fallback;
    }

    /// <summary>When zooming has stopped, rebuilds plans whose lines got clearly too thin or too thick.</summary>
    private void OnCameraChanged()
    {
        if (_drawings.Count == 0 || IsDirectX) return; // DirectX lines keep their width in pixels by themselves
        _penTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(300),
            System.Windows.Threading.DispatcherPriority.Background, (_, _) =>
            {
                _penTimer!.Stop();
                foreach (var d in _drawings.Values)
                {
                    if (d.Thickness <= 0) continue;
                    var ratio = LineThickness(d) / d.Thickness;
                    if (ratio < 0.6 || ratio > 1.7) _ = RebuildAsync(d);
                }
            }, Dispatcher);
        _penTimer.Stop();
        _penTimer.Start();
    }

    /// <summary>Places the plan from its 2D transform and height (no rebuild needed).</summary>
    private void PlacePlan(LoadedDrawing d)
    {
        var t = d.Info.Transform;
        double c = Math.Cos(t.Rotation) * t.Scale, sn = Math.Sin(t.Rotation) * t.Scale;
        var origin = t.Apply(d.Data.MinX, d.Data.MinY); // the meshes are relative to the plan's lower-left corner
        d.Group.Transform = new MatrixTransform3D(new Matrix3D(
            c, sn, 0, 0,
            -sn, c, 0, 0,
            0, 0, 1, 0,
            origin.X, origin.Y, ShownElevation(d), 1));
        UpdateDrawingVisibility();
    }

    /// <summary>The plan's outline in model coordinates.</summary>
    private Rect PlanBounds(LoadedDrawing d)
    {
        var t = d.Info.Transform;
        var data = d.Data;
        var pts = new[] { t.Apply(data.MinX, data.MinY), t.Apply(data.MaxX, data.MinY), t.Apply(data.MaxX, data.MaxY), t.Apply(data.MinX, data.MaxY) };
        double x0 = pts.Min(p => p.X), x1 = pts.Max(p => p.X), y0 = pts.Min(p => p.Y), y1 = pts.Max(p => p.Y);
        return new Rect(x0, y0, x1 - x0, y1 - y0);
    }

    private void PlaceAllQuads()
    {
        foreach (var d in _drawings.Values) PlacePlan(d);
        UpdateDrawingVisibility();
    }

    /// <summary>Shows visible drawings; in plan view only those of the shown level.</summary>
    private void UpdateDrawingVisibility()
    {
        var level = PlanLevel;
        foreach (var d in _drawings.Values)
        {
            bool show = d.Info.Visible && (level is null || SameFloor(d.Info.Level, level));
            bool shown = _drawingGroup.Children.Contains(d.Group);
            if (show && !shown) _drawingGroup.Children.Add(d.Group);
            else if (!show && shown) _drawingGroup.Children.Remove(d.Group);
        }
        DxSyncDrawings();
        SyncPlanDrawings();
    }

    // ---------- Two-point alignment ----------
    private void AlignStart_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDrawing is not { } d) return;
        if (!d.Info.Visible)
        {
            d.Info.Visible = true;
            Save(d, "Show plan");
            UpdateDrawingVisibility();
        }
        // From above it is easiest to click matching corners.
        if (ListName(d.Info.Level) is { } level && PlanLevelBox.Items.Contains(level))
        {
            PlanLevelBox.SelectedItem = level;
            PlanViewButton.IsChecked = true;
        }
        _alignStep = AlignStep.DrawingA;
        AlignBox.Visibility = Visibility.Visible;
        AlignButton.IsEnabled = false;
        UpdateAlignText();
    }

    private void AlignCancel_Click(object sender, RoutedEventArgs e) => CancelAlignment();

    private void CancelAlignment()
    {
        _alignStep = AlignStep.None;
        AlignBox.Visibility = Visibility.Collapsed;
        AlignButton.IsEnabled = true;
        MarkerRoot.Children.Clear();
        _cursor = null;
    }

    private void UpdateAlignText() => AlignText.Text = _alignStep switch
    {
        AlignStep.DrawingA => "1 / 4 – Click a point in the PLAN (e.g. a building corner).",
        AlignStep.ModelA => "2 / 4 – Click the same point in the MODEL.",
        AlignStep.DrawingB => "3 / 4 – Click a second point in the PLAN, far from the first.",
        AlignStep.ModelB => "4 / 4 – Click the same second point in the MODEL.",
        _ => "",
    };

    /// <summary>Handles a click during alignment. Returns true if the click was used.</summary>
    private bool DrawingMouseDown(MouseButtonEventArgs e)
    {
        if (_alignStep == AlignStep.None || SelectedDrawing is not { } d) return false;
        var p = e.GetPosition(Viewport.Viewport);
        var pick = PickAlignPoint(d, p);
        if (pick is not { } pt) return true;
        e.Handled = true; // do not start rotating the view

        bool onDrawing = _alignStep is AlignStep.DrawingA or AlignStep.DrawingB;
        AddMarker(pt.World, onDrawing ? Colors.OrangeRed : Colors.LimeGreen, pt.Radius);
        switch (_alignStep)
        {
            case AlignStep.DrawingA: _dA = pt.Plane; _alignStep = AlignStep.ModelA; break;
            case AlignStep.ModelA: _mA = pt.Plane; _alignStep = AlignStep.DrawingB; break;
            case AlignStep.DrawingB: _dB = pt.Plane; _alignStep = AlignStep.ModelB; break;
            case AlignStep.ModelB:
                _mB = pt.Plane;
                FinishAlignment(d);
                return true;
        }
        UpdateAlignText();
        return true;
    }

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (WalkMouseMove(e) || SectionMouseMove(e) || BoxMouseMove(e)) return;
        HoverMouseMove(e);
        if (_alignStep == AlignStep.None || SelectedDrawing is not { } d) return;
        var pick = PickAlignPoint(d, e.GetPosition(Viewport.Viewport));
        if (pick is not { } pt) return;
        if (_cursor is null)
        {
            _cursor = new SphereVisual3D { Fill = new SolidColorBrush(Color.FromArgb(0xC0, 0x2F, 0x80, 0xFF)), ThetaDiv = 12, PhiDiv = 8 };
            MarkerRoot.Children.Add(_cursor);
        }
        _cursor.Center = pt.World;
        _cursor.Radius = pt.Radius * 0.7;
    }

    /// <summary>
    /// The snapped point under the mouse: on the plan (in drawing units) for the plan steps,
    /// on the model (in model metres) for the model steps.
    /// </summary>
    private (Point3D World, (double X, double Y) Plane, double Radius)? PickAlignPoint(LoadedDrawing d, Point p)
    {
        bool onDrawing = _alignStep is AlignStep.DrawingA or AlignStep.DrawingB;
        var t = d.Info.Transform;
        var vp = Viewport.Viewport;

        if (onDrawing)
        {
            var z = ShownElevation(d);
            var hit = vp.UnProject(p, new Point3D(0, 0, z), new Vector3D(0, 0, 1));
            var near = vp.UnProject(new Point(p.X + SnapPixels, p.Y), new Point3D(0, 0, z), new Vector3D(0, 0, 1));
            if (hit is not { } w) return null;
            double radius = near is { } n ? (n - w).Length : 0.2;
            var local = t.Inverse(w.X, w.Y);
            var snapped = d.Snap.Nearest(local.X, local.Y, radius / t.Scale) ?? local;
            var back = t.Apply(snapped.X, snapped.Y);
            return (new Point3D(back.X, back.Y, z), snapped, radius / 2);
        }
        else
        {
            var model = ModelPointAt(p);
            Point3D w;
            if (model is { } m) w = m;
            else if (vp.UnProject(p, new Point3D(0, 0, ShownElevation(d)), new Vector3D(0, 0, 1)) is { } onPlane) w = onPlane;
            else return null;
            var near = vp.UnProject(new Point(p.X + SnapPixels, p.Y), w, new Vector3D(0, 0, 1));
            double radius = near is { } n ? (n - w).Length : 0.2;
            var snapped = SnapToModelVertex(p, w, radius) ?? w;
            return (snapped, (snapped.X, snapped.Y), radius / 2);
        }
    }

    /// <summary>The first visible model point under the mouse.</summary>
    private Point3D? ModelPointAt(Point p) => Pick(p)?.Point;

    /// <summary>The nearest corner of the hit element within the radius (so the click lands exactly on a corner).</summary>
    private Point3D? SnapToModelVertex(Point screen, Point3D hit, double radius)
    {
        var model = Pick(screen)?.Part;
        if (model?.Geometry is not MeshGeometry3D mesh) return null;
        Point3D? best = null;
        double bestD = radius * radius;
        foreach (var v in mesh.Positions)
        {
            // Compare in plan (x, y) – the plan is 2D
            double dx = v.X - hit.X, dy = v.Y - hit.Y, dd = dx * dx + dy * dy;
            if (dd <= bestD) { bestD = dd; best = v; }
        }
        return best;
    }

    private void AddMarker(Point3D at, Color color, double radius) =>
        MarkerRoot.Children.Add(new SphereVisual3D { Center = at, Radius = Math.Max(radius, 0.02), Fill = new SolidColorBrush(color), ThetaDiv = 16, PhiDiv = 10 });

    private void FinishAlignment(LoadedDrawing d)
    {
        try
        {
            var keepScale = KeepScaleBox.IsChecked == true && d.Data.MetersPerUnit > 0;
            var t = keepScale
                ? Similarity2D.FromTwoPointsFixedScale(d.Data.MetersPerUnit, _dA, _dB, _mA, _mB)
                : Similarity2D.FromTwoPoints(_dA, _dB, _mA, _mB);
            ApplyAlignment(d, t);
            var msg = $"Plan aligned: 1 unit = {t.Scale:0.######} m, rotated {t.Rotation * 180 / Math.PI:0.##}°.";
            if (d.Data.MetersPerUnit > 0 && Math.Abs(t.Scale / d.Data.MetersPerUnit - 1) > 0.05)
                msg += $" Note: the drawing says its units are {d.Data.UnitsName} – check that the points matched.";
            StatusText.Text = msg;
        }
        catch (ArgumentException ex)
        {
            Ui.Show(Owner, ex.Message, "Align", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        CancelAlignment();
    }

    /// <summary>Stores and applies a new placement of the plan (also used by tests).</summary>
    internal void ApplyAlignment(long drawingId, Similarity2D t)
    {
        if (_drawings.TryGetValue(drawingId, out var d)) ApplyAlignment(d, t);
    }

    private void ApplyAlignment(LoadedDrawing d, Similarity2D t)
    {
        d.Info.Transform = t;
        d.Info.Aligned = true;
        Save(d, "Align plan");
        PlacePlan(d);
        RefreshDrawingList(d.Info.Id);
    }

    // ---------- Plan view ----------
    private void FillPlanLevels(ModelSet model)
    {
        var levels = PlanLevels();
        var keep = PlanLevelBox.SelectedItem as string;
        PlanLevelBox.ItemsSource = levels;
        PlanLevelBox.SelectedIndex = levels.Count == 0 ? -1 : keep is not null && levels.Contains(keep) ? levels.IndexOf(keep) : 0;
        FillWalkLevels();
    }

    private void PlanView_Changed(object sender, RoutedEventArgs e)
    {
        bool plan = PlanViewButton.IsChecked == true;
        if (plan) SplitButton.IsChecked = false; // one plan at a time
        PlanBar.Visibility = plan ? Visibility.Visible : Visibility.Collapsed;
        WalkLevelBox.Visibility = plan ? Visibility.Collapsed : Visibility.Visible; // room for the plan's own level
        FitToolbar();
        PlanCutBox.Text = PlanCutHeight.ToString("0.00");
        Viewport.Orthographic = plan;
        Viewport.IsRotationEnabled = !plan;
        RequestClip();
        PlaceAllQuads();
        if (plan) LookFromAbove();
        else
        {
            Viewport.SetView(new Point3D(30, -40, 30), new Vector3D(-30, 40, -30), new Vector3D(0, 0, 1));
            Viewport.ZoomExtents(0);
        }
    }

    private void PlanLevel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (PlanViewButton.IsChecked != true) return;
        RequestClip();
        PlaceAllQuads();
        LookFromAbove();
    }

    /// <summary>Orthographic camera looking straight down on the current level.</summary>
    private void LookFromAbove()
    {
        var b = LevelBounds(PlanLevel);
        var level = PlanLevel;
        foreach (var d in _drawings.Values.Where(d => d.Info.Visible && SameFloor(d.Info.Level, level)))
            b.Union(PlanBounds(d));
        var center = new Point3D(b.X + b.Width / 2, b.Y + b.Height / 2, 0);
        double height = 200;
        Viewport.SetView(new Point3D(center.X, center.Y, height), new Vector3D(0, 0, -height), new Vector3D(0, 1, 0));
        if (Viewport.Camera is OrthographicCamera ortho)
            ortho.Width = Math.Max(b.Width, b.Height * Math.Max(Viewport.ActualWidth, 1) / Math.Max(Viewport.ActualHeight, 1)) * 1.1;
    }
}
