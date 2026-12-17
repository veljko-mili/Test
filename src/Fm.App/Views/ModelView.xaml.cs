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

/// <summary>3D prikaz IFC modela sa stablom elemenata, svojstvima i vezom ka nalozima.</summary>
public partial class ModelView : UserControl
{
    private MainViewModel? _vm;
    private IfcModel? _model;
    private string? _loadedPath;
    private string? _pendingGuid;
    private int? _selected;
    private Point? _downPos;
    private CancellationTokenSource? _loadCts;

    private readonly Model3DGroup _opaque = new();
    private readonly Model3DGroup _transparent = new();
    private readonly Model3DGroup _spaces = new();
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

    /// <summary>Korisnik je kliknuo postojeći nalog elementa.</summary>
    public event Action<WorkOrder>? OpenOrderRequested;
    /// <summary>Novi nalog, popunjen podacima izabranog elementa.</summary>
    public event Action<WorkOrder>? NewOrderRequested;
    /// <summary>Novi preventivni plan, popunjen podacima izabranog elementa.</summary>
    public event Action<MaintenancePlan>? NewPlanRequested;

    // Za testove
    internal bool IsModelLoaded => _model is not null;
    internal int MeshCount => _labelByModel.Count;
    internal IfcModel? LoadedModel => _model;

    public ModelView()
    {
        InitializeComponent();
        _root.Children.Add(_opaque);
        _root.Children.Add(_transparent); // providni elementi se crtaju posle neprovidnih
        SceneRoot.Content = _root;
    }

    public void Attach(MainViewModel vm)
    {
        _vm = vm;
        vm.DataChanged += OnDataChanged;
    }

    private static Material Solid(Color c)
    {
        var m = new DiffuseMaterial(new SolidColorBrush(c));
        m.Freeze();
        return m;
    }

    // ---------- Učitavanje ----------

    /// <summary>Učitava model projekta ako već nije učitan.</summary>
    public async Task EnsureLoadedAsync()
    {
        var path = _vm?.ModelPath;
        if (path is null)
        {
            Clear();
            StatusText.Text = _vm?.HasProject == true ? "Projekat još nema model." : "";
            return;
        }
        if (string.Equals(path, _loadedPath, StringComparison.OrdinalIgnoreCase)) return;
        if (!File.Exists(path))
        {
            Clear();
            StatusText.Text = $"Model nije pronađen: {path}";
            return;
        }
        await LoadAsync(path);
    }

