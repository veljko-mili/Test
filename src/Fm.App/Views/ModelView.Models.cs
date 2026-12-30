using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Fm.Core;
using Fm.Ifc;
using Microsoft.Win32;

namespace Fm.App.Views;

/// <summary>The Models tab: what is loaded, update to a new export with a change report, earlier versions.</summary>
public partial class ModelView
{
    private IReadOnlyList<PropertyGroup> _shownGroups = Array.Empty<PropertyGroup>();

    /// <summary>A row of a model's earlier versions.</summary>
    public sealed record VersionRow(ModelVersion Version, string Title, string Date, string Sub);

    /// <summary>A model's card in the Models tab.</summary>
    public sealed class ModelRow
    {
        public required ModelInfo Info { get; init; }
        public LoadedFile? File { get; init; }
        public string Name => Info.Name;
        public bool Visible => Info.Visible;
        public string FileText { get; init; } = "";
        public string InfoText { get; init; } = "";
        /// <summary>Everything else that is known about the file (tooltip).</summary>
        public string DetailsText { get; init; } = "";
        /// <summary>Which model gives the levels (only with several models).</summary>
        public string LevelsText { get; init; } = "";
        /// <summary>The card with its buttons and earlier versions; a click opens another one.</summary>
        public bool IsOpen { get; init; }
        public Visibility RevitWarning { get; init; } = Visibility.Collapsed;
        public string SkippedText { get; init; } = "";
        public IReadOnlyList<ElementInfo> Skipped { get; init; } = Array.Empty<ElementInfo>();
        public Visibility SkippedVisibility { get; init; } = Visibility.Collapsed;
        public IReadOnlyList<VersionRow> Versions { get; init; } = Array.Empty<VersionRow>();
        public Visibility VersionsVisibility => Versions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // For tests
    /// <summary>The summary of the first model.</summary>
    internal ModelSummary? Summary => _files.FirstOrDefault()?.Summary;
    internal IReadOnlyList<ElementInfo> SkippedElements => _files.SelectMany(SkippedElementsOf).ToList();
    internal ModelChanges? LastChanges { get; private set; }
    internal IReadOnlyList<ModelRow> ModelRows => ModelCards.ItemsSource as IReadOnlyList<ModelRow> ?? Array.Empty<ModelRow>();

    internal static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";

    private void Models_Click(object sender, RoutedEventArgs e)
    {
        RightTabs.SelectedItem = ModelsTab;
        RefreshModelPanel();
    }

    private async Task SummarizeModelsAsync(ModelSet model)
    {
        foreach (var f in _files.ToList())
        {
            if (f.Summary is not null) continue;
            ModelSummary? s;
            try { s = await Task.Run(() => ModelSummary.Of(f.Model)); }
            catch (Exception) { s = null; }
            if (!ReferenceEquals(model, _model)) return;
            f.Summary = s;
        }
        RefreshModelPanel();
        ShowSelection();
    }

    /// <summary>The summary of the model an element is in.</summary>
    private ModelSummary? SummaryOf(int label) =>
        _files.FirstOrDefault(f => f.Index == ModelSet.IndexOf(label))?.Summary;

    private static List<ElementInfo> SkippedElementsOf(LoadedFile file)
    {
        if (file.Geometry is null) return new();
        var list = new List<ElementInfo>();
        var seen = new HashSet<int>();
        foreach (var label in file.Geometry.SkippedShapeLabels)
        {
            IReadOnlyList<ElementInfo> users;
            try { users = file.Model.ElementsUsingShape(label); }
            catch (Exception) { continue; }
            foreach (var el in users)
                if (seen.Add(el.Label)) list.Add(el);
        }
        return list;
    }

