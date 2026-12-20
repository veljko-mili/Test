using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Fm.Core;

namespace Fm.App.ViewModels;

public sealed record Option<T>(T Value, string Text)
{
    public override string ToString() => Text;
}

/// <summary>A row in the work order tables (display texts).</summary>
public sealed class WorkOrderRow
{
    public WorkOrderRow(WorkOrder o, DateTime today)
    {
        Order = o;
        IsOverdue = o.IsOverdue(today);
        if (o.DueDate is { } d && o.IsOpen)
        {
            var days = (d.Date - today.Date).Days;
            WhenText = days < 0 ? $"{-days} d late" : days == 0 ? "Today" : $"In {days} d";
        }
    }

    public WorkOrder Order { get; }
    public int Number => Order.Number;
    public string Title => Order.Title;
    public string TypeText => Labels.Of(Order.Type);
    public string PriorityText => Labels.Of(Order.Priority);
    public Priority Priority => Order.Priority;
    public string StatusText => Labels.Of(Order.Status);
    public bool IsDone => !Order.IsOpen;
    public bool IsOverdue { get; }
    public string? Location => Order.Location;
    public string? Equipment => Order.Equipment;
    public DateTime? DueDate => Order.DueDate;
    public string WhenText { get; } = "";
    public string? Assignee => Order.AssigneeText;
    public decimal? Cost => Order.Cost;
    public string RepeatText => Order.Recurrence.IsSet ? "↻ " + Order.Recurrence : "";
    public string ModelText => Order.Elements.Count switch { 0 => "", 1 => "🧊", var n => $"🧊 {n}" };
}

/// <summary>A filter choice for the assignee drop-down on the orders tab.</summary>
public sealed record AssigneeFilter(string Text, long? CompanyId, long? PersonId, bool Unassigned = false)
{
    public static readonly AssigneeFilter All = new("Everyone", null, null);
    public override string ToString() => Text;

    public bool Matches(WorkOrder o) =>
        Unassigned ? o.CompanyId is null
        : PersonId is { } p ? o.PersonId == p
        : CompanyId is not { } c || o.CompanyId == c;
}

public partial class MainViewModel : ObservableObject
{
    public const string AppName = "FM Maintenance";

    private List<WorkOrder> _orders = new();

    public ProjectDatabase? Db { get; private set; }

    [ObservableProperty] private string _windowTitle = AppName;
    [ObservableProperty] private bool _hasProject;
    [ObservableProperty] private DashboardStats _stats = new(0, 0, 0, 0, 0, 0m);
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private Option<int> _statusFilter;
    [ObservableProperty] private AssigneeFilter _assigneeFilter = AssigneeFilter.All;

    private const int FilterOpen = -2, FilterAll = -1, FilterRecurring = -3;

    public ObservableCollection<WorkOrderRow> Orders { get; } = new();
    public ObservableCollection<WorkOrderRow> UrgentOrders { get; } = new();
    public ObservableCollection<WorkOrderRow> UpcomingRecurring { get; } = new();
    public ObservableCollection<AssigneeFilter> AssigneeFilters { get; } = new() { AssigneeFilter.All };

    public PeopleViewModel People { get; }
    public DocumentsViewModel Documents { get; }

    public IReadOnlyList<Option<int>> StatusFilters { get; } =
        new[] { new Option<int>(FilterOpen, "Open"), new Option<int>(FilterAll, "All"), new Option<int>(FilterRecurring, "Recurring (open)") }
        .Concat(Enum.GetValues<WorkOrderStatus>().Select(s => new Option<int>((int)s, Labels.Of(s))))
        .ToList();

    /// <summary>Raised after every change of orders, companies or people (e.g. to recolour the 3D model).</summary>
    public event Action? DataChanged;

    public MainViewModel()
    {
        _statusFilter = StatusFilters[0];
        People = new PeopleViewModel(this);
        Documents = new DocumentsViewModel(this);
    }

    public IReadOnlyList<WorkOrder> AllOrders => _orders;
    public IReadOnlyList<Company> Companies { get; private set; } = Array.Empty<Company>();
    public IReadOnlyList<Person> AllPeople { get; private set; } = Array.Empty<Person>();
    public static DateTime Today => DateTime.Today;

