using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Fm.Core;
using Fm.Ifc;
using Microsoft.Win32;

namespace Fm.App.Views;

/// <summary>The Models tab: what is loaded, update to a new export with a change report, earlier versions.</summary>
public partial class ModelView
{
    private ModelSummary? _summary;
    private IReadOnlyList<PropertyGroup> _shownGroups = Array.Empty<PropertyGroup>();

    /// <summary>A row of the earlier versions list.</summary>
    public sealed record VersionRow(ModelVersion Version, string Title, string Sub);

    // For tests
    internal ModelSummary? Summary => _summary;
    internal IReadOnlyList<ElementInfo> SkippedElements => SkippedElementsOf(_model, _geometry);
    internal ModelChanges? LastChanges { get; private set; }

    internal static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";

    private void Models_Click(object sender, RoutedEventArgs e)
    {
        RightTabs.SelectedItem = ModelsTab;
        RefreshModelPanel();
    }

    private async Task SummarizeModelAsync(IfcModel model)
    {
        ModelSummary? s;
        try { s = await Task.Run(() => ModelSummary.Of(model)); }
        catch (Exception) { s = null; }
        if (!ReferenceEquals(model, _model)) return;
        _summary = s;
        RefreshModelPanel();
        ShowSelection();
    }

    private static List<ElementInfo> SkippedElementsOf(IfcModel? model, ModelGeometry? geometry)
    {
        if (model is null || geometry is null) return new();
        var list = new List<ElementInfo>();
        var seen = new HashSet<int>();
        foreach (var label in geometry.SkippedShapeLabels)
        {
            IReadOnlyList<ElementInfo> users;
            try { users = model.ElementsUsingShape(label); }
            catch (Exception) { continue; }
            foreach (var el in users)
                if (seen.Add(el.Label)) list.Add(el);
        }
        return list;
    }

