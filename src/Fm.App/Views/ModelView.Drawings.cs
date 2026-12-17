using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

/// <summary>DWG/DXF floor plans shown in the model view, aligned with the model like in Dalux.</summary>
public partial class ModelView
{
    private const double SnapPixels = 14;

    /// <summary>A drawing that has been read from its file and placed in the scene.</summary>
    private sealed class LoadedDrawing
    {
        public required DrawingInfo Info { get; set; }
        public required Drawing2D Data { get; init; }
        public required SnapIndex Snap { get; init; }
        public GeometryModel3D? Quad { get; set; }
        public DrawingBrush? Brush { get; set; }
        public List<(Color Color, Geometry Geometry)> Strokes { get; } = new();
        public double Thickness { get; set; } = 1;
    }

    private enum AlignStep { None, DrawingA, ModelA, DrawingB, ModelB }

    private readonly Dictionary<long, LoadedDrawing> _drawings = new();
    private readonly Model3DGroup _drawingGroup = new();
    private AlignStep _alignStep;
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
    internal bool IsDrawingShown(long id) => _drawings.TryGetValue(id, out var d) && d.Quad is not null && _drawingGroup.Children.Contains(d.Quad);

    private void InitDrawings()
    {
        DrawingRoot.Content = _drawingGroup;
        Viewport.CameraChanged += (_, _) => OnCameraChanged();
        Viewport.SizeChanged += (_, _) => OnCameraChanged();
    }