    partial void OnSearchChanged(string value) => ApplyOrderFilter();
    partial void OnStatusFilterChanged(Option<int> value) => ApplyOrderFilter();
    partial void OnAssigneeFilterChanged(AssigneeFilter value) => ApplyOrderFilter();

    // ---------- Project ----------
    public void OpenProject(string path)
    {
        var db = ProjectDatabase.Open(path);
        Db?.Dispose();
        Db = db;
        HasProject = true;
        WindowTitle = $"{db.ProjectName} – {AppName}";
        AppSettings.LastProject = db.FilePath;
        AppSettings.RecentProjects.Touch(db.FilePath);
        Refresh();
    }

    public void CloseProject()
    {
        Db?.Dispose();
        Db = null;
        HasProject = false;
        WindowTitle = AppName;
        _orders.Clear();
        Refresh();
    }

    /// <summary>The project's models, shown together in the 3D view (in the order they were added).</summary>
    public List<ModelInfo> Models => Db?.GetModels() ?? new();
    /// <summary>The first model (most projects have one).</summary>
    public ModelInfo? CurrentModel => Models.FirstOrDefault();
    public string? ModelPath => ProjectPath(CurrentModel?.Path);
    public const int KeptModelVersions = 3;

    /// <summary>Resolves a path stored relative to the project folder.</summary>
    public string? ProjectPath(string? rel)
    {
        if (Db is null || string.IsNullOrEmpty(rel)) return null;
        return Path.IsPathRooted(rel) ? rel : Path.GetFullPath(Path.Combine(Db.ProjectFolder, rel));
    }