    /// <summary>Fills the Models tab from the project's model row and the loaded model.</summary>
    internal void RefreshModelPanel()
    {
        var info = _vm?.CurrentModel;
        NoModelPanel.Visibility = info is null ? Visibility.Visible : Visibility.Collapsed;
        ModelCard.Visibility = info is null ? Visibility.Collapsed : Visibility.Visible;
        NoRevitNote.Visibility = _summary is { HasRevitParameters: false } ? Visibility.Visible : Visibility.Collapsed;
        if (info is null || _vm is null)
        {
            VersionsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        var path = _vm.ModelPath;
        ModelNameText.Text = info.Name;
        var file = path is not null ? new FileInfo(path) : null;
        ModelFileText.Text = file is { Exists: true }
            ? $"{file.Name} · {FileSize(file.Length)} · updated {info.UpdatedAt:g}"
            : $"{info.Path} · the file is missing";

        var lines = new List<string>();
        if (_model is null) lines.Add(_loadCts is { IsCancellationRequested: false } && Progress.Visibility == Visibility.Visible ? "Loading…" : "Not loaded.");
        else if (_summary is { } s)
        {
            lines.Add($"{s.Schema.ToUpperInvariant()} · {(string.IsNullOrWhiteSpace(s.Application) ? "unknown application" : s.Application)}");
            lines.Add($"{Plural(s.Elements, "element")} · {Plural(s.Levels, "level")}");
        }
        else lines.Add($"{Plural(_model.Elements.Count, "element")}");
        lines.Add($"Added {info.AddedAt:d}");
        ModelInfoText.Text = string.Join("\n", lines);
        RevitWarning.Visibility = _summary is { HasRevitParameters: false } ? Visibility.Visible : Visibility.Collapsed;

        var skipped = SkippedElementsOf(_model, _geometry);
        int shapes = _geometry?.SkippedShapes ?? 0;
        SkippedPanel.Visibility = shapes > 0 ? Visibility.Visible : Visibility.Collapsed;
        SkippedText.Text = shapes == 0 ? "" :
            $"3D: {Plural(shapes, "shape")} could not be built" + (skipped.Count > 0 ? $"; {(skipped.Count == 1 ? "this element is" : "these elements are")} incomplete:" : ".");
        SkippedList.ItemsSource = skipped;

        var versions = _vm.ModelVersions();
        VersionsPanel.Visibility = versions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        VersionList.ItemsSource = versions.Select(v => new VersionRow(v,
            $"Loaded {v.LoadedAt:g}",
            $"replaced {v.ReplacedAt:g} · {Path.GetFileName(v.Path)}" + (File.Exists(_vm.ProjectPath(v.Path)) ? "" : " · missing"))).ToList();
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
        if (_loadedPath is null) return;
        var log = _loadedPath + ".3d-log.txt";
        if (!File.Exists(log)) return;
        try { Process.Start(new ProcessStartInfo(log) { UseShellExecute = true }); }
        catch (Exception ex) { Ui.Show(Owner, ex.Message, "3D log", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    /// <summary>Saves a picture of the model for the project card on the start screen.</summary>
    internal void SaveThumbnail()
    {
        if (_vm?.Db is not { } db || _model is null || Viewport.ActualWidth < 50 || Viewport.ActualHeight < 50) return;
        try
        {
            // The window is rendered (as the screen shows it) and the 3D view is cut out of it.
            if (Window.GetWindow(this)?.Content is not FrameworkElement top) return;
            var area = Viewport.TransformToAncestor(top).TransformBounds(ThumbnailArea());
            var full = new System.Windows.Media.Imaging.RenderTargetBitmap((int)top.ActualWidth, (int)top.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            ShowDirectXSnapshot(true);
            try { full.Render(top); }
            finally { ShowDirectXSnapshot(false); }
            var crop = new Int32Rect((int)Math.Max(0, area.X), (int)Math.Max(0, area.Y),
                (int)Math.Min(area.Width, top.ActualWidth - Math.Max(0, area.X)), (int)Math.Min(area.Height, top.ActualHeight - Math.Max(0, area.Y)));
            if (crop.Width < 50 || crop.Height < 50) return;
            var rtb = new System.Windows.Media.Imaging.TransformedBitmap(
                new System.Windows.Media.Imaging.CroppedBitmap(full, crop), new ScaleTransform(Math.Min(1, 560.0 / crop.Width), Math.Min(1, 560.0 / crop.Width)));
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            var file = ProjectCardThumbnail(db.FilePath);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var fs = File.Create(file);
            enc.Save(fs);
        }
        catch (Exception) { /* only a picture */ }
    }

    /// <summary>The part of the 3D view around the model, as wide as a project card picture.</summary>
    private Rect ThumbnailArea()
    {
        var view = new Rect(0, 0, Viewport.ActualWidth, Viewport.ActualHeight);
        var box = _root.Bounds;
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
        r.Inflate(r.Width * 0.08, r.Height * 0.08);
        const double aspect = 280.0 / 130.0; // the picture on a card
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
        ModelVisibleBox.IsChecked = visible;
    }

    private void ModelVisible_Click(object sender, RoutedEventArgs e) => SetModelVisible(ModelVisibleBox.IsChecked == true);

    private async void ReloadModel_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.ModelPath is not { } path) return;
        _loadedPath = null;
        if (!File.Exists(path)) { RefreshModelPanel(); return; }
        await LoadAsync(path);
    }

    private void RemoveModel_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.CurrentModel is not { } m) return;
        if (Ui.Show(Owner, $"Remove the model \"{m.Name}\" from the project?\n\nWork orders keep their element links, and the files stay in the project's Models folder.",
                "Remove model", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _loadCts?.Cancel();
        _vm.RemoveModel();
        Clear();
        StatusText.Text = "The model was removed from the project.";
        RefreshModelPanel();
    }

    // ---------- Versions ----------

    private async void RestoreVersion_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is not FrameworkElement { Tag: ModelVersion v }) return;
        if (Ui.Show(Owner, $"Go back to the version loaded {v.LoadedAt:g}?\n\nThe current file is kept as a version, so you can come back to it.",
                "Restore version", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        string path;
        try { path = _vm.RestoreModelVersion(v); }
        catch (Exception ex)
        {
            Ui.Show(Owner, ex.Message, "Restore version", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        _loadedPath = null;
        await LoadAsync(path);
    }

    // ---------- Update ----------

    private async void UpdateModel_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.CurrentModel is null) return;
        var dlg = new OpenFileDialog { Filter = "IFC model (*.ifc)|*.ifc", Title = "Choose the new IFC export of this model" };
        if (dlg.ShowDialog(Owner) != true) return;
        await UpdateModelAsync(dlg.FileName, confirm: true);
    }

    /// <summary>
    /// Compares a new export with the loaded model, shows what changed and (when accepted) makes it the project model.
    /// </summary>
    internal async Task<bool> UpdateModelAsync(string file, bool confirm)
    {
        if (_vm is null) return false;
        var oldModel = _model;
        ModelChanges? changes = null;
        Mouse.OverrideCursor = Cursors.AppStarting;
        var status = StatusText.Text;
        try
        {
            if (oldModel is not null)
            {
                StatusText.Text = $"Comparing {Path.GetFileName(file)} with the current model…";
                var oldIndex = await EnsureIndexAsync();
                if (oldIndex is not null && ReferenceEquals(oldModel, _model))
                {
                    changes = await Task.Run(() =>
                    {
                        using var newModel = IfcModel.Open(file);
                        var newIndex = ParameterIndex.Build(newModel);
                        return ModelChanges.Compare(oldModel, oldIndex, newModel, newIndex);
                    });
                    LastChanges = changes;
                }
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = status;
            Ui.Show(Owner, "The new file could not be read:\n" + ex.Message, "Update model", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally { Mouse.OverrideCursor = null; }
        StatusText.Text = status;

        if (confirm)
        {
            var report = changes is null ? null : BuildChangeReport(changes, file);
            if (!AskApplyUpdate(file, report)) return false;
        }

        string path;
        try { path = _vm.UpdateModel(file); }
        catch (Exception ex)
        {
            Ui.Show(Owner, ex.Message, "Update model", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        _loadedPath = null;
        await LoadAsync(path);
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
                sb.AppendLine($"⚠ {Plural(hits.Select(h => h.El.Guid).Distinct().Count(), "removed element")} {(hits.Count == 1 ? "has a work order" : "have work orders")}:");
                foreach (var (o, oe) in hits.Take(40))
                {
                    var code = string.IsNullOrEmpty(oe.FmCode) ? "no FM code – the link will point to a missing element"
                        : $"FM code {oe.FmCode} – relinked if an element with this code is in the new model";
                    sb.AppendLine($"  • #{o.Number} {o.Title}{(o.IsOpen ? "" : " (closed)")}: {oe.Name} ({code})");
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
            Background = Brushes.White,
        };
        var root = new DockPanel { Margin = new Thickness(14) };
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