    private void ClearDrawingScene()
    {
        CancelAlignment();
        _drawingGroup.Children.Clear();
        _drawings.Clear();
        DrawingList.ItemsSource = null;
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
                var data = await Task.Run(() => DrawingReader.Read(path));
                AddLoaded(info, data);
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Drawing \"{info.Name}\" could not be read: {ex.Message}";
            }
        }
        RefreshDrawingList();
    }

    private LoadedDrawing AddLoaded(DrawingInfo info, Drawing2D data)
    {
        var cell = Math.Max(data.Width, data.Height) / 200;
        var d = new LoadedDrawing { Info = info, Data = data, Snap = new SnapIndex(data.Vertices(), cell > 0 ? cell : 1) };
        _drawings[info.Id] = d;
        RenderDrawing(d);
        return d;
    }

    private void RefreshDrawingList(long? select = null)
    {
        var keep = select ?? (DrawingList.SelectedItem as DrawingRow)?.Info.Id;
        var rows = _drawings.Values.Select(d => new DrawingRow(d.Info)).OrderBy(r => r.Level).ThenBy(r => r.Name).ToList();
        DrawingList.ItemsSource = rows;
        DrawingList.SelectedItem = rows.FirstOrDefault(r => r.Info.Id == keep) ?? rows.FirstOrDefault();
        NoDrawingsText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateDrawingDetails();
    }

    private void Save(LoadedDrawing d) => _vm?.Db?.SaveDrawing(d.Info);

    // ---------- Panel ----------
    private void Drawings_Click(object sender, RoutedEventArgs e)
    {
        DrawingsPanel.Visibility = DrawingsPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (DrawingsPanel.Visibility == Visibility.Visible) RefreshDrawingList();
    }

    private void CloseDrawings_Click(object sender, RoutedEventArgs e)
    {
        CancelAlignment();
        DrawingsPanel.Visibility = Visibility.Collapsed;
    }

    private async void AddDrawing_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.Db is null) return;
        if (_model is null)
        {
            Ui.Show(Owner, "Load the IFC model first, so the plan can be placed on it.", "Drawings", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new OpenFileDialog { Filter = "CAD drawings (*.dwg;*.dxf)|*.dwg;*.dxf", Title = "Choose a floor plan" };
        if (dlg.ShowDialog(Owner) != true) return;
        await AddDrawingAsync(dlg.FileName, PlanLevel ?? (_focused is { } f ? _model.Find(f)?.Storey : null));
    }

    /// <summary>Copies a DWG/DXF into the project, reads it and places it roughly on the model.</summary>
    internal async Task<DrawingInfo?> AddDrawingAsync(string file, string? level)
    {
        if (_vm?.Db is null) return null;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var target = _vm.CopyIntoProject(file, "Drawings");
            var data = await Task.Run(() => DrawingReader.Read(target));
            if (data.IsEmpty)
            {
                Ui.Show(Owner, "No lines were found in the model space of this drawing.", "Drawings", MessageBoxButton.OK, MessageBoxImage.Information);
                return null;
            }
            level ??= _model?.Tree.FirstOrDefault()?.Name;
            var info = new DrawingInfo
            {
                Path = Path.GetRelativePath(_vm.Db.ProjectFolder, target),
                Level = level,
                Elevation = LevelElevation(level) + 0.02,
                HiddenLayerSet = data.Layers.Where(l => !l.IsOn).Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase),
            };
            info.Transform = RoughPlacement(data, level);
            _vm.Db.SaveDrawing(info);
            AddLoaded(info, data);
            DrawingsPanel.Visibility = Visibility.Visible;
            RefreshDrawingList(info.Id);
            StatusText.Text = $"Plan \"{info.Name}\" added ({data.Lines.Count} lines, {data.Layers.Count} layers). Align it with 2 points.";
            return info;
        }
        catch (Exception ex)
        {
            Ui.Show(Owner, "The drawing could not be read:\n" + ex.Message, "Drawings", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        finally { Mouse.OverrideCursor = null; }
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
        LayersPanel.Visibility = d is null ? Visibility.Collapsed : Visibility.Visible;
        if (d is null) return;

        _updatingDrawingUi = true;
        try
        {
            DrawingLevelBox.ItemsSource = _model?.Tree.Select(s => s.Name).ToList() ?? new List<string>();
            DrawingLevelBox.SelectedItem = d.Info.Level;
            DrawingElevationBox.Text = d.Info.Elevation.ToString("0.###");
            DrawingOpacity.Value = d.Info.Opacity;
            KeepScaleBox.IsEnabled = d.Data.MetersPerUnit > 0;
            var units = d.Data.MetersPerUnit > 0 ? $"Drawing units: {d.Data.UnitsName}. " : "The drawing has no units. ";
            DrawingScaleText.Text = units + $"1 unit = {d.Info.Scale:0.######} m, rotation {d.Info.Rotation * 180 / Math.PI:0.##}°"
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
        d.Info.Visible = !d.Info.Visible;
        Save(d);
        UpdateDrawingVisibility();
        RefreshDrawingList(d.Info.Id);
    }

    private void DrawingLevel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingDrawingUi || SelectedDrawing is not { } d || DrawingLevelBox.SelectedItem is not string level) return;
        d.Info.Level = level;
        d.Info.Elevation = LevelElevation(level) + 0.02;
        Save(d);
        PlaceQuad(d);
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
            Save(d);
            PlaceQuad(d);
        }
        else DrawingElevationBox.Text = d.Info.Elevation.ToString("0.###");
    }

    private void DrawingOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingDrawingUi || SelectedDrawing is not { } d) return;
        d.Info.Opacity = e.NewValue;
        if (d.Brush is not null) d.Brush.Opacity = e.NewValue;
        Save(d);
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
        Save(d);
        RenderDrawing(d);
        UpdateDrawingDetails();
    }

    private void FitDrawing_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDrawing is not { } d) return;
        d.Info.Transform = RoughPlacement(d.Data, d.Info.Level);
        d.Info.Aligned = false;
        Save(d);
        PlaceQuad(d);
        RefreshDrawingList(d.Info.Id);
    }

    private void RemoveDrawing_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDrawing is not { } d) return;
        if (Ui.Show(Owner, $"Remove the plan \"{d.Info.Name}\" from the project?", "Drawings", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _vm?.Db?.DeleteDrawing(d.Info.Id);
        if (d.Quad is not null) _drawingGroup.Children.Remove(d.Quad);
        _drawings.Remove(d.Info.Id);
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
    /// Height the plan is drawn at. In plan view it lies just above the level's elements, so it is seen over the
    /// model (as in Dalux) and not hidden by the walls; in 3D it lies on the floor of its level.
    /// </summary>
    private double ShownElevation(LoadedDrawing d)
    {
        if (PlanLevel is not { } level || d.Info.Level != level) return d.Info.Elevation;
        var top = double.NegativeInfinity;
        foreach (var (label, parts) in _parts)
            if (_model?.Elements.TryGetValue(label, out var el) == true && el.Storey == level)
                foreach (var (m, _) in parts) top = Math.Max(top, m.Bounds.Z + m.Bounds.SizeZ);
        return double.IsInfinity(top) ? d.Info.Elevation : Math.Max(top, d.Info.Elevation) + 0.05;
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
        if (scale <= 0)
        {
            // No units: choose the common unit that makes the plan about as big as the model.
            var raw = Math.Max(target.Width, target.Height) / Math.Max(Math.Max(data.Width, data.Height), 1e-9);
            scale = new[] { 0.001, 0.01, 0.1, 1.0, 0.0254, 0.3048 }.MinBy(u => Math.Abs(Math.Log(u / raw)));
        }
        double cx = (data.MinX + data.MaxX) / 2, cy = (data.MinY + data.MaxY) / 2;
        return new Similarity2D(scale, 0, target.X + target.Width / 2 - cx * scale, target.Y + target.Height / 2 - cy * scale);
    }

    // ---------- Rendering ----------
    private static Color Visible(byte r, byte g, byte b)
    {
        // White / very light lines (AutoCAD colour 7) are drawn dark on the light background.
        var lum = (0.299 * r + 0.587 * g + 0.114 * b) / 255;
        return lum > 0.8 ? Color.FromRgb(0x30, 0x30, 0x30) : Color.FromRgb(r, g, b);
    }

    /// <summary>Builds the lines of the visible layers (one geometry per colour) and draws the plan.</summary>
    private void RenderDrawing(LoadedDrawing d)
    {
        var data = d.Data;
        var hidden = d.Info.HiddenLayerSet;
        d.Strokes.Clear();
        foreach (var lines in data.Lines.Where(l => !hidden.Contains(data.Layers[l.Layer].Name)).GroupBy(l => (l.R, l.G, l.B)))
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                foreach (var line in lines)
                {
                    var p = line.Points;
                    ctx.BeginFigure(new Point(p[0] - data.MinX, data.MaxY - p[1]), false, false);
                    for (int i = 2; i < p.Length; i += 2)
                        ctx.LineTo(new Point(p[i] - data.MinX, data.MaxY - p[i + 1]), true, false);
                }
            }
            geo.Freeze();
            d.Strokes.Add((Visible(lines.Key.R, lines.Key.G, lines.Key.B), geo));
        }
        ApplyPens(d, LineThickness(d));
    }

    /// <summary>
    /// Puts the plan on its quad as a vector brush with lines of the given width (in drawing units).
    /// WPF rasterises the brush at the size the plan has on screen, so it stays sharp at any zoom.
    /// </summary>
    private void ApplyPens(LoadedDrawing d, double thickness)
    {
        var data = d.Data;
        double w = Math.Max(data.Width, 1e-9), h = Math.Max(data.Height, 1e-9);
        var group = new DrawingGroup();
        // A transparent frame keeps the brush the size of the whole drawing even when layers are hidden.
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, w, h))));
        foreach (var (color, geo) in d.Strokes)
        {
            var pen = new Pen(new SolidColorBrush(color), thickness)
            { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            pen.Freeze();
            group.Children.Add(new GeometryDrawing(null, pen, geo));
        }
        group.Freeze();
        d.Thickness = thickness;

        d.Brush = new DrawingBrush(group)
        {
            Opacity = d.Info.Opacity,
            Stretch = Stretch.Fill,
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, w, h),
        };
        RenderOptions.SetCachingHint(d.Brush, CachingHint.Cache);
        RenderOptions.SetCacheInvalidationThresholdMinimum(d.Brush, 0.5);
        RenderOptions.SetCacheInvalidationThresholdMaximum(d.Brush, 2.0);
        var mat = new DiffuseMaterial(d.Brush);
        if (d.Quad is null)
        {
            d.Quad = new GeometryModel3D { Material = mat, BackMaterial = mat };
            _drawingGroup.Children.Add(d.Quad);
            PlaceQuad(d);
        }
        else
        {
            d.Quad.Material = mat;
            d.Quad.BackMaterial = mat;
        }
    }

    /// <summary>Line width (in drawing units) that is about 1.3 pixels on screen at the current zoom.</summary>
    private double LineThickness(LoadedDrawing d)
    {
        var fallback = Math.Max(d.Data.Width, d.Data.Height) / 1000;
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
        var units = 1.3 * metresPerPixel / d.Info.Scale;
        return double.IsFinite(units) && units > 0 ? units : fallback;
    }

    /// <summary>After zooming, redraws plans whose lines got too thin or too thick.</summary>
    private void OnCameraChanged()
    {
        _penTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(150),
            System.Windows.Threading.DispatcherPriority.Background, (_, _) =>
            {
                _penTimer!.Stop();
                foreach (var d in _drawings.Values)
                {
                    var want = LineThickness(d);
                    var ratio = want / d.Thickness;
                    if (ratio < 0.75 || ratio > 1.33) ApplyPens(d, want);
                }
            }, Dispatcher);
        _penTimer.Stop();
        _penTimer.Start();
    }

    /// <summary>Positions the drawing's quad from its transform and height.</summary>
    private void PlaceQuad(LoadedDrawing d)
    {
        if (d.Quad is null) return;
        var data = d.Data;
        var t = d.Info.Transform;
        var z = ShownElevation(d);
        Point3D P(double x, double y) { var m = t.Apply(x, y); return new Point3D(m.X, m.Y, z); }
        d.Quad.Geometry = new MeshGeometry3D
        {
            Positions = new Point3DCollection { P(data.MinX, data.MinY), P(data.MaxX, data.MinY), P(data.MaxX, data.MaxY), P(data.MinX, data.MaxY) },
            TextureCoordinates = new PointCollection { new(0, 1), new(1, 1), new(1, 0), new(0, 0) },
            TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 },
            Normals = new Vector3DCollection { new(0, 0, 1), new(0, 0, 1), new(0, 0, 1), new(0, 0, 1) },
        };
        UpdateDrawingVisibility();
    }

    private void PlaceAllQuads()
    {
        foreach (var d in _drawings.Values) PlaceQuad(d);
        UpdateDrawingVisibility();
    }

    /// <summary>Shows visible drawings; in plan view only those of the shown level.</summary>
    private void UpdateDrawingVisibility()
    {
        var level = PlanLevel;
        foreach (var d in _drawings.Values)
        {
            if (d.Quad is null) continue;
            bool show = d.Info.Visible && (level is null || d.Info.Level == level);
            bool shown = _drawingGroup.Children.Contains(d.Quad);
            if (show && !shown) _drawingGroup.Children.Add(d.Quad);
            else if (!show && shown) _drawingGroup.Children.Remove(d.Quad);
        }
    }

    // ---------- Two-point alignment ----------
    private void AlignStart_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDrawing is not { } d) return;
        if (!d.Info.Visible)
        {
            d.Info.Visible = true;
            Save(d);
            UpdateDrawingVisibility();
        }
        // From above it is easiest to click matching corners.
        if (d.Info.Level is { } level && PlanLevelBox.Items.Contains(level))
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
    private Point3D? ModelPointAt(Point p)
    {
        Point3D? found = null;
        VisualTreeHelper.HitTest(Viewport.Viewport, null, r =>
        {
            if (r is RayMeshGeometry3DHitTestResult rm && rm.ModelHit is GeometryModel3D gm && _labelByModel.ContainsKey(gm)
                && !ReferenceEquals(gm.Material, HiddenMaterial))
            {
                found = rm.PointHit;
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(p));
        return found;
    }

    /// <summary>The nearest corner of the hit element within the radius (so the click lands exactly on a corner).</summary>
    private Point3D? SnapToModelVertex(Point screen, Point3D hit, double radius)
    {
        GeometryModel3D? model = null;
        VisualTreeHelper.HitTest(Viewport.Viewport, null, r =>
        {
            if (r is RayMeshGeometry3DHitTestResult rm && rm.ModelHit is GeometryModel3D gm && _labelByModel.ContainsKey(gm)
                && !ReferenceEquals(gm.Material, HiddenMaterial))
            {
                model = gm;
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(screen));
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
        Save(d);
        PlaceQuad(d);
        RefreshDrawingList(d.Info.Id);
    }

    // ---------- Plan view ----------
    private void FillPlanLevels(IfcModel model)
    {
        PlanLevelBox.ItemsSource = model.Tree.Select(s => s.Name).ToList();
        PlanLevelBox.SelectedIndex = model.Tree.Count > 0 ? 0 : -1;
    }

    private void PlanView_Changed(object sender, RoutedEventArgs e)
    {
        bool plan = PlanViewButton.IsChecked == true;
        PlanLevelBox.Visibility = plan ? Visibility.Visible : Visibility.Collapsed;
        Viewport.Orthographic = plan;
        Viewport.IsRotationEnabled = !plan;
        Recolor();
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
        Recolor();
        PlaceAllQuads();
        LookFromAbove();
    }

    /// <summary>Orthographic camera looking straight down on the current level.</summary>
    private void LookFromAbove()
    {
        var b = LevelBounds(PlanLevel);
        var level = PlanLevel;
        foreach (var d in _drawings.Values.Where(d => d.Info.Visible && d.Info.Level == level && d.Quad is not null))
        {
            var qb = d.Quad!.Bounds;
            b.Union(new Rect(qb.X, qb.Y, qb.SizeX, qb.SizeY));
        }
        var center = new Point3D(b.X + b.Width / 2, b.Y + b.Height / 2, 0);
        double height = 200;
        Viewport.SetView(new Point3D(center.X, center.Y, height), new Vector3D(0, 0, -height), new Vector3D(0, 1, 0));
        if (Viewport.Camera is OrthographicCamera ortho)
            ortho.Width = Math.Max(b.Width, b.Height * Math.Max(Viewport.ActualWidth, 1) / Math.Max(Viewport.ActualHeight, 1)) * 1.1;
    }
}