    /// <summary>Copies a file into a sub-folder of the project and returns the new path.</summary>
    public string CopyIntoProject(string sourcePath, string subFolder)
    {
        if (Db is null) throw new InvalidOperationException("No project is open.");
        var folder = Path.Combine(Db.ProjectFolder, subFolder);
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, Path.GetFileName(sourcePath));
        if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            File.Copy(sourcePath, target, overwrite: true);
        return target;
    }

    /// <summary>The model whose current file has this name (a new export of it would replace its file).</summary>
    public ModelInfo? ModelWithFileName(string fileName) => Models.FirstOrDefault(m =>
        string.Equals(ExportName(m.Path), ExportName(fileName), StringComparison.OrdinalIgnoreCase));

    /// <summary>The file name of an export, without the date an earlier version carries (20240131-120000_name.ifc).</summary>
    private static string ExportName(string path)
    {
        var name = Path.GetFileName(path);
        return name.Length > 16 && name[8] == '-' && name[15] == '_' && name[..8].All(char.IsDigit) ? name[16..] : name;
    }

    /// <summary>Copies an IFC file into the project's Models folder and adds it as a model of the project.</summary>
    public ModelInfo ImportModel(string sourcePath)
    {
        if (Db is null) throw new InvalidOperationException("No project is open.");
        if (ModelWithFileName(sourcePath) is { } same)
            throw new InvalidOperationException($"The model \"{same.Name}\" already uses a file with this name. Use Update on that model to load a new export of it.");
        if (Models.Count >= Fm.Ifc.ModelSet.MaxModels)
            throw new InvalidOperationException($"A project can show at most {Fm.Ifc.ModelSet.MaxModels} models.");
        var target = CopyIntoProject(sourcePath, "Models");
        var now = DateTime.Now;
        var m = new ModelInfo
        {
            AddedAt = now,
            UpdatedAt = now,
            Path = Path.GetRelativePath(Db.ProjectFolder, target),
            Name = Path.GetFileNameWithoutExtension(target),
        };
        return Db.SaveModel(m);
    }

    /// <summary>
    /// Replaces a model's file with a new export. The current file is kept in Models/versions (the newest
    /// <see cref="KeptModelVersions"/> are kept) so the update can be undone.
    /// </summary>
    public string UpdateModel(ModelInfo m, string sourcePath)
    {
        var current = ProjectPath(m.Path);
        if (current is not null && string.Equals(Path.GetFullPath(sourcePath), current, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("This is the file the project already uses. Choose the new export from Revit.");
        if (ModelWithFileName(sourcePath) is { } other && other.Id != m.Id)
            throw new InvalidOperationException($"The model \"{other.Name}\" already uses a file with this name.");
        var now = DateTime.Now;
        ArchiveCurrentModel(m, now);
        var target = CopyIntoProject(sourcePath, "Models");
        m.Path = Path.GetRelativePath(Db!.ProjectFolder, target);
        m.UpdatedAt = now;
        Db.SaveModel(m);
        PruneModelVersions(m);
        return target;
    }

    public string UpdateModel(string sourcePath) =>
        UpdateModel(CurrentModel ?? throw new InvalidOperationException("The project has no model to update."), sourcePath);

    /// <summary>Goes back to an earlier file of the model; the current one becomes a version.</summary>
    public string RestoreModelVersion(ModelInfo m, ModelVersion version)
    {
        var file = ProjectPath(version.Path);
        if (file is null || !File.Exists(file)) throw new FileNotFoundException("The file of this version is missing.", file);
        var now = DateTime.Now;
        ArchiveCurrentModel(m, now);
        Db!.DeleteModelVersion(version.Id);
        m.Path = version.Path;
        m.UpdatedAt = now;
        Db.SaveModel(m);
        PruneModelVersions(m);
        return file;
    }

    public string RestoreModelVersion(ModelVersion version) =>
        RestoreModelVersion(Models.FirstOrDefault(m => m.Id == version.ModelId) ?? throw new InvalidOperationException("The project has no model."), version);

    public List<ModelVersion> ModelVersions(ModelInfo m) => Db?.GetModelVersions(m.Id) ?? new();
    public List<ModelVersion> ModelVersions() => CurrentModel is { } m ? ModelVersions(m) : new();

    /// <summary>Removes a model from the project (its files stay in the Models folder).</summary>
    public void RemoveModel(ModelInfo m) => Db?.DeleteModel(m.Id);

    /// <summary>Shows or hides a model in the 3D view (remembered in the project).</summary>
    public void SetModelVisible(ModelInfo m, bool visible)
    {
        if (Db is null || m.Visible == visible) return;
        m.Visible = visible;
        Db.SaveModel(m);
    }

    private void ArchiveCurrentModel(ModelInfo m, DateTime now)
    {
        var current = ProjectPath(m.Path);
        if (current is null || !File.Exists(current)) return;
        var folder = Path.Combine(Db!.ProjectFolder, "Models", "versions");
        Directory.CreateDirectory(folder);
        var name = Path.GetFileName(current);
        name = ExportName(name); // files restored from versions already carry a date prefix: replace it
        var archived = Path.Combine(folder, $"{m.UpdatedAt:yyyyMMdd-HHmmss}_{name}");
        if (!string.Equals(Path.GetFullPath(current), Path.GetFullPath(archived), StringComparison.OrdinalIgnoreCase))
            File.Move(current, archived, overwrite: true);
        DeleteQuietly(current + ".3d-log.txt");
        DeleteQuietly(current + Fm.Ifc.GeometryCache.Extension); // the 3D cache of an old version is not kept
        Db.AddModelVersion(new ModelVersion
        {
            ModelId = m.Id,
            Path = Path.GetRelativePath(Db.ProjectFolder, archived),
            LoadedAt = m.UpdatedAt,
            ReplacedAt = now,
        });
    }

    private void PruneModelVersions(ModelInfo m)
    {
        foreach (var old in Db!.PruneModelVersions(m.Id, KeptModelVersions))
            if (ProjectPath(old.Path) is { } f && !Models.Any(x => string.Equals(f, ProjectPath(x.Path), StringComparison.OrdinalIgnoreCase)))
            {
                DeleteQuietly(f);
                DeleteQuietly(f + Fm.Ifc.GeometryCache.Extension);
            }
    }

    private static void DeleteQuietly(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>The parameter used as FM code (default "Mark").</summary>
    public string FmCodeParameter
    {
        get => Db?.GetSetting(SettingKeys.FmCodeParameter) is { Length: > 0 } p ? p : SettingKeys.DefaultFmCodeParameter;
        set => Db?.SetSetting(SettingKeys.FmCodeParameter, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    public List<ElementFilter> SavedFilters
    {
        get => ElementFilter.Deserialize(Db?.GetSetting(SettingKeys.SavedFilters));
        set => Db?.SetSetting(SettingKeys.SavedFilters, value.Count == 0 ? null : ElementFilter.Serialize(value));
    }

    // ---------- Data ----------
    public void Refresh()
    {
        _orders = Db?.GetWorkOrders() ?? new List<WorkOrder>();
        Companies = Db?.GetCompanies() ?? new List<Company>();
        AllPeople = Db?.GetPeople() ?? new List<Person>();
        var today = Today;

        Stats = Dashboard.Compute(_orders, today);
        Reset(UrgentOrders, Dashboard.UrgentOrOverdue(_orders, today).Select(o => new WorkOrderRow(o, today)));
        Reset(UpcomingRecurring, Dashboard.UpcomingRecurring(_orders, today, 30).Select(o => new WorkOrderRow(o, today)));
        RebuildAssigneeFilters();
        ApplyOrderFilter();
        People.Refresh();
        Documents.Refresh();
        OnPropertyChanged(nameof(KnownLocations));
        OnPropertyChanged(nameof(KnownEquipment));
        DataChanged?.Invoke();
    }

    private void RebuildAssigneeFilters()
    {
        var current = AssigneeFilter;
        var list = new List<AssigneeFilter> { AssigneeFilter.All, new("Unassigned", null, null, Unassigned: true) };
        foreach (var c in Companies)
        {
            list.Add(new AssigneeFilter(c.Name, c.Id, null));
            list.AddRange(AllPeople.Where(p => p.CompanyId == c.Id).Select(p => new AssigneeFilter("    " + p.Name, c.Id, p.Id)));
        }
        Reset(AssigneeFilters, list);
        AssigneeFilter = list.FirstOrDefault(f => f.CompanyId == current.CompanyId && f.PersonId == current.PersonId && f.Unassigned == current.Unassigned)
                         ?? AssigneeFilter.All;
    }

    private void ApplyOrderFilter()
    {
        var today = Today;
        var f = StatusFilter?.Value ?? FilterOpen;
        var who = AssigneeFilter ?? AssigneeFilter.All;
        var list = _orders.Where(o =>
            (f switch
            {
                FilterOpen => o.IsOpen,
                FilterAll => true,
                FilterRecurring => o.IsOpen && o.Recurrence.IsSet,
                _ => (int)o.Status == f,
            })
            && who.Matches(o)
            && Dashboard.Matches(o, Search));
        Reset(Orders, Dashboard.Sort(list, today).Select(o => new WorkOrderRow(o, today)));
    }

    /// <summary>Shows the orders of one company or person on the orders tab.</summary>
    public void FilterOrdersBy(long? companyId, long? personId)
    {
        StatusFilter = StatusFilters[1];
        Search = "";
        AssigneeFilter = AssigneeFilters.FirstOrDefault(f => f.CompanyId == companyId && f.PersonId == personId && !f.Unassigned) ?? AssigneeFilter.All;
    }

    internal static void Reset<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var i in items) target.Add(i);
    }

    public IReadOnlyList<string> KnownLocations => Distinct(_orders.Select(o => o.Location));
    public IReadOnlyList<string> KnownEquipment => Distinct(_orders.Select(o => o.Equipment));

    private static List<string> Distinct(IEnumerable<string?> values) => values
        .Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim())
        .Distinct(StringComparer.CurrentCultureIgnoreCase)
        .OrderBy(v => v, StringComparer.CurrentCulture)
        .ToList();

    public IEnumerable<WorkOrder> OrdersForElement(string guid) =>
        Dashboard.Sort(_orders.Where(o => o.IsLinkedTo(guid)), Today);

    /// <summary>Saves an order; returns the next order of the series if completing it created one.</summary>
    public WorkOrder? SaveOrder(WorkOrder o)
    {
        var hadNext = o.NextOrderId;
        Db!.SaveWorkOrder(o);
        if (o.DocumentIds is { } docs) Db.SetOrderDocuments(o.Id, docs);
        Refresh();
        return hadNext is null && o.NextOrderId is { } id ? _orders.FirstOrDefault(x => x.Id == id) : null;
    }

    /// <summary>Reloads everything after a change made directly in the database.</summary>
    public void NotifyChanged() => Refresh();

    public void DeleteOrder(WorkOrder o) { Db!.DeleteWorkOrder(o.Id); Refresh(); }

    public int LinkElements(WorkOrder o, IEnumerable<OrderElement> elements)
    {
        var n = Db!.LinkElements(o.Id, elements);
        Refresh();
        return n;
    }

    /// <summary>Re-links elements whose GlobalId changed, using the FM code. Returns how many links changed.</summary>
    public int RelinkByFmCode(IReadOnlySet<string> modelGuids, IReadOnlyDictionary<string, string> guidByCode)
    {
        if (Db is null) return 0;
        var n = Db.RelinkByFmCode(modelGuids, guidByCode);
        if (n > 0) Refresh();
        return n;
    }

    public void SaveCompany(Company c) { Db!.SaveCompany(c); Refresh(); }
    public void DeleteCompany(Company c) { Db!.DeleteCompany(c.Id); Refresh(); }
    public void SavePerson(Person p) { Db!.SavePerson(p); Refresh(); }
    public void DeletePerson(Person p) { Db!.DeletePerson(p.Id); Refresh(); }

    /// <summary>Exports all orders to CSV (opens in Excel).</summary>
    public void ExportOrdersCsv(string path)
    {
        static string Q(object? v)
        {
            var s = v switch
            {
                null => "",
                DateTime d => d.ToString("d"),
                _ => v.ToString() ?? "",
            };
            return s.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }

        var sb = new StringBuilder();
        sb.AppendLine("Number;Title;Type;Priority;Status;Location;Equipment;Description;Due;Repeats;Company;Person;Cost;Created;Completed;Model elements;GlobalIds;Note");
        foreach (var o in _orders.OrderBy(o => o.Number))
        {
            sb.AppendLine(string.Join(";", new object?[]
            {
                o.Number, o.Title, Labels.Of(o.Type), Labels.Of(o.Priority), Labels.Of(o.Status), o.Location, o.Equipment,
                o.Description, o.DueDate, o.Recurrence.IsSet ? o.Recurrence.ToString() : "", o.CompanyName, o.PersonName, o.Cost,
                o.CreatedAt, o.CompletedAt, string.Join(", ", o.Elements.Select(e => e.Name ?? e.Guid)),
                string.Join(", ", o.Elements.Select(e => e.Guid)), o.Note,
            }.Select(Q)));
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }
}

/// <summary>Program settings (last opened project, the projects on the start screen).</summary>
public static class AppSettings
{
    private static RecentProjectList? _recent;

    /// <summary>Only for tests: where the settings are kept (null = the user's AppData).</summary>
    public static string? FolderOverride { get; set; }

    /// <summary>The projects on the start screen. The first time, it starts with the last opened project.</summary>
    public static RecentProjectList RecentProjects
    {
        get
        {
            var file = Path.Combine(Folder, "recent-projects.json");
            if (_recent is not null && _recentFile == file) return _recent;
            bool fresh = !File.Exists(file);
            _recent = new RecentProjectList(file);
            _recentFile = file;
            if (fresh && LastProject is { Length: > 0 } last && File.Exists(last)) _recent.Touch(last);
            return _recent;
        }
    }
    private static string? _recentFile;

    private static string Root => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static string Folder => FolderOverride ?? Path.Combine(Root, "FmMaintenance");
    private static string LastProjectFile => Path.Combine(Folder, "last-project.txt");
    /// <summary>Where v0.1.0 kept the setting.</summary>
    private static string OldLastProjectFile => Path.Combine(Root, "FmOdrzavanje", "last-project.txt");

    public static string? LastProject
    {
        get
        {
            try
            {
                var file = File.Exists(LastProjectFile) ? LastProjectFile : OldLastProjectFile;
                return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
            }
            catch (IOException) { return null; }
        }
        set
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(LastProjectFile, value ?? "");
            }
            catch (IOException) { /* not important */ }
        }
    }
}
