using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Fm.App.ViewModels;
using Fm.Core;
using Fm.Ifc;
using Microsoft.Win32;

namespace Fm.App.Views;

/// <summary>3D view of the IFC model with the element tree, properties, multi-selection and links to work orders.</summary>
public partial class ModelView : UserControl
{
    private MainViewModel? _vm;
    private ModelSet? _model;
    private string? _loadedPath;
    private List<string>? _pendingGuids;
    private Point? _downPos;
    private CancellationTokenSource? _loadCts;
    private Task<bool>? _cacheSaveTask;
    /// <summary>Timings of the last opening (for the status tooltip and tests).</summary>
    internal LoadTimings? LastLoadTimings { get; private set; }
    /// <summary>Writing the 3D cache after the first opening (null when nothing is written).</summary>
    internal Task<bool>? CacheSaveTask => _cacheSaveTask;

    // Selection: all selected elements, and the one whose properties are shown.
    private readonly HashSet<int> _selection = new();
    private int? _focused;

    // Element tree
    private List<TreeNodeVm> _treeRoots = new();
    private readonly Dictionary<int, TreeNodeVm> _nodeByLabel = new();
    private bool _syncingTree;

    // Parameters (built on first use)
    private ParameterIndex? _index;
    private Task<ParameterIndex?>? _indexTask;
    private ElementFilter _lastFilter = new();

    // Pick mode (linking elements from the order form)
    private Action<List<OrderElement>?>? _pickDone;
    private WorkOrder? _pickDraft;

    private readonly Model3DGroup _opaque = new();
    private readonly Model3DGroup _transparent = new();
    private readonly Model3DGroup _spaces = new();
    private readonly Model3DGroup _grids = new();
    private readonly Model3DGroup _root = new();
    private readonly Dictionary<GeometryModel3D, int> _labelByModel = new();
    private readonly Dictionary<int, List<(GeometryModel3D Model, Material Base)>> _parts = new();
    private readonly Dictionary<(byte, byte, byte, byte), Material> _materials = new();

    private static readonly Material SelectedMaterial = Solid(Color.FromRgb(0x2F, 0x80, 0xFF));
    private static readonly Dictionary<Priority, Material> AlarmMaterials = new()
    {
        [Priority.Urgent] = Solid(Color.FromRgb(0xD3, 0x2F, 0x2F)),
        [Priority.High] = Solid(Color.FromRgb(0xEF, 0x6C, 0x00)),
        [Priority.Medium] = Solid(Color.FromRgb(0xF2, 0xB7, 0x05)),
        [Priority.Low] = Solid(Color.FromRgb(0xF2, 0xB7, 0x05)),
    };

    /// <summary>The user clicked an existing order of the element.</summary>
    public event Action<WorkOrder>? OpenOrderRequested;
    /// <summary>The full order form is wanted: the saved (or new) order and what is already filled in.</summary>
    public event Action<WorkOrder, WorkOrder?>? NewOrderRequested;
    /// <summary>Asks the main window to show a document on the Documentation tab.</summary>
    public event Action<DocumentInfo>? OpenDocumentRequested;

    // For tests
    internal bool IsModelLoaded => _model is not null;
    internal int MeshCount => _labelByModel.Count;
    internal ModelSet? LoadedModel => _model;
    internal IReadOnlyCollection<int> Selection => _selection;
    internal bool IsPicking => _pickDone is not null;

    public ModelView()
    {
        InitializeComponent();
        _root.Children.Add(_opaque);
        _root.Children.Add(_transparent); // transparent elements are drawn after the opaque ones
        SceneRoot.Content = _display; // drawn: merged chunks of _root (see ModelView.Display.cs)
        InitDirectX();                // ... or by the graphics card (ModelView.DirectX.cs)
        InitDrawings();
        Viewport.CameraChanged += (_, _) => CameraMoving();
        Viewport.Children.Add(_sectionVisual);
        InitSections();
        InitMouse();
        InitEdges();
        InitViewCube();
        InitPlan();
        InitSteps();
    }

    public void Attach(MainViewModel vm)
    {
        _vm = vm;
        vm.DataChanged += OnDataChanged;
        vm.ParametersOf = ParametersOfAsync;
        vm.DrawingsUndone += SyncDrawingsWithProject;
        vm.Undo.Done += text => StatusText.Text = text;
        UndoButtons.DataContext = vm.Undo;
    }

    private static Material Solid(Color c)
    {
        var m = new DiffuseMaterial(new SolidColorBrush(c));
        m.Freeze();
        return m;
    }

    private Window? Owner => Window.GetWindow(this);

    // ---------- Loading ----------

    /// <summary>Loads the model again from its file (for tests and measurements).</summary>
    internal Task ReloadModelAsync()
    {
        Clear(); // nothing is kept: every file is read again
        return EnsureLoadedAsync();
    }

    /// <summary>The project's models with their files (in the order they were added).</summary>
    private List<(ModelInfo Info, string Path)> ProjectModelFiles() =>
        _vm?.Models.Select(m => (Info: m, Path: _vm.ProjectPath(m.Path)!)).Where(f => f.Path is not null).ToList() ?? new();

    private static string LoadKey(IEnumerable<(ModelInfo Info, string Path)> files) =>
        string.Join("|", files.Select(f => $"{f.Info.Id}={f.Path}"));

    /// <summary>Loads the project's models if they are not loaded yet.</summary>
    public async Task EnsureLoadedAsync()
    {
        var files = ProjectModelFiles();
        if (files.Count == 0)
        {
            Clear();
            StatusText.Text = _vm?.HasProject == true ? "The project has no model yet. Add it in the Models tab." : "";
            ReloadDrawings();
            return;
        }
        var key = LoadKey(files);
        if (string.Equals(key, _loadedPath, StringComparison.OrdinalIgnoreCase)) return;
        var present = files.Where(f => File.Exists(f.Path)).ToList();
        if (present.Count == 0)
        {
            Clear();
            StatusText.Text = $"Model not found: {files[0].Path}";
            _loadedPath = key;
            RefreshModelPanel();
            return;
        }
        await LoadAsync(present, key, files.Count - present.Count);
    }