    /// <summary>Fills the Models tab from the project's models and the loaded files.</summary>
    internal void RefreshModelPanel()
    {
        var models = _vm?.Models ?? new();
        NoModelPanel.Visibility = models.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SeveralModelsNote.Visibility = models.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        NoRevitNote.Visibility = Focused is { } fe && SummaryOf(fe.Label) is { HasRevitParameters: false } ? Visibility.Visible : Visibility.Collapsed;
        if (_vm is null || models.Count == 0)
        {
            ModelCards.ItemsSource = null;
            return;
        }
        bool loading = _loadCts is { IsCancellationRequested: false } && Progress.Visibility == Visibility.Visible;
        if (models.All(m => m.Id != _openModel)) _openModel = models[0].Id;
        ModelCards.ItemsSource = models.Select(info =>
        {
            var loaded = _files.FirstOrDefault(f => f.Info.Id == info.Id);
            var path = _vm.ProjectPath(info.Path);
            var file = path is not null ? new FileInfo(path) : null;
            var lines = new List<string>();
            var details = new List<string>();
            if (file is { Exists: true }) details.Add($"{file.Name} · {FileSize(file.Length)}");
            if (loaded is null) lines.Add(loading ? "Loading…"
                : _failed.TryGetValue(info.Id, out var why) ? "The file could not be read: " + why
                : file is { Exists: true } ? "Not loaded." : "Not loaded: the file is missing.");
            else if (loaded.Summary is { } s)
            {
                details.Add($"{s.Schema.ToUpperInvariant()} · {(string.IsNullOrWhiteSpace(s.Application) ? "unknown application" : s.Application)}");
                details.Add(Plural(s.Levels, "level"));
                lines.Add($"{Plural(s.Elements, "element")} · version {info.Version}");
            }
            else lines.Add($"{Plural(loaded.Model.Elements.Count, "element")} · version {info.Version}");
            if (loaded is { GeometryError: not null } || loaded?.Geometry is { Meshes.Count: 0 }) lines.Add("3D not available: " + (loaded.GeometryError ?? "no 3D geometry"));
            details.Add($"Added {Look.Date(info.AddedAt)} · updated {Look.When(info.UpdatedAt, DateTime.Now)}");

            var skipped = loaded is null ? new List<ElementInfo>() : SkippedElementsOf(loaded);
            int shapes = loaded?.Geometry?.SkippedShapes ?? 0;
            var versions = _vm.ModelVersions(info);
            return new ModelRow
            {
                Info = info,
                File = loaded,
                FileText = file is { Exists: true }
                    ? ViewModels.MainViewModel.ExportName(file.Name)
                    : $"{info.Path} · the file is missing",
                InfoText = string.Join("\n", lines),
                DetailsText = string.Join("\n", details),
                IsOpen = info.Id == _openModel,
                LevelsText = _files.Count > 1 && loaded is not null && loaded.Index == LevelSource ? "Its levels are used" : "",
                RevitWarning = loaded?.Summary is { HasRevitParameters: false } ? Visibility.Visible : Visibility.Collapsed,
                SkippedVisibility = shapes > 0 ? Visibility.Visible : Visibility.Collapsed,
                SkippedText = shapes == 0 ? "" :
                    $"3D: {Plural(shapes, "shape")} could not be built" + (skipped.Count > 0 ? $"; {(skipped.Count == 1 ? "this element is" : "these elements are")} incomplete:" : "."),
                Skipped = skipped,
                Versions = versions.Select(v => new VersionRow(v,
                    $"Version {v.Number}", Look.Date(v.LoadedAt),
                    $"Loaded {Look.When(v.LoadedAt, DateTime.Now)} · replaced {Look.When(v.ReplacedAt, DateTime.Now)} · {Path.GetFileName(v.Path)}" + (File.Exists(_vm.ProjectPath(v.Path)) ? "" : " · missing"))).ToList(),
            };
        }).ToList();
    }