    private async void LoadIfc_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.HasProject != true)
        {
            Ui.Show(Window.GetWindow(this), "Prvo otvori ili napravi projekat.", "Model", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new OpenFileDialog { Filter = "IFC model (*.ifc)|*.ifc", Title = "Izaberi IFC model eksportovan iz Revita" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

        string path;
        try { path = _vm.ImportModel(dlg.FileName); }
        catch (Exception ex)
        {
            Ui.Show(Window.GetWindow(this), "Model nije mogao da se kopira u projekat:\n" + ex.Message, "Model", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        _loadedPath = null;
        await LoadAsync(path);
    }

    private async Task LoadAsync(string path)
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        Clear();
        EmptyText.Visibility = Visibility.Collapsed;
        StatusText.Text = $"Učitavam {Path.GetFileName(path)}…";
        Progress.Value = 0;
        Progress.Visibility = Visibility.Visible;
        // Napredak se javlja iz pozadinske niti – traku ažuriramo preko Dispatcher-a
        var dispatcher = Dispatcher;
        IProgress<int> report = new DispatcherProgress(p => Progress.Value = p, dispatcher);
        var sw = Stopwatch.StartNew();

        try
        {
            string logPath = path + ".3d-log.txt";
            var (model, meshes, geometryError, skipped) = await Task.Run(() =>
            {
                var m = IfcModel.Open(path, p => report.Report(Math.Clamp(p, 0, 100) / 5));
                var list = new List<(ElementMesh Mesh, MeshGeometry3D Geometry)>();
                string? error = null;
                int skippedShapes = 0;
                try
                {
                    var geo = GeometryBuilder.Build(m, p => report.Report(20 + p * 4 / 5), cts.Token, logPath);
                    skippedShapes = geo.SkippedShapes;
                    foreach (var em in geo.Meshes) list.Add((em, ToWpf(em)));
                    if (list.Count == 0) error = "The model contains no 3D geometry.";
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { error = ex.Message; }
                return (m, list, error, skippedShapes);
            }, cts.Token);

            if (cts.IsCancellationRequested) { model.Dispose(); return; }

            _model?.Dispose();
            _model = model;
            _loadedPath = path;

            foreach (var (em, geometry) in meshes)
            {
                var mat = MaterialFor(em);
                var gm = new GeometryModel3D(geometry, mat) { BackMaterial = mat };
                var group = em.IfcType == "IFCSPACE" ? _spaces : em.A < 0.99f ? _transparent : _opaque;
                group.Children.Add(gm);
                _labelByModel[gm] = em.Label;
                if (!_parts.TryGetValue(em.Label, out var list)) _parts[em.Label] = list = new();
                list.Add((gm, mat));
            }

            Tree.ItemsSource = model.Tree;
            Recolor();
            Viewport.ZoomExtents(0);

            StatusText.Text = $"{Path.GetFileName(path)} · {model.Elements.Count} elemenata · {sw.Elapsed.TotalSeconds:0.0} s";
            if (skipped > 0)
                StatusText.Text += $" · 3D: {skipped} shapes skipped (see {Path.GetFileName(logPath)})";
            if (geometryError is not null)
            {
                StatusText.Text += " · 3D not available";
                Ui.Show(Window.GetWindow(this),
                    "The element tree and properties are loaded, but the 3D geometry could not be created:\n"
                    + geometryError + (File.Exists(logPath) ? "\n\nDetails: " + logPath : ""),
                    "Model", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            if (_pendingGuid is { } g)
            {
                _pendingGuid = null;
                SelectByGuid(g);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText.Text = "Greška pri učitavanju modela.";
            EmptyText.Visibility = Visibility.Visible;
            Ui.Show(Window.GetWindow(this), "IFC model nije mogao da se učita:\n" + ex.Message, "Model", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts)) Progress.Visibility = Visibility.Collapsed;
        }
    }

    private static MeshGeometry3D ToWpf(ElementMesh m)
    {
        int n = m.Positions.Length / 3;
        var pos = new Point3DCollection(n);
        var nor = new Vector3DCollection(n);
        for (int i = 0; i < n; i++)
        {
            pos.Add(new Point3D(m.Positions[i * 3], m.Positions[i * 3 + 1], m.Positions[i * 3 + 2]));
            nor.Add(new Vector3D(m.Normals[i * 3], m.Normals[i * 3 + 1], m.Normals[i * 3 + 2]));
        }
        var mesh = new MeshGeometry3D { Positions = pos, Normals = nor, TriangleIndices = new Int32Collection(m.Indices) };
        mesh.Freeze(); // pravljeno u pozadinskoj niti – zamrznuto može da se koristi u UI niti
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
        _opaque.Children.Clear();
        _transparent.Children.Clear();
        _spaces.Children.Clear();
        _labelByModel.Clear();
        _parts.Clear();
        _selected = null;
        Tree.ItemsSource = null;
        TreeSearch.Text = "";
        _model?.Dispose();
        _model = null;
        _loadedPath = null;
        EmptyText.Visibility = Visibility.Visible;
        ShowProperties(null);
    }

    // ---------- Izbor elementa ----------
    private void Viewport_MouseDown(object sender, MouseButtonEventArgs e) => _downPos = e.GetPosition(Viewport);

    private void Viewport_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_downPos is not { } down) return;
        _downPos = null;
        var up = e.GetPosition(Viewport);
        if ((up - down).Length > 4) return; // bila je rotacija, ne klik
        Select(HitTest(e.GetPosition(Viewport.Viewport)), zoom: false);
    }

    private int? HitTest(Point p)
    {
        int? found = null;
        VisualTreeHelper.HitTest(Viewport.Viewport, null, r =>
        {
            if (r is RayMeshGeometry3DHitTestResult rm && rm.ModelHit is GeometryModel3D gm && _labelByModel.TryGetValue(gm, out var label))
            {
                found = label;
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(p));
        return found;
    }

    private void Select(int? label, bool zoom)
    {
        _selected = label;
        Recolor();
        ShowProperties(label);
        if (zoom && label is { } l) ZoomTo(l);
    }

    public void SelectByGuid(string guid)
    {
        if (_model is null)
        {
            _pendingGuid = guid; // model se još učitava
            return;
        }
        if (_model.ByGlobalId.TryGetValue(guid, out var el)) Select(el.Label, zoom: true);
        else Ui.Show(Window.GetWindow(this), "Element nije pronađen u trenutno učitanom modelu.", "Model", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ZoomTo(int label)
    {
        if (!_parts.TryGetValue(label, out var parts) || parts.Count == 0) return;
        var box = Rect3D.Empty;
        foreach (var (m, _) in parts) box.Union(m.Bounds);
        if (box.IsEmpty) return;
        const double pad = 0.5;
        box = new Rect3D(box.X - pad, box.Y - pad, box.Z - pad, box.SizeX + 2 * pad, box.SizeY + 2 * pad, box.SizeZ + 2 * pad);
        Viewport.ZoomExtents(box, 400);
    }

    private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is ElementInfo el) Select(el.Label, zoom: true);
    }

    /// <summary>Boje: izabrani element plavo, elementi sa otvorenim nalozima po prioritetu.</summary>
    private void Recolor()
    {
        if (_model is null) return;
        var alarms = Dashboard.OpenPriorityByElement(_vm?.AllOrders ?? Array.Empty<WorkOrder>());
        foreach (var (label, parts) in _parts)
        {
            Material? overrideMat = null;
            if (label == _selected) overrideMat = SelectedMaterial;
            else if (_model.Elements.TryGetValue(label, out var el) && alarms.TryGetValue(el.GlobalId, out var pr)) overrideMat = AlarmMaterials[pr];
            foreach (var (m, baseMat) in parts)
            {
                var mat = overrideMat ?? baseMat;
                if (!ReferenceEquals(m.Material, mat)) { m.Material = mat; m.BackMaterial = mat; }
            }
        }
    }

    private void OnDataChanged()
    {
        Recolor();
        if (_selected is { } s) ShowProperties(s);
    }

    // ---------- Panel sa svojstvima ----------
    private ElementInfo? Current => _selected is { } l ? _model?.Find(l) : null;

    private void ShowProperties(int? label)
    {
        var el = label is { } l ? _model?.Find(l) : null;
        if (el is null || _model is null)
        {
            NoSelectionText.Visibility = Visibility.Visible;
            SelectionPanel.Visibility = Visibility.Collapsed;
            PropertyGroups.ItemsSource = null;
            OrdersList.ItemsSource = null;
            return;
        }

        NoSelectionText.Visibility = Visibility.Collapsed;
        SelectionPanel.Visibility = Visibility.Visible;
        ElName.Text = el.DisplayName;
        ElSub.Text = el.Category + (string.IsNullOrEmpty(el.Storey) ? "" : " · " + el.Storey);
        IdType.Text = el.IfcType;
        IdGuid.Text = el.GlobalId;
        IdTag.Text = el.Tag ?? "";

        var orders = string.IsNullOrEmpty(el.GlobalId) || _vm is null
            ? new List<WorkOrderRow>()
            : _vm.OrdersForElement(el.GlobalId).Select(o => new WorkOrderRow(o, MainViewModel.Today)).ToList();
        OrdersList.ItemsSource = orders;
        NoOrdersText.Visibility = orders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        try { PropertyGroups.ItemsSource = _model.GetProperties(el.Label); }
        catch (Exception) { PropertyGroups.ItemsSource = null; }
    }

    private void NewOrder_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } el) return;
        NewOrderRequested?.Invoke(new WorkOrder
        {
            Type = WorkOrderType.Fault,
            Location = el.Storey,
            Equipment = el.DisplayName,
            ElementGuid = el.GlobalId,
            ElementName = el.LongName,
        });
    }

    private void NewPlan_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } el) return;
        NewPlanRequested?.Invoke(new MaintenancePlan
        {
            Location = el.Storey,
            Equipment = el.DisplayName,
            ElementGuid = el.GlobalId,
            ElementName = el.LongName,
        });
    }

    private void Zoom_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is { } l) ZoomTo(l);
    }

    private void Order_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: WorkOrder o }) OpenOrderRequested?.Invoke(o);
    }

    private void Fit_Click(object sender, RoutedEventArgs e) => Viewport.ZoomExtents(300);

    private void ShowSpaces_Changed(object sender, RoutedEventArgs e)
    {
        if (ShowSpacesBox.IsChecked == true)
        {
            if (!_root.Children.Contains(_spaces)) _root.Children.Add(_spaces);
        }
        else _root.Children.Remove(_spaces);
    }

    // ---------- Pretraga stabla ----------
    private void TreeSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_model is null) return;
        var q = TreeSearch.Text.Trim();
        if (q.Length == 0)
        {
            Tree.Resources.Remove(typeof(TreeViewItem));
            Tree.ItemsSource = _model.Tree;
            return;
        }

        var filtered = new List<StoreyNode>();
        foreach (var s in _model.Tree)
        {
            var node = new StoreyNode { Name = s.Name, Elevation = s.Elevation };
            foreach (var c in s.Categories)
            {
                var match = c.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                    ? c.Elements
                    : c.Elements.Where(el => el.DisplayName.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                                          || el.GlobalId.Equals(q, StringComparison.Ordinal)).ToList();
                if (match.Count == 0) continue;
                var cat = new CategoryNode { Name = c.Name };
                cat.Elements.AddRange(match);
                node.Categories.Add(cat);
            }
            if (node.Categories.Count > 0) filtered.Add(node);
        }

        // Pri pretrazi sve grane su otvorene
        var expand = new Style(typeof(TreeViewItem));
        expand.Setters.Add(new Setter(TreeViewItem.IsExpandedProperty, true));
        Tree.Resources[typeof(TreeViewItem)] = expand;
        Tree.ItemsSource = filtered;
    }
}

/// <summary>IProgress koji uvek prosleđuje vrednost UI niti (ne zavisi od SynchronizationContext-a).</summary>
internal sealed class DispatcherProgress(Action<int> action, System.Windows.Threading.Dispatcher dispatcher) : IProgress<int>
{
    private int _last = -1;

    public void Report(int value)
    {
        if (Interlocked.Exchange(ref _last, value) == value) return;
        dispatcher.BeginInvoke(action, value);
    }
}