    private async void LoadIfc_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.HasProject != true)
        {
            Ui.Show(Owner, "Open or create a project first.", "Model", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new OpenFileDialog
        {
            Filter = "IFC model (*.ifc)|*.ifc",
            Multiselect = true,
            Title = _vm.Models.Count == 0 ? "Choose the IFC models exported from Revit (several with Ctrl or Shift)"
                                          : "Choose IFC models to show with the others (several with Ctrl or Shift)",
        };
        if (dlg.ShowDialog(Owner) != true) return;
        await AddModelsAsync(dlg.FileNames, ask: true);
    }

    internal Task<bool> AddModelAsync(string file, bool ask) => AddModelsAsync(new[] { file }, ask);

    /// <summary>
    /// Adds IFC files to the project's models and loads them with the others in one go. A file with the name of a
    /// model's file is a new export of that model: it is offered as an update (one question for all of them).
    /// Files that cannot be read are not added; the others are, and the failures are reported at the end.
    /// </summary>
    internal async Task<bool> AddModelsAsync(IReadOnlyList<string> files, bool ask)
    {
        if (_vm is null || files.Count == 0) return false;
        var problems = new List<string>();
        var updates = new List<(ModelInfo Model, string File)>();
        var added = new List<ModelInfo>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (!names.Add(Path.GetFileName(file)))
            {
                problems.Add($"{Path.GetFileName(file)}: chosen twice (from different folders); only the first one is used.");
                continue;
            }
            if (_vm.ModelWithFileName(file) is { } same) updates.Add((same, file));
        }

        if (updates.Count > 0 && ask)
        {
            var list = string.Join("\n", updates.Select(u => $"  • {Path.GetFileName(u.File)} → \"{u.Model.Name}\""));
            var answer = Ui.Show(Owner, (updates.Count == 1 ? "This file is a new export of a model already in the project:" : "These files are new exports of models already in the project:")
                    + $"\n\n{list}\n\nLoad {(updates.Count == 1 ? "it as its new version" : "them as their new versions")} (Update)?"
                    + (updates.Count < names.Count ? "\n\nNo: only the other files are added." : ""),
                "Add models", updates.Count < names.Count ? MessageBoxButton.YesNoCancel : MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel || (answer == MessageBoxResult.No && updates.Count == names.Count)) return false;
            if (answer == MessageBoxResult.No) updates.Clear();
        }

        // A single update keeps its change report; several are applied and summed up at the end.
        if (updates.Count == 1 && names.Count == 1)
            return await UpdateModelAsync(updates[0].Model, updates[0].File, confirm: ask);

        var updated = new List<string>();
        foreach (var (model, file) in updates)
        {
            var (changes, error) = await CompareWithLoadedAsync(model, file);
            if (error is not null)
            {
                problems.Add($"{Path.GetFileName(file)}: {error}");
                continue;
            }
            try { _vm.UpdateModel(model, file); }
            catch (Exception ex)
            {
                problems.Add($"{Path.GetFileName(file)}: {ex.Message}");
                continue;
            }
            updated.Add($"\"{model.Name}\" updated" + (changes is null ? "" : $": {changes.Added.Count} added, {changes.Removed.Count} removed, {changes.Changed.Count} changed"));
        }
        foreach (var file in files.Where(f => names.Contains(Path.GetFileName(f))).DistinctBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
        {
            if (_vm.ModelWithFileName(file) is not null) continue; // an update (done or declined above)
            try { added.Add(_vm.ImportModel(file)); }
            catch (Exception ex) { problems.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
        }
        if (added.Count == 0 && updated.Count == 0)
        {
            if (problems.Count > 0 && ask) Ui.Show(Owner, "No model was added:\n\n" + string.Join("\n", problems), "Add models", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        QuietLoad = true;
        try { await EnsureLoadedAsync(); }
        finally { QuietLoad = false; }

        // New files that could not be read are taken out of the project again
        foreach (var m in added.Where(m => _failed.ContainsKey(m.Id)).ToList())
        {
            problems.Add($"{Path.GetFileName(m.Path)}: {_failed[m.Id]}");
            _vm.RemoveModel(m);
            added.Remove(m);
        }
        problems.AddRange(_failed.Where(f => added.All(a => a.Id != f.Key))
            .Select(f => $"{_vm.Models.FirstOrDefault(m => m.Id == f.Key)?.Name ?? "A model"}: {f.Value}").Where(t => !problems.Contains(t)));
        var report = new List<string>();
        if (added.Count > 0) report.Add($"Added: {string.Join(", ", added.Select(m => m.Name))}");
        report.AddRange(updated);
        LastAddReport = string.Join("\n", report) + (problems.Count > 0 ? "\n\nNot added:\n" + string.Join("\n", problems) : "");
        if (problems.Count > 0 && ask)
            Ui.Show(Owner, LastAddReport, "Add models", MessageBoxButton.OK, MessageBoxImage.Warning);
        RefreshModelPanel();
        return added.Count + updated.Count > 0;
    }

    /// <summary>What the last "Add models" did (for tests).</summary>
    internal string? LastAddReport { get; private set; }

    /// <summary>A model shown in the view: its project row, file, IFC and 3D geometry.</summary>
    public sealed class LoadedFile
    {
        public required ModelInfo Info { get; init; }
        public required string Path { get; init; }
        public required int Index { get; init; }
        public required IfcModel Model { get; init; }
        public ModelGeometry? Geometry { get; init; }
        public string? GeometryError { get; init; }
        public ModelSummary? Summary { get; set; }
        public bool Visible => Info.Visible;
    }

    private List<LoadedFile> _files = new();
    /// <summary>Models whose file could not be read in the last loading (by model id), with the reason.</summary>
    private Dictionary<long, string> _failed = new();
    internal IReadOnlyDictionary<long, string> FailedModels => _failed;
    /// <summary>No message boxes about failed files (the caller reports them).</summary>
    private bool QuietLoad;
    /// <summary>The shift of all models' coordinates (that of the first model with geometry), in metres.</summary>
    private (double X, double Y, double Z) _offset;
    internal IReadOnlyList<LoadedFile> LoadedFiles => _files;

    private async Task LoadAsync(List<(ModelInfo Info, string Path)> files, string key, int missing)
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();

        // Models already open at the same position are kept (e.g. when another model is added)
        var keep = _files.Where(f => f.Index < files.Count && files[f.Index].Info.Id == f.Info.Id
                                     && string.Equals(files[f.Index].Path, f.Path, StringComparison.OrdinalIgnoreCase)
                                     && f.GeometryError is null)
            .ToDictionary(f => f.Index);
        foreach (var f in _files) if (!keep.ContainsKey(f.Index)) f.Model.Dispose();
        _files = new();
        _model = null; // disposed above (or kept)
        Clear();

        EmptyText.Visibility = Visibility.Collapsed;
        string Names(IReadOnlyList<string> paths) => MainViewModel.ExportName(paths[0]) + (paths.Count > 1 ? $" + {paths.Count - 1} more" : "");
        StatusText.Text = $"Loading {Names(files.Select(f => f.Path).ToList())}…";
        Progress.Value = 0;
        Progress.Visibility = Visibility.Visible;
        RefreshModelPanel();
        // Progress is reported from a background thread, so the bar is updated through the Dispatcher
        StatusText.ToolTip = null;
        string phase = $"Reading {Path.GetFileName(files[0].Path)}…";
        IProgress<int> report = new DispatcherProgress(p =>
        {
            Progress.Value = p;
            if (ReferenceEquals(_loadCts, cts)) StatusText.Text = $"{phase} {p}%";
        }, Dispatcher);
        var sw = Stopwatch.StartNew();
        var times = new LoadTimings { FromCache = true };
        LastLoadTimings = times;
        _cacheSaveTask = null;

        var loaded = new List<LoadedFile>();
        var failed = new List<(ModelInfo Info, string Path, string Error)>();
        void DisposeLoaded() // after a failure or a newer load: this load owns the models it opened or kept
        {
            foreach (var f in loaded) f.Model.Dispose();
            foreach (var f in keep.Values) if (!loaded.Any(l => ReferenceEquals(l.Model, f.Model))) f.Model.Dispose();
        }
        try
        {
            var meshes = await Task.Run(() =>
            {
                var list = new List<(int Label, ElementMesh Mesh, MeshGeometry3D Geometry, MeshGeometry3D? Coarse)>();
                bool coarse = UseDirectX; // the coarse copies for far away are only drawn by DirectX
                (double X, double Y, double Z)? common = null;
                int n = files.Count;
                for (int i = 0; i < n; i++)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    var (info, path) = files[i];
                    var file = Path.GetFileName(path);
                    int lo = i * 100 / n, span = 100 / n;
                    void Report(int p) => report.Report(lo + Math.Clamp(p, 0, 100) * span / 100);
                    phase = n == 1 ? $"Reading {file}…" : $"Model {i + 1} of {n}: reading {file}…";

                    IfcModel m;
                    ModelGeometry? geo;
                    string? error = null;
                    int slot = loaded.Count; // a file that cannot be read takes no place: the next one moves up
                    if (slot == i && keep.TryGetValue(i, out var kept))
                    {
                        m = kept.Model;
                        geo = kept.Geometry;
                        times.FromCache &= geo?.FromCache ?? true;
                    }
                    else
                    {
                        // The saved geometry (if any) is read while the IFC file is being read
                        var cacheTask = Task.Run(() =>
                        {
                            var t = Stopwatch.StartNew();
                            var cached = GeometryCache.TryLoad(path, cts.Token);
                            times.CacheRead += t.Elapsed;
                            return cached;
                        });
                        var t0 = Stopwatch.StartNew();
                        try { m = IfcModel.Open(path, p => Report(p / 5), ModelSet.OffsetOf(slot)); }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            // The other models are still loaded; this one is reported
                            failed.Add((info, path, ex.Message));
                            continue;
                        }
                        times.ReadFile += t0.Elapsed;
                        geo = null;
                        try
                        {
                            geo = cacheTask.GetAwaiter().GetResult();
                            if (geo is null)
                            {
                                phase = (n == 1 ? "" : $"Model {i + 1} of {n}: ") + "Creating 3D geometry (first opening; it is saved for the next time)…";
                                var t1 = Stopwatch.StartNew();
                                geo = GeometryBuilder.Build(m, p => Report(20 + p * 7 / 10), cts.Token, path + ".3d-log.txt");
                                times.Geometry += t1.Elapsed;
                                times.FromCache = false;
                            }
                        }
                        catch (OperationCanceledException) { m.Dispose(); throw; }
                        catch (Exception ex) { error = ex.Message; }
                    }
                    loaded.Add(new LoadedFile { Info = info, Path = path, Index = slot, Model = m, Geometry = geo, GeometryError = error });
                    if (geo is null) continue;

                    // All models share one shift of their (possibly huge) coordinates: that of the first one.
                    phase = n == 1 ? "Preparing the view…" : $"Model {i + 1} of {n}: preparing the view…";
                    if (geo.Meshes.Count > 0) common ??= geo.Offset;
                    var c = common ?? geo.Offset;
                    var shift = new Vector3D(geo.Offset.X - c.X, geo.Offset.Y - c.Y, geo.Offset.Z - c.Z);
                    var t2 = Stopwatch.StartNew();
                    int offset = ModelSet.OffsetOf(slot), meshCount = geo.Meshes.Count;
                    for (int k = 0; k < meshCount; k++)
                    {
                        list.Add((offset + geo.Meshes[k].Label, geo.Meshes[k], ToWpf(geo.Meshes[k], shift),
                                  coarse ? MeshSimplifier.Coarse(geo.Meshes[k], shift) : null));
                        if ((k & 255) == 0) Report(90 + k * 10 / Math.Max(1, meshCount));
                    }
                    times.Convert += t2.Elapsed;
                }
                _offset = common ?? (0, 0, 0);
                if (loaded.Count == 0)
                    throw new InvalidOperationException(string.Join("\n", failed.Select(f => (n > 1 ? Path.GetFileName(f.Path) + ": " : "") + f.Error)));
                return list;
            }, cts.Token);
            times.Background = sw.Elapsed;
            var tShow = Stopwatch.StartNew();

            if (cts.IsCancellationRequested) { DisposeLoaded(); return; }

            foreach (var f in keep.Values) if (!loaded.Any(l => ReferenceEquals(l.Model, f.Model))) f.Model.Dispose();
            var model = new ModelSet(loaded.Select(f => f.Model).ToList());
            _failed = failed.ToDictionary(f => f.Info.Id, f => f.Error);
            _model?.Dispose();
            _model = model;
            _files = loaded;
            _loadedPath = key;
            _hiddenModels.Clear();
            foreach (var f in loaded) if (!f.Visible) _hiddenModels.Add(f.Index);

            foreach (var (label, em, mesh, coarseMesh) in meshes)
            {
                var mat = MaterialFor(em);
                var gm = new GeometryModel3D(mesh, mat) { BackMaterial = mat };
                var group = em.IfcType switch
                {
                    "IFCSPACE" => _spaces,
                    "IFCGRID" => _grids,
                    _ => em.A < 0.99f ? _transparent : _opaque,
                };
                group.Children.Add(gm);
                _labelByModel[gm] = label;
                RegisterPart(gm, mesh, em.IfcType == "IFCGRID");
                if (coarseMesh is not null) _coarse[gm] = coarseMesh;
                if (!_parts.TryGetValue(label, out var list)) _parts[label] = list = new();
                list.Add((gm, mat));
            }

            ApplyRoomNames();
            BuildTree(model);
            FillPlanLevels(model);
            Recolor();
            BuildDisplay();
            ShowGridsBox.IsEnabled = _grids.Children.Count > 0;
            ShowGrids_Changed(this, new RoutedEventArgs());
            StartEdges(model.Elements.Count);
            if (_edgesTask is { } et) _ = et.ContinueWith(_ => times.Edges = sw.Elapsed - times.Total, TaskScheduler.Default);
            if (_root.Bounds is { IsEmpty: false } mb) Viewport.ZoomExtents(mb, 0); // the model, not the plans
            else Viewport.ZoomExtents(0);
            UpdateRotationPoint();

            times.Show = tShow.Elapsed;
            times.Total = sw.Elapsed;
            times.Elements = model.Elements.Count;
            times.Meshes = meshes.Count;
            StatusText.Text = $"{Names(_files.Select(f => f.Path).ToList())} · {model.Elements.Count} elements · opened in {sw.Elapsed.TotalSeconds:0.0} s"
                              + (times.FromCache ? " (saved 3D)" : "");
            if (missing > 0) StatusText.Text += $" · {Plural(missing, "model file")} not found (see the Models tab)";
            if (failed.Count > 0)
            {
                StatusText.Text += $" · {Plural(failed.Count, "model")} could not be read";
                if (!QuietLoad)
                    Ui.Show(Owner, "These models could not be read; the others are loaded:\n\n"
                        + string.Join("\n", failed.Select(f => $"{Path.GetFileName(f.Path)}: {f.Error}")),
                        "Model", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            StatusText.ToolTip = times.ToString();
            var toSave = loaded.Where(f => !keep.ContainsKey(f.Index) && f.Geometry is { FromCache: false, Meshes.Count: > 0 } && f.GeometryError is null).ToList();
            if (toSave.Count > 0)
                _cacheSaveTask = Task.Run(() =>
                {
                    var t = Stopwatch.StartNew();
                    bool saved = true;
                    foreach (var f in toSave) saved &= GeometryCache.Save(f.Path, f.Geometry!);
                    times.CacheWrite = t.Elapsed;
                    return saved;
                });
            int skippedShapes = loaded.Sum(f => f.Geometry?.SkippedShapes ?? 0);
            if (skippedShapes > 0)
                StatusText.Text += $" · 3D: {Plural(skippedShapes, "shape")} skipped (see the Models tab)";
            var noGeometry = loaded.Where(f => f.GeometryError is not null || f.Geometry is { Meshes.Count: 0 }).ToList();
            if (noGeometry.Count > 0)
            {
                StatusText.Text += " · 3D not available" + (files.Count > 1 ? $" for {string.Join(", ", noGeometry.Select(f => f.Info.Name))}" : "");
                Ui.Show(Owner,
                    "The element tree and properties are loaded, but the 3D geometry could not be created:\n"
                    + string.Join("\n", noGeometry.Select(f => (files.Count > 1 ? Path.GetFileName(f.Path) + ": " : "")
                        + (f.GeometryError ?? "The model contains no 3D geometry.")
                        + (File.Exists(f.Path + ".3d-log.txt") ? "\nDetails: " + f.Path + ".3d-log.txt" : ""))),
                    "Model", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            RefreshModelPanel();
            ReloadDrawings();
            _ = RelinkStaleElementsAsync();
            _ = FillElementPlacesAsync();
            _ = KeepElementParamsAsync();
            _ = SummarizeModelsAsync(model);
            Dispatcher.BeginInvoke(SaveThumbnail, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            if (_pendingGuids is { } pending)
            {
                _pendingGuids = null;
                SelectByGuids(pending);
            }
            if (IsSplit) { FillSplitLevels(); ShowPlan(fit: true); }
            if (_pendingOrder is { } wanted)
            {
                _pendingOrder = null;
                ShowOrder(wanted.Order, wanted.Element);
            }
        }
        catch (OperationCanceledException) { if (!ReferenceEquals(_files, loaded)) DisposeLoaded(); }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_files, loaded)) DisposeLoaded();
            StatusText.Text = "The model could not be loaded.";
            EmptyText.Visibility = Visibility.Visible;
            Ui.Show(Owner, "The IFC model could not be loaded:\n" + ex.Message, "Model", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                Progress.Visibility = Visibility.Collapsed;
                RefreshModelPanel();
            }
        }
    }

    private static MeshGeometry3D ToWpf(ElementMesh m, Vector3D shift)
    {
        int n = m.Positions.Length / 3;
        var pos = new Point3DCollection(n);
        var nor = new Vector3DCollection(n);
        for (int i = 0; i < n; i++)
        {
            pos.Add(new Point3D(m.Positions[i * 3] + shift.X, m.Positions[i * 3 + 1] + shift.Y, m.Positions[i * 3 + 2] + shift.Z));
            nor.Add(new Vector3D(m.Normals[i * 3], m.Normals[i * 3 + 1], m.Normals[i * 3 + 2]));
        }
        var mesh = new MeshGeometry3D { Positions = pos, Normals = nor, TriangleIndices = new Int32Collection(m.Indices) };
        mesh.Freeze(); // made on a background thread: frozen, it can be used on the UI thread
        return mesh;
    }

    private Material MaterialFor(ElementMesh m)
    {
        static byte B(float v) => (byte)Math.Clamp((int)Math.Round(v * 255), 0, 255);
        var key = (B(m.R), B(m.G), B(m.B), B(m.A));
        if (!_materials.TryGetValue(key, out var mat))
            _materials[key] = mat = Solid(Color.FromArgb(key.Item4, key.Item1, key.Item2, key.Item3));
        return mat;
    }

    private void Clear()
    {
        StopWalk();
        _vm?.Undo.ForgetView();
        _opaque.Children.Clear();
        _transparent.Children.Clear();
        _spaces.Children.Clear();
        _grids.Children.Clear();
        ClearDisplay();
        _labelByModel.Clear();
        _parts.Clear();
        _restoringSections = true; // not a step for undo
        try { ClearSection(); }
        finally { _restoringSections = false; }
        _sectionsBefore = new();
        _selection.Clear();
        _focused = null;
        _selectionBefore = (Array.Empty<int>(), null);
        _hiddenBefore = Array.Empty<int>();
        _treeRoots = new();
        CloseSteps();
        _paramsRead.Clear();
        _nodeByLabel.Clear();
        _index = null;
        _indexTask = null;
        Tree.ItemsSource = null;
        TreeSearch.Text = "";
        _model?.Dispose();
        _model = null;
        _files = new();
        _failed = new();
        _hiddenModels.Clear();
        _loadedPath = null;
        EmptyText.Visibility = Visibility.Visible;
        ClearDrawingScene();
        ClearHidden();
        ClearEdges();
        SetModelVisible(true);
        ShowSelection();
        RefreshModelPanel();
    }

    // ---------- Element tree ----------
    private void BuildTree(ModelSet model)
    {
        // By level with several models, each model is a branch of its own (with its levels below it)
        _treeRoots = _treeMode == TreeMode.Sets ? TreeNodeVm.BuildSets(_vm?.SelectionSets ?? Array.Empty<SelectionSet>(), model.ByGlobalId)
            : TreeByCategory ? TreeNodeVm.BuildByCategory(model.Tree)
            : model.Models.Count == 1 ? TreeNodeVm.Build(model.Tree)
            : _files.Select(f => TreeNodeVm.Group(f.Info.Name, f.Model.Tree)).ToList();
        _nodeByLabel.Clear();
        foreach (var n in _treeRoots.SelectMany(r => r.Descendants()).Where(n => n.IsElement))
            _nodeByLabel.TryAdd(n.Element!.Label, n);
        SyncHidden();
        Tree.ItemsSource = _treeRoots;
    }

    /// <summary>The tree starts with categories instead of levels.</summary>
    internal bool TreeByCategory => _treeMode == TreeMode.Category;
    internal enum TreeMode { Level, Category, Sets }
    private TreeMode _treeMode;

    private void LevelMode_Click(object sender, RoutedEventArgs e) => SetTreeMode(TreeMode.Level);
    private void CategoryMode_Click(object sender, RoutedEventArgs e) => SetTreeMode(TreeMode.Category);
    private void SetsMode_Click(object sender, RoutedEventArgs e) => SetTreeMode(TreeMode.Sets);

    internal void SetTreeMode(bool byCategory) => SetTreeMode(byCategory ? TreeMode.Category : TreeMode.Level);

    internal void SetTreeMode(TreeMode mode)
    {
        if (_treeMode == mode) return;
        _treeMode = mode;
        Look.SetIsActive(LevelModeButton, mode == TreeMode.Level);
        Look.SetIsActive(CategoryModeButton, mode == TreeMode.Category);
        Look.SetIsActive(SetsModeButton, mode == TreeMode.Sets);
        ShowSetsHint();
        if (_model is null) return;
        BuildTree(_model);
        SyncTree();
        if (TreeSearch.Text.Trim().Length > 0) FilterTree();
        ShowHiddenStatus();
    }

    /// <summary>The eye: hides a level, category or element in the 3D view, or shows it again.</summary>
    private void NodeEye_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { Tag: TreeNodeVm node }) ToggleHidden(node);
    }

    internal void ToggleHidden(TreeNodeVm node)
    {
        var labels = node.Elements().Select(el => el.Label).Where(_parts.ContainsKey).ToList();
        if (node.IsHidden) _hidden.ExceptWith(labels);
        else
        {
            _hidden.UnionWith(labels);
            // What cannot be seen is not selected
            if (_selection.RemoveWhere(_hidden.Contains) > 0)
            {
                if (_focused is { } f && !_selection.Contains(f)) _focused = _selection.Count > 0 ? _selection.Last() : null;
                using (_vm?.Undo.Group($"Hide \"{node.Name}\"")) { SelectionChanged(); HiddenChanged(); }
                return;
            }
        }
        HiddenChanged();
    }

    /// <summary>Updates the eyes in the tree from the hidden elements.</summary>
    private void SyncHidden()
    {
        foreach (var root in _treeRoots) Sync(root);

        // null: nothing of the node is drawn
        bool? Sync(TreeNodeVm n)
        {
            bool? hidden = null;
            if (n.IsElement) hidden = _parts.ContainsKey(n.Element!.Label) ? _hidden.Contains(n.Element.Label) : null;
            else
                foreach (var c in n.Children)
                    if (Sync(c) is { } h) hidden = h && hidden != false;
            n.CanHide = hidden is not null;
            n.IsHidden = hidden == true;
            return hidden;
        }
    }

    // ---------- Toolbar ----------
    /// <summary>On a narrow window the texts under the icons go away.</summary>
    private void Toolbar_SizeChanged(object sender, SizeChangedEventArgs e) => FitToolbar();

    private void FitToolbar() => Look.SetCompact(Toolbar, Toolbar.ActualWidth < (PlanBar.Visibility == Visibility.Visible ? 1350 : 1260));

    private void RightTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, RightTabs) || !IsInitialized) return;
        Look.SetIsActive(ModelsButton, ReferenceEquals(RightTabs.SelectedItem, ModelsTab));
        Look.SetIsActive(DrawingsButton, ReferenceEquals(RightTabs.SelectedItem, DrawingsTab));
    }

    private void NodeCheck_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TreeNodeVm node }) return;
        var labels = node.Elements().Select(el => el.Label).ToList();
        bool allSelected = labels.All(_selection.Contains);
        if (allSelected) foreach (var l in labels) _selection.Remove(l);
        else foreach (var l in labels) _selection.Add(l);
        if (node.IsElement && !allSelected) _focused = node.Element!.Label;
        else if (_focused is { } f && !_selection.Contains(f)) _focused = _selection.Count > 0 ? _selection.Last() : null;
        SelectionChanged();
    }

    private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_syncingTree) return;
        if (e.NewValue is TreeNodeVm { Set: { } set }) { ShowSet(set); return; }
        if (e.NewValue is not TreeNodeVm { IsElement: true } node) return;
        var label = node.Element!.Label;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || IsPicking) Toggle(label);
        else SelectOnly(label);
        ZoomTo(new[] { label });
        if (!IsAligning) RightTabs.SelectedItem = PropertiesTab;
    }

    /// <summary>Updates the tree check boxes from the selection.</summary>
    private void SyncTree()
    {
        _syncingTree = true;
        try
        {
            foreach (var root in _treeRoots) Sync(root);
        }
        finally { _syncingTree = false; }

        bool? Sync(TreeNodeVm n)
        {
            if (n.IsElement)
            {
                n.IsChecked = _selection.Contains(n.Element!.Label);
                return n.IsChecked;
            }
            bool any = false, all = true;
            foreach (var c in n.Children)
            {
                var s = Sync(c);
                if (s != false) any = true;
                if (s != true) all = false;
            }
            n.IsChecked = all && n.Children.Count > 0 ? true : any ? null : false;
            return n.IsChecked;
        }
    }

    private void TreeSearch_TextChanged(object sender, TextChangedEventArgs e) => FilterTree();

    private void FilterTree()
    {
        var q = TreeSearch.Text.Trim();
        foreach (var root in _treeRoots) Filter(root);

        bool Filter(TreeNodeVm n)
        {
            if (n.IsElement)
            {
                n.IsVisible = q.Length == 0
                    || n.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                    || n.Element!.GlobalId.Equals(q, StringComparison.Ordinal)
                    || n.Element.Tag?.Equals(q, StringComparison.OrdinalIgnoreCase) == true;
                return n.IsVisible;
            }
            bool nameMatch = q.Length > 0 && n.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase);
            bool any = false;
            foreach (var c in n.Children)
            {
                if (nameMatch) { ShowAll(c); any = true; }
                else any |= Filter(c);
            }
            n.IsVisible = q.Length == 0 || any || nameMatch;
            n.IsExpanded = q.Length > 0 && n.IsVisible && n.Children.Count > 0;
            return n.IsVisible;
        }

        static void ShowAll(TreeNodeVm n)
        {
            n.IsVisible = true;
            foreach (var c in n.Children) ShowAll(c);
        }
    }

    // ---------- Selection ----------
    private void Viewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _downPos = e.GetPosition(Viewport);
        if (SectionMouseDown(e)) { _downPos = null; return; }
        if (WalkMouseDown(e)) return; // walking: a drag looks around, a click still selects
        if (BoxMouseDown(e) || DrawingMouseDown(e)) { _downPos = null; return; }
        PivotAtMouse(e.GetPosition(Viewport.Viewport)); // a left drag rotates around the point under the mouse
    }

    private void Viewport_MouseUp(object sender, MouseButtonEventArgs e)
    {
        WalkMouseUp();
        if (SectionMouseUp() || BoxMouseUp(e)) { _downPos = null; return; }
        if (_downPos is not { } down) return;
        _downPos = null;
        var up = e.GetPosition(Viewport);
        if ((up - down).Length > 4) return; // it was a rotation, not a click
        if (SectionClick(e.GetPosition(Viewport.Viewport))) return;
        if (_form is not null) { _ = FormClickedIn3DAsync(e.GetPosition(Viewport.Viewport)); return; }
        var pick = Pick(e.GetPosition(Viewport.Viewport));
        int? hit = pick is not null && _labelByModel.TryGetValue(pick.Part, out var under) ? under : null;
        _lastPick = pick is not null && hit is { } picked ? (picked, pick.Point) : null;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || IsPicking)
        {
            if (hit is { } l) Toggle(l);
        }
        else if (hit is { } label) SelectOnly(label);
        else ClearSelection();
        if (hit is not null && !IsAligning) RightTabs.SelectedItem = PropertiesTab;
    }

    /// <summary>The element that was clicked last, and where on it (the pin of a new order goes there).</summary>
    private (int Label, Point3D Point)? _lastPick;

    /// <summary>The element under a point of the 3D view (see ModelView.Picking.cs).</summary>
    private int? HitTest(Point p) => PickLabel(p);

    private void SelectOnly(int label)
    {
        _selection.Clear();
        _selection.Add(label);
        _focused = label;
        SelectionChanged();
    }

    private void Toggle(int label)
    {
        if (_selection.Remove(label))
        {
            if (_focused == label) _focused = _selection.Count > 0 ? _selection.Last() : null;
        }
        else
        {
            _selection.Add(label);
            _focused = label;
        }
        SelectionChanged();
    }

    private void ClearSelection()
    {
        _selection.Clear();
        _focused = null;
        SelectionChanged();
    }

    /// <summary>Replaces (or extends) the selection, e.g. with the result of a parameter filter.</summary>
    internal void SetSelection(IEnumerable<int> labels, bool add = false)
    {
        if (!add) _selection.Clear();
        foreach (var l in labels) _selection.Add(l);
        _focused = _selection.Count == 1 ? _selection.First() : _focused is { } f && _selection.Contains(f) ? f : null;
        SelectionChanged();
    }

    private (int[] Labels, int? Focused) _selectionBefore = (Array.Empty<int>(), null);

    /// <summary>A step for undo when other elements are selected than before.</summary>
    private void RememberSelection()
    {
        var before = _selectionBefore;
        var now = (Labels: _selection.ToArray(), Focused: _focused);
        _selectionBefore = now;
        if (_vm is null || _model is null || IsOrderFormOpen || before.Labels.ToHashSet().SetEquals(now.Labels)) return;
        void Select((int[] Labels, int? Focused) s)
        {
            _selection.Clear();
            _selection.UnionWith(s.Labels);
            _focused = s.Focused;
            SelectionChanged();
        }
        _vm.Undo.PushView(now.Labels.Length == 0 ? "Clear the selection" : $"Select {Look.Count(now.Labels.Length, "element")}", () => Select(before), () => Select(now));
    }

    private void SelectionChanged()
    {
        RememberSelection();
        if (_framed is { } framed && !_selection.Contains(framed)) _framed = null;
        Recolor();
        SyncTree();
        ShowSelection();
        UpdatePickBanner();
        UpdateRotationPoint();
        SyncSteps();
        if (IsSplit)
        {
            SyncPlanChosen();
        }
    }

    /// <summary>Bounds of elements (all shown parts).</summary>
    private Rect3D BoundsOf(IEnumerable<int> labels)
    {
        var box = Rect3D.Empty;
        foreach (var l in labels)
            if (_parts.TryGetValue(l, out var parts))
                foreach (var (m, _) in parts) box.Union(m.Bounds);
        return box;
    }

    private static Point3D Center(Rect3D b) => new(b.X + b.SizeX / 2, b.Y + b.SizeY / 2, b.Z + b.SizeZ / 2);

    /// <summary>
    /// With nothing selected, the view rotates around the point of the model under the mouse (where the drag
    /// starts); away from the model, around the middle of the model. With a selection, around the selection.
    /// </summary>
    private void PivotAtMouse(Point viewportPoint)
    {
        if (_selection.Count > 0 || _model is null) return;
        if (Pick(viewportPoint) is { } hit)
        {
            Viewport.FixedRotationPoint = hit.Point;
            Viewport.FixedRotationPointEnabled = true;
        }
        else UpdateRotationPoint();
    }

    /// <summary>The view rotates around the selected elements, or around the model when nothing is selected.</summary>
    private void UpdateRotationPoint()
    {
        var box = _selection.Count > 0 ? BoundsOf(_selection) : _root.Bounds;
        if (box.IsEmpty)
        {
            Viewport.FixedRotationPointEnabled = false;
            return;
        }
        Viewport.FixedRotationPoint = Center(box);
        Viewport.FixedRotationPointEnabled = true;
    }

    // For tests
    internal Rect3D BoundsOfElement(int label) => BoundsOf(new[] { label });
    internal Point3D? RotationPoint => Viewport.FixedRotationPointEnabled ? Viewport.FixedRotationPoint : null;

    /// <summary>
    /// Space / Fit: zooms to the selected elements; with nothing selected shows the level (plan view) or the whole model.
    /// </summary>
    internal void FitSmart()
    {
        SetLens(inRoom: false);
        if (_selection.Count > 0) ZoomTo(_selection);
        else if (PlanLevel is not null) LookFromAbove();
        else
        {
            var box = _root.Bounds; // the model only, not the plans
            if (box.IsEmpty) Viewport.ZoomExtents(300);
            else Viewport.ZoomExtents(box, 300);
        }
    }

    public void SelectByGuids(IReadOnlyList<string> guids)
    {
        if (_model is null)
        {
            _pendingGuids = guids.ToList(); // the model is still loading
            return;
        }
        var labels = guids.Select(g => _model.ByGlobalId.TryGetValue(g, out var el) ? el.Label : (int?)null)
            .OfType<int>().ToList();
        if (labels.Count == 0)
        {
            Ui.Show(Owner, "The element was not found in the loaded model.", "Model", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        SetSelection(labels);
        _focused = labels[0];
        ShowSelection();
        ZoomTo(labels);
        if (labels.Count < guids.Count)
            StatusText.Text = $"{guids.Count - labels.Count} of the linked elements are not in the loaded model.";
    }

    private void ZoomTo(IEnumerable<int> labels)
    {
        var box = BoundsOf(labels);
        if (box.IsEmpty) return;
        SetLens(inRoom: false);
        const double pad = 0.5;
        box = new Rect3D(box.X - pad, box.Y - pad, box.Z - pad, box.SizeX + 2 * pad, box.SizeY + 2 * pad, box.SizeZ + 2 * pad);
        Viewport.ZoomExtents(box, 400);
    }

    /// <summary>Colours: selected elements blue, elements with open orders by priority; other levels hidden in plan view.</summary>
    private void Recolor()
    {
        if (_model is null) return;
        _alarms = Dashboard.OpenPriorityByElement(_vm?.AllOrders ?? Array.Empty<WorkOrder>());
        foreach (var (label, parts) in _parts) ColorElement(label, parts);
    }

    private Dictionary<string, Priority> _alarms = new();

    private void ColorElement(int label)
    {
        if (_model is not null && _parts.TryGetValue(label, out var parts)) ColorElement(label, parts);
    }

    private void ColorElement(int label, List<(GeometryModel3D Model, Material Base)> parts)
    {
        Material? overrideMat = null;
        _model!.Elements.TryGetValue(label, out var el);
        if (_selection.Contains(label)) overrideMat = SelectedMaterial;
        else if (el is not null && _alarms.TryGetValue(el.GlobalId, out var pr)) overrideMat = AlarmMaterials[pr];
        bool hidden = IsHidden(label);
        bool hover = _hoverLabel == label;
        foreach (var (m, baseMat) in parts)
        {
            // Parts removed by a section or the plan view's view range get no material: WPF does not draw them at
            // all (a transparent material would still hide what is behind it). Cut parts show their inside dark,
            // like a cut in Revit.
            var mat = _clippedOut.Contains(m) || hidden ? null : overrideMat ?? baseMat;
            if (mat is not null && hover) mat = Highlighted(mat);
            var back = mat is not null && _cutModels.Contains(m) ? CutMaterial : mat;
            if (ReferenceEquals(m.Material, mat) && ReferenceEquals(m.BackMaterial, back)) continue;
            m.Material = mat;
            m.BackMaterial = back;
            MarkDirty(m);
        }
    }

    private void OnDataChanged()
    {
        Recolor();
        ApplyRoomNames();
        SetsChanged();
        ShowSelection();
        RefreshPins();
        _ = FillElementPlacesAsync();
        _ = KeepElementParamsAsync();
    }

    // ---------- Properties panel ----------
    private ElementInfo? Focused => _focused is { } l ? _model?.Find(l) : null;

    private void ShowSelection()
    {
        // Several elements
        if (_selection.Count > 1 && _model is not null)
        {
            MultiPanel.Visibility = Visibility.Visible;
            MultiButtons.Visibility = IsPicking ? Visibility.Collapsed : Visibility.Visible;
            MultiText.Text = $"{_selection.Count} elements selected";
            var chosen = _selection.Select(l => _model.Find(l)).OfType<ElementInfo>().ToList();
            var categories = chosen.GroupBy(e => e.Category).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).ToList();
            var levels = chosen.GroupBy(e => e.Storey ?? IfcModel.NoLevel).OrderByDescending(g => g.Count()).ToList();
            MultiSub.Text = (categories.Count == 1 ? categories[0].Key : $"{categories.Count} categories") + " · "
                            + (levels.Count == 1 ? levels[0].Key : $"{levels.Count} levels");
            // One category: how many on each level; several: how many of each
            MultiGroups.ItemsSource = categories.Count == 1
                ? levels.Select(g => new PropertyValue(g.Key, $"{g.Count()} {categories[0].Key.ToLowerInvariant()}")).ToList()
                : categories.Select(g => new PropertyValue(g.Key, g.Count().ToString())).ToList();
        }
        else MultiPanel.Visibility = Visibility.Collapsed;
        SelectedStatus.Text = _selection.Count == 0 ? "" : $"{_selection.Count} selected";

        var el = _selection.Count > 1 ? null : Focused;
        if (el is null || _model is null)
        {
            NoSelectionPanel.Visibility = _selection.Count > 1 ? Visibility.Collapsed : Visibility.Visible;
            SelectionPanel.Visibility = Visibility.Collapsed;
            PropertyGroups.ItemsSource = null;
            _shownGroups = Array.Empty<PropertyGroup>();
            OrdersList.ItemsSource = null;
            DocumentsList.ItemsSource = null;
            return;
        }

        NoSelectionPanel.Visibility = Visibility.Collapsed;
        SelectionPanel.Visibility = Visibility.Visible;
        SingleButtons.Visibility = IsPicking ? Visibility.Collapsed : Visibility.Visible;
        NoRevitNote.Visibility = SummaryOf(el.Label) is { HasRevitParameters: false } ? Visibility.Visible : Visibility.Collapsed;
        ElName.Text = el.DisplayName;
        ElSub.Text = el.Category + (string.IsNullOrEmpty(el.Storey) ? "" : " · " + el.Storey)
                     + (_files.Count > 1 && _files.FirstOrDefault(f => f.Index == ModelSet.IndexOf(el.Label)) is { } mf ? " · " + mf.Info.Name : "");
        IdType.Text = el.IfcType;
        IdGuid.Text = el.GlobalId;
        IdTag.Text = el.Tag ?? "";
        var fmParam = _vm?.FmCodeParameter ?? SettingKeys.DefaultFmCodeParameter;
        FmCodeLabel.Text = $"FM code ({fmParam})";

        var orders = string.IsNullOrEmpty(el.GlobalId) || _vm is null
            ? new List<WorkOrderRow>()
            : _vm.OrdersForElement(el.GlobalId).Select(_vm.Row).ToList();
        OrdersList.ItemsSource = orders;
        NoOrdersText.Visibility = orders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var docs = string.IsNullOrEmpty(el.GlobalId) || _vm is null
            ? new List<DocumentRow>()
            : _vm.Documents.ForElement(el.GlobalId).OrderBy(d => d.FolderName).ThenBy(d => d.Name).ToList();
        DocumentsList.ItemsSource = docs;
        NoDocumentsText.Visibility = docs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LinkDocumentButton.Visibility = IsPicking || string.IsNullOrEmpty(el.GlobalId) ? Visibility.Collapsed : Visibility.Visible;

        try
        {
            var groups = _model.GetProperties(el.Label);
            _shownGroups = groups;
            PropertyGroups.ItemsSource = FilterGroups(groups, PropSearch.Text);
            IdFmCode.Text = FmCodeFrom(groups, fmParam) ?? "";
        }
        catch (Exception)
        {
            _shownGroups = Array.Empty<PropertyGroup>();
            PropertyGroups.ItemsSource = null;
            IdFmCode.Text = "";
        }
    }

    private static string? FmCodeFrom(IEnumerable<PropertyGroup> groups, string parameter) =>
        groups.SelectMany(g => g.Properties).FirstOrDefault(p => string.Equals(p.Name, parameter, StringComparison.OrdinalIgnoreCase))?.Value;

    /// <summary>The value of the FM code parameter of an element (from the index when it is built).</summary>
    private string? FmCodeOf(ElementInfo el)
    {
        var p = _vm?.FmCodeParameter ?? SettingKeys.DefaultFmCodeParameter;
        if (_index is not null) return _index.ValueOf(el.Label, p);
        if (p.Equals(ParameterIndex.TagParam, StringComparison.OrdinalIgnoreCase)) return el.Tag;
        try { return _model is null ? null : FmCodeFrom(_model.GetProperties(el.Label), p); }
        catch (Exception) { return null; }
    }

    private OrderElement ToOrderElement(ElementInfo el) => new()
    {
        Guid = el.GlobalId, Name = el.LongName, FmCode = FmCodeOf(el),
        Level = _rooms.TryGetValue(el.Label, out var r) ? r.Level : null, Room = r.Room,
    };

    internal List<OrderElement> SelectedOrderElements() => _model is null
        ? new()
        : _selection.Select(l => _model.Find(l)).OfType<ElementInfo>()
            .Where(e => !string.IsNullOrEmpty(e.GlobalId)).Select(ToOrderElement).ToList();

    private void NewOrder_Click(object sender, RoutedEventArgs e)
    {
        if (Focused is not { } el) return;
        StartOrderForm(new WorkOrder
        {
            Type = WorkOrderType.Fault,
            Location = el.Storey,
            Equipment = el.DisplayName,
            Elements = { ToOrderElement(el) },
        });
    }

    private void NewOrderForSelection_Click(object sender, RoutedEventArgs e)
    {
        var elements = SelectedOrderElements();
        if (elements.Count == 0 || _model is null) return;
        var levels = _selection.Select(l => _model.Find(l)?.Storey).Where(s => s is not null).Distinct().ToList();
        StartOrderForm(new WorkOrder
        {
            Type = WorkOrderType.Preventive,
            Location = levels.Count == 1 ? levels[0] : null,
            Elements = elements,
        });
    }

    private void LinkOne_Click(object sender, RoutedEventArgs e)
    {
        if (Focused is { } el) LinkToExistingOrder(new List<OrderElement> { ToOrderElement(el) });
    }

    private void LinkSelection_Click(object sender, RoutedEventArgs e) => LinkToExistingOrder(SelectedOrderElements());

    // ---------- Documents of the element ----------
    private void Document_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DocumentInfo d } && _vm is not null) DocumentUi.Open(Owner, _vm, d);
    }

    private void DocumentOpen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DocumentInfo d } && _vm is not null) DocumentUi.Open(Owner, _vm, d);
    }

    private void DocumentShow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DocumentInfo d }) OpenDocumentRequested?.Invoke(d);
    }

    private void DocumentUnlink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: DocumentInfo d } || Focused is not { } el || _vm is null) return;
        d.Elements.RemoveAll(x => x.Guid == el.GlobalId);
        try { _vm.Documents.Save(d); }
        catch (Exception ex) { Ui.Show(Owner, ex.Message, "Documents", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void LinkDocument_Click(object sender, RoutedEventArgs e)
    {
        if (Focused is not { } el || _vm?.Db is null) return;
        var linked = _vm.Documents.ForElement(el.GlobalId).Select(r => r.Document.Id);
        var dlg = new DocumentPickerDialog(_vm, $"Link documents to {el.DisplayName}", linked) { Owner = Owner };
        if (dlg.ShowDialog() != true) return;
        LinkDocuments(el, dlg.Result);
    }

    /// <summary>Links documents to an element (also used by tests).</summary>
    internal int LinkDocuments(ElementInfo el, IEnumerable<DocumentInfo> docs)
    {
        if (_vm is null) return 0;
        var link = ToOrderElement(el);
        var n = 0;
        try
        {
            foreach (var d in docs.ToList()) n += _vm.Documents.LinkElements(d, new[] { link });
            StatusText.Text = $"{Look.Count(n, "document")} linked to {el.DisplayName}.";
        }
        catch (Exception ex) { Ui.Show(Owner, ex.Message, "Documents", MessageBoxButton.OK, MessageBoxImage.Error); }
        return n;
    }

    private void LinkToExistingOrder(List<OrderElement> elements)
    {
        if (_vm?.Db is null || elements.Count == 0) return;
        var what = elements.Count == 1 ? elements[0].Name : $"{elements.Count} elements";
        var dlg = new OrderPickerDialog(_vm.AllOrders, $"Link {what} to:") { Owner = Owner };
        if (dlg.ShowDialog() != true || dlg.Result is not { } order) return;
        try
        {
            var added = _vm.LinkElements(order, elements);
            StatusText.Text = $"{Look.Count(added, "element")} linked to work order {order.Number}.";
        }
        catch (Exception ex)
        {
            Ui.Show(Owner, ex.Message, "Link", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Zoom_Click(object sender, RoutedEventArgs e)
    {
        if (_focused is { } l) ZoomTo(new[] { l });
    }

    private void ZoomSelection_Click(object sender, RoutedEventArgs e) => ZoomTo(_selection);
    private void ClearSelection_Click(object sender, RoutedEventArgs e) => ClearSelection();

    private void Order_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: WorkOrder o } && !IsPicking) OpenOrderRequested?.Invoke(o);
    }

    private void Fit_Click(object sender, RoutedEventArgs e) => FitSmart();

    private void ShowGrids_Changed(object sender, RoutedEventArgs e)
    {
        if (ShowGridsBox.IsChecked == true)
        {
            if (!_root.Children.Contains(_grids)) _root.Children.Add(_grids);
        }
        else _root.Children.Remove(_grids);
        SyncDisplayLayers();
    }

    private void ShowSpaces_Changed(object sender, RoutedEventArgs e)
    {
        if (ShowSpacesBox.IsChecked == true)
        {
            if (!_root.Children.Contains(_spaces)) _root.Children.Add(_spaces);
        }
        else _root.Children.Remove(_spaces);
        SyncDisplayLayers();
        RefreshEdges();
    }

    // ---------- FM code ----------
    private async void FmCodeParam_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.Db is null) return;
        var index = await EnsureIndexAsync();
        var suggestions = index?.Parameters ?? new[] { SettingKeys.DefaultFmCodeParameter, ParameterIndex.TagParam };
        var dlg = new TextPromptDialog("FM code parameter",
            "Which parameter identifies an element for maintenance (e.g. Mark or an asset code)? " +
            "If an element gets a new GlobalId after a new export from Revit, its work orders are linked again by this value.",
            _vm.FmCodeParameter, suggestions) { Owner = Owner };
        if (dlg.ShowDialog() != true) return;
        _vm.FmCodeParameter = dlg.Value;
        ShowSelection();
    }

    /// <summary>
    /// After a new export from Revit some GlobalIds may change. Links to elements that are no longer
    /// in the model are moved to the element with the same FM code.
    /// </summary>
    private async Task RelinkStaleElementsAsync()
    {
        if (_vm is null || _model is null) return;
        var model = _model;
        bool stale = _vm.AllOrders.SelectMany(o => o.Elements).Concat(_vm.SelectionSets.SelectMany(s => s.Elements))
            .Any(e => !string.IsNullOrEmpty(e.FmCode) && !model.ByGlobalId.ContainsKey(e.Guid));
        if (!stale) return;
        var index = await EnsureIndexAsync();
        if (index is null || !ReferenceEquals(model, _model)) return;

        var param = _vm.FmCodeParameter;
        var byCode = new Dictionary<string, string>(StringComparer.Ordinal);
        var duplicates = new HashSet<string>();
        foreach (var el in model.Elements.Values)
        {
            var code = index.ValueOf(el.Label, param);
            if (string.IsNullOrEmpty(code)) continue;
            if (!byCode.TryAdd(code, el.GlobalId)) duplicates.Add(code);
        }
        foreach (var d in duplicates) byCode.Remove(d); // an ambiguous code must not move links
        var n = _vm.RelinkByFmCode(model.ByGlobalId.Keys.ToHashSet(), byCode);
        if (n > 0) StatusText.Text += $" · {Look.Count(n, "order link")} updated by FM code";
    }

    // ---------- Select by parameters ----------
    private Task<ParameterIndex?> EnsureIndexAsync()
    {
        if (_index is not null) return Task.FromResult<ParameterIndex?>(_index);
        if (_model is null) return Task.FromResult<ParameterIndex?>(null);
        if (_indexTask is not null) return _indexTask;
        var model = _model;
        var status = StatusText.Text;
        StatusText.Text = "Reading parameters of all elements…";
        _indexTask = Task.Run(() => (ParameterIndex?)ParameterIndex.Build(model)).ContinueWith(t =>
        {
            StatusText.Text = status;
            if (!ReferenceEquals(model, _model)) return null;
            _index = t.IsCompletedSuccessfully ? t.Result : null;
            _indexTask = null;
            return _index;
        }, TaskScheduler.FromCurrentSynchronizationContext());
        return _indexTask;
    }

    private async void Filter_Click(object sender, RoutedEventArgs e)
    {
        if (_model is null || _vm is null)
        {
            Ui.Show(Owner, "Load a model first.", "Select by parameters", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Mouse.OverrideCursor = Cursors.Wait;
        ParameterIndex? index;
        try { index = await EnsureIndexAsync(); }
        finally { Mouse.OverrideCursor = null; }
        if (index is null) return;

        var dlg = new FilterDialog(index, _lastFilter, _vm.SavedFilters, list => _vm.SavedFilters = list) { Owner = Owner };
        if (dlg.ShowDialog() != true) return;
        _lastFilter = dlg.LastFilter;
        SetSelection(dlg.Result, dlg.AddToSelection);
        ZoomTo(_selection);
        StatusText.Text = $"{Look.Count(dlg.Result.Count, "element")} found with {(_lastFilter.MatchAll ? "all" : "any")} of: " +
                          string.Join("; ", _lastFilter.Conditions);
    }

    /// <summary>Selects elements by a filter without the dialog (used by tests).</summary>
    internal async Task<int> SelectByFilterAsync(ElementFilter filter)
    {
        var index = await EnsureIndexAsync();
        if (index is null) return 0;
        var labels = index.Select(filter);
        SetSelection(labels);
        return labels.Count;
    }

    // ---------- Pick mode ----------

    /// <summary>
    /// Lets the user select elements for an order that is being edited. <paramref name="done"/> gets
    /// the elements to link (or null if cancelled).
    /// </summary>
    public void StartPicking(WorkOrder draft, Action<List<OrderElement>?> done)
    {
        if (IsOrderFormOpen) CloseOrderForm();
        _pickDone = done;
        _pickDraft = draft;
        // Start from the elements the order already has
        var labels = _model is null ? new List<int>()
            : draft.Elements.Select(e => _model.ByGlobalId.TryGetValue(e.Guid, out var el) ? el.Label : (int?)null).OfType<int>().ToList();
        PickBanner.Visibility = Visibility.Visible;
        SetSelection(labels);
        if (labels.Count > 0) ZoomTo(labels);
    }

    private void UpdatePickBanner()
    {
        if (!IsPicking) return;
        var title = string.IsNullOrWhiteSpace(_pickDraft?.Title) ? "the new order" : $"\"{_pickDraft!.Title}\"";
        PickText.Text = $"Selecting elements for {title}. Click elements (no Ctrl needed), tick them in the tree, or use Select (by parameters).";
        PickDoneButton.Content = $"Done ({_selection.Count})";
    }

    private void PickDone_Click(object sender, RoutedEventArgs e) => FinishPicking(accept: true);
    private void PickCancel_Click(object sender, RoutedEventArgs e) => FinishPicking(accept: false);

    internal void FinishPicking(bool accept)
    {
        var done = _pickDone;
        var draft = _pickDraft;
        if (done is null) return;
        _pickDone = null;
        _pickDraft = null;
        PickBanner.Visibility = Visibility.Collapsed;

        List<OrderElement>? result = null;
        if (accept && draft is not null)
        {
            // Elements not in the loaded model (e.g. from another model) are kept as they are.
            result = draft.Elements.Where(e => _model?.ByGlobalId.ContainsKey(e.Guid) != true).ToList();
            foreach (var e in SelectedOrderElements())
            {
                var existing = draft.Elements.FirstOrDefault(x => x.Guid == e.Guid);
                result.Add(existing ?? e);
            }
        }
        ShowSelection();
        done(result);
    }
}

/// <summary>An IProgress that always reports on the UI thread (independent of the SynchronizationContext).</summary>
internal sealed class DispatcherProgress(Action<int> action, System.Windows.Threading.Dispatcher dispatcher) : IProgress<int>
{
    private int _last = -1;

    public void Report(int value)
    {
        if (Interlocked.Exchange(ref _last, value) == value) return;
        dispatcher.BeginInvoke(action, value);
    }
}

/// <summary>How long each phase of opening a model took (shown as the tooltip of the status line).</summary>
internal sealed class LoadTimings
{
    public TimeSpan ReadFile, CacheRead, Geometry, Convert, Background, Show, Total, CacheWrite, Edges;
    public bool FromCache;
    public int Elements, Meshes;

    private static string S(TimeSpan t) => $"{t.TotalSeconds:0.0} s";

    public override string ToString() =>
        $"Reading the IFC file: {S(ReadFile)}\n" +
        (FromCache ? $"3D geometry: read from the saved file in {S(CacheRead)}\n"
                   : $"3D geometry: created in {S(Geometry)} (saved for the next time{(CacheWrite > TimeSpan.Zero ? $" in {S(CacheWrite)}" : "")})\n") +
        $"Preparing the view: {S(Convert)} + {S(Show)}\n" +
        $"Total: {S(Total)} · {Elements} elements, {Meshes} meshes" +
        (Edges > TimeSpan.Zero ? $"\nEdges (in the background): {S(Edges)}" : "");
}