    private static string FileSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes / 1024.0 / 1024.0:0.0} MB",
    };

    private void SkippedElement_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkContentElement { Tag: ElementInfo el }) return;
        SelectOnly(el.Label);
        ZoomTo(new[] { el.Label });
    }

    private void OpenGeometryLog_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkContentElement { Tag: ModelRow { File: { } f } }) return;
        var log = f.Path + ".3d-log.txt";
        if (!File.Exists(log)) return;
        try { Process.Start(new ProcessStartInfo(log) { UseShellExecute = true }); }
        catch (Exception ex) { Ui.Show(Owner, ex.Message, "3D log", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    /// <summary>Saves a picture of the model for the project card on the start screen.</summary>
    internal void SaveThumbnail()
    {
        if (_vm?.Db is not { } db || _model is null || Viewport.ActualWidth < 50 || Viewport.ActualHeight < 50) return;
        if (_walking || Viewport.Camera is not PerspectiveCamera cam) return; // the next time
        if (cam.HasAnimatedProperties)
        {
            // The view is on its way to somewhere (an order that is shown): when it has arrived
            var wait = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            wait.Tick += (_, _) => { wait.Stop(); SaveThumbnail(); };
            wait.Start();
            return;
        }
        // The whole model from its corner, wherever you look now; your view comes back afterwards
        var before = (cam.Position, cam.LookDirection, cam.UpDirection, cam.FieldOfView);
        var picture = PictureBox();
        try
        {
            if (!picture.IsEmpty)
            {
                var look = new Vector3D(-1, 1.35, -0.85);
                look.Normalize();
                cam.FieldOfView = 40;
                var half = Math.Atan(Math.Tan(20 * Math.PI / 180) * Math.Min(1, Viewport.ActualHeight / Viewport.ActualWidth));
                var radius = new Vector3D(picture.SizeX, picture.SizeY, picture.SizeZ).Length / 2;
                var distance = radius / Math.Sin(half) * 1.02 + 0.5;
                cam.Position = Center(picture) - look * distance;
                cam.LookDirection = look * distance;
                cam.UpDirection = new Vector3D(0, 0, 1);
                CullNow();
                UpdateLayout();
            }
            // The window is rendered (as the screen shows it) and the 3D view is cut out of it.
            if (Window.GetWindow(this)?.Content is not FrameworkElement top) return;
            var area = Viewport.TransformToAncestor(top).TransformBounds(ThumbnailArea());
            var full = new System.Windows.Media.Imaging.RenderTargetBitmap((int)top.ActualWidth, (int)top.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            // Only the model: without the grid lines and everything that lies over the view
            var over = new FrameworkElement[] { Cube, HintText, SectionOverlay, StatsPanel, WalkBanner, SelectOverlay, Pins3D };
            var opacity = over.Select(x => x.Opacity).ToList();
            bool grids = _root.Children.Remove(_grids);
            if (grids) SyncDisplayLayers();
            foreach (var x in over) x.Opacity = 0;
            ShowDirectXSnapshot(true);
            try { full.Render(top); }
            finally
            {
                ShowDirectXSnapshot(false);
                for (int i = 0; i < over.Length; i++) over[i].Opacity = opacity[i];
                if (grids)
                {
                    _root.Children.Add(_grids);
                    SyncDisplayLayers();
                }
            }
            var crop = new Int32Rect((int)Math.Max(0, area.X), (int)Math.Max(0, area.Y),
                (int)Math.Min(area.Width, top.ActualWidth - Math.Max(0, area.X)), (int)Math.Min(area.Height, top.ActualHeight - Math.Max(0, area.Y)));
            if (crop.Width < 50 || crop.Height < 50) return;
            var rtb = new System.Windows.Media.Imaging.TransformedBitmap(
                new System.Windows.Media.Imaging.CroppedBitmap(full, crop), new ScaleTransform(Math.Min(1, 720.0 / crop.Width), Math.Min(1, 720.0 / crop.Width)));
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            var file = ProjectCardThumbnail(db.FilePath);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var fs = File.Create(file);
            enc.Save(fs);
        }
        catch (Exception) { /* only a picture */ }
        finally
        {
            (cam.Position, cam.LookDirection, cam.UpDirection, cam.FieldOfView) = before;
            CullNow();
        }
    }

    /// <summary>The box of the building for the picture: without grid lines, and without a few things far away from it.</summary>
    private Rect3D PictureBox()
    {
        var boxes = _chunks.Where(c => !c.Bounds.IsEmpty && _displayLayers.All(l => !ReferenceEquals(l.Key, _grids) || !ReferenceEquals(l.Value, c.Layer))).Select(c => c.Bounds).ToList();
        if (boxes.Count == 0) return _modelBox;
        double Low(Func<Rect3D, double> of) { var v = boxes.Select(of).OrderBy(x => x).ToList(); return v[v.Count / 100]; }
        double High(Func<Rect3D, double> of) { var v = boxes.Select(of).OrderByDescending(x => x).ToList(); return v[v.Count / 100]; }
        double x0 = Low(b => b.X), y0 = Low(b => b.Y), z0 = Low(b => b.Z);
        double x1 = High(b => b.X + b.SizeX), y1 = High(b => b.Y + b.SizeY), z1 = High(b => b.Z + b.SizeZ);
        if (x1 <= x0 || y1 <= y0 || z1 <= z0) return _modelBox;
        // What is only a little further out belongs to the building (the top of a tower)
        double mx = (x1 - x0) * 0.3, my = (y1 - y0) * 0.3, mz = (z1 - z0) * 0.6;
        var near = new Rect3D(x0 - mx, y0 - my, z0 - mz, x1 - x0 + 2 * mx, y1 - y0 + 2 * my, z1 - z0 + 2 * mz);
        near.Intersect(_modelBox);
        return near.IsEmpty ? _modelBox : near;
    }

    /// <summary>The part of the 3D view around the model, as wide as a project card picture.</summary>
    private Rect ThumbnailArea()
    {
        var view = new Rect(0, 0, Viewport.ActualWidth, Viewport.ActualHeight);
        var box = PictureBox();
        if (box.IsEmpty) return view;
        var r = Rect.Empty;
        foreach (var x in new[] { box.X, box.X + box.SizeX })
        foreach (var y in new[] { box.Y, box.Y + box.SizeY })
        foreach (var z in new[] { box.Z, box.Z + box.SizeZ })
        {
            var p = HelixToolkit.Wpf.Viewport3DHelper.Point3DtoPoint2D(Viewport.Viewport, new System.Windows.Media.Media3D.Point3D(x, y, z));
            if (!double.IsNaN(p.X) && !double.IsNaN(p.Y)) r.Union(p);
        }
        r.Intersect(view);
        if (r.IsEmpty || r.Width < 10 || r.Height < 10) return view;
        r.Inflate(r.Width * 0.06, r.Height * 0.06);
        const double aspect = 328.0 / 178.0; // the picture on a card
        if (r.Width / r.Height < aspect) r.Inflate((r.Height * aspect - r.Width) / 2, 0);
        else r.Inflate(0, (r.Width / aspect - r.Height) / 2);
        // Keep it inside the view (moving it in, then cutting what is still outside)
        if (r.Width > view.Width) { r.X = 0; r.Width = view.Width; }
        if (r.Height > view.Height) { r.Y = 0; r.Height = view.Height; }
        r.X = Math.Clamp(r.X, 0, view.Width - r.Width);
        r.Y = Math.Clamp(r.Y, 0, view.Height - r.Height);
        return r;
    }

    private static string ProjectCardThumbnail(string projectFile) => ViewModels.ProjectCard.ThumbnailPath(projectFile);

    // ---------- Show / hide, reload, remove ----------

    private void SetModelVisible(bool visible)
    {
        SceneRoot.Content = visible && !IsDirectX ? _display : null;
        DxSetModelVisible(visible);
    }

    /// <summary>Shows or hides one of the models (remembered in the project).</summary>
    internal void SetModelVisible(ModelInfo info, bool visible)
    {
        _vm?.SetModelVisible(info, visible);
        if (_files.FirstOrDefault(f => f.Info.Id == info.Id) is { } f)
        {
            if (visible) _hiddenModels.Remove(f.Index);
            else
            {
                _hiddenModels.Add(f.Index);
                // What cannot be seen is not selected
                if (_selection.RemoveWhere(l => ModelSet.IndexOf(l) == f.Index) > 0)
                {
                    if (_focused is { } fl && !_selection.Contains(fl)) _focused = _selection.Count > 0 ? _selection.Last() : null;
                    SelectionChanged();
                }
            }
            Recolor();
            RefreshEdges();
        }
        RefreshModelPanel();
    }

    /// <summary>The model whose card shows the buttons and earlier versions.</summary>
    private long _openModel;

    private void ModelCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ModelRow { IsOpen: false } row }) return;
        _openModel = row.Info.Id;
        RefreshModelPanel();
    }

    private void UseLevels_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ModelRow row }) UseLevelsOf(row.Info);
    }

    private void CardMore_Click(object sender, RoutedEventArgs e) => Look.OpenMenu(sender);

    private void ModelVisible_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { Tag: ModelRow row } box) SetModelVisible(row.Info, box.IsChecked == true);
    }

    private async void ReloadModel_Click(object sender, RoutedEventArgs e) => await ReloadModelAsync();

    private async void RemoveModel_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is not FrameworkElement { Tag: ModelRow row }) return;
        var m = row.Info;
        if (Ui.Show(Owner, $"Remove the model \"{m.Name}\" from the project?\n\nWork orders keep their element links, and the files stay in the project's Models folder.",
                "Remove model", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await RemoveModelAsync(m);
    }

    internal async Task RemoveModelAsync(ModelInfo m)
    {
        if (_vm is null) return;
        _loadCts?.Cancel();
        _vm.RemoveModel(m);
        if (_vm.Models.Count == 0) Clear();
        await EnsureLoadedAsync();
        StatusText.Text = $"The model \"{m.Name}\" was removed from the project." + (_model is null ? "" : " " + StatusText.Text);
        RefreshModelPanel();
    }

    // ---------- Versions ----------

    private async void RestoreVersion_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is not FrameworkElement { Tag: ModelVersion v }) return;
        if (Ui.Show(Owner, $"Go back to version {v.Number}, loaded {Look.When(v.LoadedAt, DateTime.Now)}?\n\nThe current file is kept as a version, so you can come back to it.",
                "Restore version", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { _vm.RestoreModelVersion(v); }
        catch (Exception ex)
        {
            Ui.Show(Owner, ex.Message, "Restore version", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        await EnsureLoadedAsync();
    }

    // ---------- Update ----------

    private async void UpdateModel_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is not FrameworkElement { Tag: ModelRow row }) return;
        var dlg = new OpenFileDialog { Filter = "IFC model (*.ifc)|*.ifc", Title = $"Choose the new IFC export of \"{row.Name}\"" };
        if (dlg.ShowDialog(Owner) != true) return;
        await UpdateModelAsync(row.Info, dlg.FileName, confirm: true);
    }

    internal Task<bool> UpdateModelAsync(string file, bool confirm) =>
        _vm?.CurrentModel is { } m ? UpdateModelAsync(m, file, confirm) : Task.FromResult(false);

    /// <summary>
    /// Compares a new export with the loaded model, shows what changed and (when accepted) makes it the project model.
    /// </summary>
    /// <summary>Compares a new export with the loaded model (null changes when the model is not loaded).</summary>
    private async Task<(ModelChanges? Changes, string? Error)> CompareWithLoadedAsync(ModelInfo info, string file)
    {
        var set = _model;
        var oldModel = _files.FirstOrDefault(f => f.Info.Id == info.Id)?.Model;
        Mouse.OverrideCursor = Cursors.AppStarting;
        var status = StatusText.Text;
        try
        {
            if (oldModel is null) return (null, null);
            StatusText.Text = $"Comparing {Path.GetFileName(file)} with the current model…";
            var oldIndex = await EnsureIndexAsync();
            if (oldIndex is null || !ReferenceEquals(set, _model)) return (null, null);
            var changes = await Task.Run(() =>
            {
                // Opened at the same position as the old one, so the parameter indexes use the same labels
                using var newModel = IfcModel.Open(file, null, oldModel.LabelOffset);
                var newIndex = ParameterIndex.Build(newModel);
                return ModelChanges.Compare(oldModel, oldIndex, newModel, newIndex);
            });
            LastChanges = changes;
            return (changes, null);
        }
        catch (Exception ex) { return (null, ex.Message); }
        finally
        {
            Mouse.OverrideCursor = null;
            StatusText.Text = status;
        }
    }

    internal async Task<bool> UpdateModelAsync(ModelInfo info, string file, bool confirm)
    {
        if (_vm is null) return false;
        var (changes, error) = await CompareWithLoadedAsync(info, file);
        if (error is not null)
        {
            Ui.Show(Owner, "The new file could not be read:\n" + error, "Update model", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        if (confirm)
        {
            var report = changes is null ? null : BuildChangeReport(changes, file);
            if (!AskApplyUpdate(file, report)) return false;
        }

        try { _vm.UpdateModel(info, file); }
        catch (Exception ex)
        {
            Ui.Show(Owner, ex.Message, "Update model", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        await EnsureLoadedAsync();
        if (changes is not null)
            StatusText.Text += $" · updated: {changes.Added.Count} added, {changes.Removed.Count} removed, {changes.Changed.Count} changed";
        return true;
    }

    /// <summary>The text of the change report: removed elements with work orders first.</summary>
    private string BuildChangeReport(ModelChanges c, string file)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"New file: {Path.GetFileName(file)}");
        sb.AppendLine();
        if (c.IsEmpty)
        {
            sb.AppendLine($"No changes in elements or parameters ({Plural(c.Unchanged, "element")} compared).");
            return sb.ToString();
        }
        sb.AppendLine($"Added:    {c.Added.Count}" + (c.Added.Count > 0 ? $"  ({ModelChanges.ByCategory(c.Added)})" : ""));
        sb.AppendLine($"Removed:  {c.Removed.Count}" + (c.Removed.Count > 0 ? $"  ({ModelChanges.ByCategory(c.Removed)})" : ""));
        sb.AppendLine($"Changed:  {c.Changed.Count}" + (c.Changed.Count > 0 ? $"  ({ModelChanges.ByCategory(c.Changed.Select(x => x.Element))})" : ""));
        sb.AppendLine($"Same:     {c.Unchanged}");

        // Removed elements that work orders point to
        if (_vm is not null)
        {
            var removed = c.Removed.Where(e => !string.IsNullOrEmpty(e.GlobalId)).ToDictionary(e => e.GlobalId);
            var hits = _vm.AllOrders
                .SelectMany(o => o.Elements.Where(oe => removed.ContainsKey(oe.Guid)).Select(oe => (Order: o, El: oe)))
                .ToList();
            if (hits.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"{Plural(hits.Select(h => h.El.Guid).Distinct().Count(), "removed element")} {(hits.Count == 1 ? "has a work order" : "have work orders")}:");
                foreach (var (o, oe) in hits.Take(40))
                {
                    var code = string.IsNullOrEmpty(oe.FmCode) ? "no FM code – the link will point to a missing element"
                        : $"FM code {oe.FmCode} – relinked if an element with this code is in the new model";
                    sb.AppendLine($"  • {o.Number} {o.Title}{(o.IsOpen ? "" : " (closed)")}: {oe.Name} ({code})");
                }
                if (hits.Count > 40) sb.AppendLine($"  … and {hits.Count - 40} more");
            }
        }

        if (c.Removed.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("REMOVED");
            foreach (var e in c.Removed.Take(60)) sb.AppendLine($"  − {e.LongName}");
            if (c.Removed.Count > 60) sb.AppendLine($"  … and {c.Removed.Count - 60} more");
        }
        if (c.Added.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("ADDED");
            foreach (var e in c.Added.Take(60)) sb.AppendLine($"  + {e.LongName}");
            if (c.Added.Count > 60) sb.AppendLine($"  … and {c.Added.Count - 60} more");
        }
        if (c.Changed.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("CHANGED");
            foreach (var x in c.Changed.Take(60)) sb.AppendLine($"  ~ {x.Element.LongName}: {x.Summary}");
            if (c.Changed.Count > 60) sb.AppendLine($"  … and {c.Changed.Count - 60} more");
        }
        return sb.ToString();
    }

    /// <summary>Shows the change report; true when the user applies the update.</summary>
    private bool AskApplyUpdate(string file, string? report)
    {
        var win = new Window
        {
            Title = "Update model",
            Owner = Owner,
            Width = 640,
            Height = 560,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        if (TryFindResource("Dialog") is Style look) win.Style = look;
        var root = new DockPanel { Margin = new Thickness(24, 20, 24, 20) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var apply = new Button { Content = "Update", IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        if (TryFindResource("PrimaryButton") is Style st) apply.Style = st;
        apply.Click += (_, _) => win.DialogResult = true;
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        buttons.Children.Add(apply);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        var head = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
            Text = "The current file is kept as an earlier version (the last 3 are kept), so the update can be undone. "
                   + "Work orders stay linked by GlobalId, or by FM code when Revit gave an element a new one.",
        };
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        root.Children.Add(new TextBox
        {
            Text = report ?? $"New file: {Path.GetFileName(file)}\n\n(No model is loaded, so there is nothing to compare.)",
            IsReadOnly = true,
            FontFamily = new FontFamily("Consolas"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            TextWrapping = TextWrapping.NoWrap,
        });
        win.Content = root;
        return win.ShowDialog() == true;
    }

    // ---------- Property search ----------

    private void PropSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_shownGroups.Count == 0) return;
        PropertyGroups.ItemsSource = FilterGroups(_shownGroups, PropSearch.Text);
    }

    private static IReadOnlyList<PropertyGroup> FilterGroups(IReadOnlyList<PropertyGroup> groups, string? query)
    {
        var q = query?.Trim() ?? "";
        if (q.Length == 0) return groups;
        var result = new List<PropertyGroup>();
        foreach (var g in groups)
        {
            if (g.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)) { result.Add(g); continue; }
            var props = g.Properties.Where(p => p.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                                                || p.Value.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
            if (props.Count > 0) result.Add(new PropertyGroup(g.Name, props));
        }
        return result;
    }
}
