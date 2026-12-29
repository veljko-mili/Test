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

/// <summary>A work order as it is shown in tables, lists and the panel of the selected order.</summary>
public sealed class WorkOrderRow
{
    public WorkOrderRow(WorkOrder o, DateTime today, ProjectCurrencies? currencies = null)
    {
        Order = o;
        IsOverdue = o.IsOverdue(today);
        CostText = (currencies ?? new ProjectCurrencies(Currencies.Default, null)).Format(o);
        if (o.DueDate is { } d && o.IsOpen)
        {
            var days = (d.Date - today.Date).Days;
            WhenText = days switch { < 0 => $"{Look.Count(-days, "day")} late", 0 => "Today", 1 => "Tomorrow", _ => $"In {days} days" };
        }
    }

    public WorkOrder Order { get; }
    public int Number => Order.Number;
    public string Title => Order.Title;
    public string TypeText => Labels.Of(Order.Type);
    public string PriorityText => Labels.Of(Order.Priority);
    public Priority Priority => Order.Priority;
    public WorkOrderStatus Status => Order.Status;
    public string StatusText => Labels.Of(Order.Status);
    /// <summary>"Waiting" instead of "Waiting for parts / contractor".</summary>
    public string StatusShort => Short(Order.Status);
    public static string Short(WorkOrderStatus s) => s == WorkOrderStatus.Waiting ? "Waiting" : Labels.Of(s);
    public bool IsDone => !Order.IsOpen;
    public bool IsOverdue { get; }
    public string? Location => Order.Location;
    public string? Equipment => Order.Equipment;
    public string? Description => Order.Description;
    public DateTime? DueDate => Order.DueDate;
    public string DueText => Look.Date(Order.DueDate);
    /// <summary>"22 Dec · 3 days late" for a late order, otherwise the date.</summary>
    public string DueLateText => IsOverdue ? $"{Look.ShortDate(Order.DueDate!.Value)} · {WhenText}" : DueText;
    public string LateText => IsOverdue ? WhenText : "";
    public string WhenText { get; } = "";
    public string? Assignee => Order.AssigneeText;
    public string AssigneeOrNone => Assignee ?? "Not assigned";
    public string? PersonName => Order.PersonName;
    public decimal? Cost => Order.Cost;
    public string CostText { get; }
    public string RepeatText => Order.Recurrence.IsSet ? Order.Recurrence.ToString() : "";
    public string RepeatOrNo => Order.Recurrence.IsSet ? Order.Recurrence.ToString() : "No";
    public string ModelText => Order.Elements.Count == 0 ? "" : Look.Count(Order.Elements.Count, "model element") + (Order.DoneElements > 0 ? $", {Order.DoneElements} done" : "");
    /// <summary>"Reported · 3 days late"</summary>
    public string StateLine => string.Join(" · ", new[] { StatusShort, WhenText, RepeatText }.Where(t => t.Length > 0));
    /// <summary>"Reported · Attic · Yearly · 2 model elements"</summary>
    public string Details => string.Join(" · ", new[] { StatusShort, Location, RepeatText, ModelText }.Where(t => !string.IsNullOrEmpty(t)));
    public bool IsReported => Status == WorkOrderStatus.Reported;
    public bool IsInProgress => Status == WorkOrderStatus.InProgress;
    public bool IsWaiting => Status == WorkOrderStatus.Waiting;
    public bool HasElements => Order.Elements.Count > 0;
    public bool CanShowInModel => HasElements || Order.Place is not null;
}

/// <summary>What the orders tab shows. The last four are opened from the Overview.</summary>
public enum OrderFilter { Open, Overdue, Reported, InProgress, Waiting, Done, All, Urgent, DueSoon, DoneThisMonth, Recurring }

/// <summary>A filter button on the orders tab with the number of its orders.</summary>
public sealed partial class OrderChip : ObservableObject
{
    public OrderChip(OrderFilter filter, string text) => (Filter, Text) = (filter, text);
    public OrderFilter Filter { get; }
    public string Text { get; }
    /// <summary>Opened from the Overview: only there while it is chosen.</summary>
    public bool IsExtra => Filter >= OrderFilter.Urgent;
    [ObservableProperty] private int _count;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isShown;
    public bool IsAlert => Filter == OrderFilter.Overdue && Count > 0;
    partial void OnCountChanged(int value) => OnPropertyChanged(nameof(IsAlert));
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
    [ObservableProperty] private OrderFilter _orderFilter = OrderFilter.Open;
    [ObservableProperty] private Option<WorkOrderType?> _typeFilter;
    [ObservableProperty] private string _projectName = "";
    /// <summary>The selected row of the orders table.</summary>
    [ObservableProperty] private WorkOrderRow? _selectedOrder;
    /// <summary>The order shown in the panel on the right (it stays there when a change takes it out of the table).</summary>
    [ObservableProperty] private WorkOrderRow? _panelOrder;
    [ObservableProperty] private AssigneeFilter _assigneeFilter = AssigneeFilter.All;

    public ObservableCollection<WorkOrderRow> Orders { get; } = new();
    public ObservableCollection<WorkOrderRow> UrgentOrders { get; } = new();
    public ObservableCollection<WorkOrderRow> UpcomingRecurring { get; } = new();
    public ObservableCollection<AssigneeFilter> AssigneeFilters { get; } = new() { AssigneeFilter.All };

    public PeopleViewModel People { get; }
    public DocumentsViewModel Documents { get; }

    public IReadOnlyList<OrderChip> OrderChips { get; } = new OrderChip[]
    {
        new(OrderFilter.Open, "Open"), new(OrderFilter.Overdue, "Overdue"), new(OrderFilter.Reported, "Reported"),
        new(OrderFilter.InProgress, "In progress"), new(OrderFilter.Waiting, "Waiting"), new(OrderFilter.Done, "Done"), new(OrderFilter.All, "All"),
        new(OrderFilter.Urgent, "Urgent"), new(OrderFilter.DueSoon, "Due in the next 7 days"),
        new(OrderFilter.DoneThisMonth, "Done this month"), new(OrderFilter.Recurring, "Recurring"),
    };

    public IReadOnlyList<Option<WorkOrderType?>> TypeFilters { get; } = new[] { new Option<WorkOrderType?>(null, "All types") }
        .Concat(Enum.GetValues<WorkOrderType>().Select(t => new Option<WorkOrderType?>(t, Labels.Of(t)))).ToList();

    /// <summary>Raised after every change of orders, companies or people (e.g. to recolour the 3D model).</summary>
    public event Action? DataChanged;

    public MainViewModel()
    {
        _typeFilter = TypeFilters[0];
        People = new PeopleViewModel(this);
        Documents = new DocumentsViewModel(this);
    }

    public IReadOnlyList<WorkOrder> AllOrders => _orders;
    public IReadOnlyList<Company> Companies { get; private set; } = Array.Empty<Company>();
    public IReadOnlyList<Person> AllPeople { get; private set; } = Array.Empty<Person>();
    public static DateTime Today => DateTime.Today;

    partial void OnSearchChanged(string value) => ApplyOrderFilter();
    partial void OnOrderFilterChanged(OrderFilter value) => ApplyOrderFilter();
    partial void OnTypeFilterChanged(Option<WorkOrderType?> value) => ApplyOrderFilter();
    partial void OnAssigneeFilterChanged(AssigneeFilter value) => ApplyOrderFilter();
    partial void OnSelectedOrderChanged(WorkOrderRow? value)
    {
        if (value is not null) PanelOrder = value;
    }

    partial void OnPanelOrderChanged(WorkOrderRow? value) => PanelDocuments = value is null
        ? Array.Empty<DocumentRow>() : Documents.ForOrder(value.Order.Id).Select(Documents.Row).ToList();

    /// <summary>The documents of the order in the panel.</summary>
    [ObservableProperty] private IReadOnlyList<DocumentRow> _panelDocuments = Array.Empty<DocumentRow>();

    public void ClosePanel()
    {
        SelectedOrder = null;
        PanelOrder = null;
    }

    // ---------- Currencies ----------
    public ProjectCurrencies ProjectCurrencies { get; private set; } = new(Currencies.Default, null);
    public string CurrencyButtonText => ProjectCurrencies.Main + (ProjectCurrencies.Second is { } s ? " + " + s : "");
    public string CostThisMonthText => Currencies.Of(ProjectCurrencies.Main).Format(Stats.CostThisMonth);
    public string SecondCostText => ProjectCurrencies.Second is { } s ? Currencies.Of(s).Format(Stats.SecondCostThisMonth) : "";
    public IReadOnlyList<Currency> MainCurrencies => WithUnknown(ProjectCurrencies.Main);
    public IReadOnlyList<Currency> SecondCurrencies => WithUnknown(ProjectCurrencies.Second).Where(c => c.Code != ProjectCurrencies.Main).ToList();

    /// <summary>Asks before a change that gives amounts another currency (set by the window).</summary>
    public Func<string, bool> Confirm { get; set; } = _ => true;
    public Action<string> Warn { get; set; } = _ => { };

    private static IReadOnlyList<Currency> WithUnknown(string? code) =>
        code is null || Currencies.All.Any(c => c.Code == code) ? Currencies.All : Currencies.All.Append(Currencies.Of(code)).ToList();

    public string MainCurrency
    {
        get => ProjectCurrencies.Main;
        set
        {
            if (string.IsNullOrEmpty(value) || value == ProjectCurrencies.Main) return;
            // Choosing the second currency as the main one: they change places
            ChangeCurrencies(value, value == ProjectCurrencies.Second ? ProjectCurrencies.Main : ProjectCurrencies.Second);
        }
    }

    public bool UseSecondCurrency
    {
        get => ProjectCurrencies.HasSecond;
        set
        {
            if (value == ProjectCurrencies.HasSecond) return;
            ChangeCurrencies(ProjectCurrencies.Main, !value ? null : ProjectCurrencies.Main == "RSD" ? "EUR" : "RSD");
        }
    }

    public string? SecondCurrency
    {
        get => ProjectCurrencies.Second;
        set
        {
            if (!ProjectCurrencies.HasSecond || string.IsNullOrEmpty(value) || value == ProjectCurrencies.Second) return;
            ChangeCurrencies(ProjectCurrencies.Main, value);
        }
    }

    private void ChangeCurrencies(string main, string? second)
    {
        if (Db is null) return;
        var old = ProjectCurrencies;
        if (second is null && old.Second is { } used && Db.CountCosts(second: true) is var n and > 0)
        {
            Warn($"{Look.Count(n, "work order")} {(n == 1 ? "has" : "have")} a cost in {used}, so {used} stays on.\n\nChange the currency of {(n == 1 ? "that order" : "those orders")} first, then turn it off.");
            Refresh();
            return;
        }
        // Amounts are never converted: say so when existing ones get another currency
        var swap = main == old.Second;
        var relabelled = new List<string>();
        if (!swap && main != old.Main && Db.CountCosts(second: false) is var a and > 0) relabelled.Add($"{Look.Count(a, "amount")} from {old.Main} to {main}");
        if (!swap && second is not null && old.Second is not null && second != old.Second && Db.CountCosts(second: true) is var b and > 0)
            relabelled.Add($"{Look.Count(b, "amount")} from {old.Second} to {second}");
        if (relabelled.Count > 0 && !Confirm($"This changes {string.Join(" and ", relabelled)}. The numbers stay the same, they are not converted.\n\nContinue?"))
        {
            Refresh();
            return;
        }
        Change("Change the currency", () => { Db.SetCurrencies(main, second); Refresh(); });
    }

    // ---------- Undo ----------
    public UndoStack Undo { get; } = new();
    /// <summary>Plans (DWG, DXF, PDF) were changed by undo: the model view shows them again.</summary>
    public event Action? DrawingsUndone;
    /// <summary>Asks before a colleague's change is overwritten.</summary>
    public Func<string, bool> ConfirmOverwrite { get; set; } = _ => false;
    private bool _changing;

    public void Change(string name, Action change, string? mergeKey = null) => Change(() => name, change, mergeKey);

    /// <summary>
    /// Does something that changes the project and remembers it as one step for undo. The name is asked for afterwards
    /// (a new order has its number then). Inside another change it is a part of that one.
    /// </summary>
    public void Change(Func<string> name, Action change, string? mergeKey = null)
    {
        if (Db is not { } db || _changing || Undo.IsApplying) { change(); return; }
        _changing = true;
        var goOn = mergeKey is null ? 0 : Undo.StepToGoOn(mergeKey);
        long step = goOn;
        if (goOn > 0) db.Changes.Resume(goOn); else step = db.Changes.Begin();
        try { change(); }
        finally
        {
            _changing = false;
            if (db.Changes.End(step) && goOn == 0)
            {
                long next = step; // undo and redo take turns: each makes the step for the other
                bool Apply()
                {
                    if (!ReferenceEquals(db, Db)) return false;
                    var o = db.Changes.Undo(next);
                    if (o.Conflict)
                    {
                        if (!ConfirmOverwrite("Someone else changed the same data in the meantime.\n\nOverwrite their change?")) return false;
                        o = db.Changes.Undo(next, force: true);
                    }
                    next = o.Reverse;
                    Refresh();
                    if (o.Tables.Contains("drawings")) DrawingsUndone?.Invoke();
                    return true;
                }
                Undo.Push(name(), Apply, Apply, mergeKey: mergeKey, step: step);
            }
        }
    }

    // ---------- Project ----------
    public void OpenProject(string path)
    {
        var db = ProjectDatabase.Open(path);
        Undo.Clear();
        Db?.Dispose();
        Db = db;
        HasProject = true;
        WindowTitle = $"{db.ProjectName} – {AppName}";
        ProjectName = db.ProjectName;
        ClosePanel();
        ShowOrders(OrderFilter.Open);
        AppSettings.LastProject = db.FilePath;
        AppSettings.RecentProjects.Touch(db.FilePath);
        Refresh();
    }

    public void CloseProject()
    {
        Undo.Clear();
        Db?.Dispose();
        Db = null;
        HasProject = false;
        WindowTitle = AppName;
        ProjectName = "";
        ClosePanel();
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
    internal static string ExportName(string path)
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
        var number = ModelVersions(m).Select(v => v.Number).Append(m.Version).Max() + 1;
        ArchiveCurrentModel(m, now);
        var target = CopyIntoProject(sourcePath, "Models");
        m.Version = number;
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
        m.Version = version.Number;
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
            Number = m.Version,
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
        set => Change("Change the FM code parameter", () => { Db?.SetSetting(SettingKeys.FmCodeParameter, string.IsNullOrWhiteSpace(value) ? null : value.Trim()); });
    }

    /// <summary>The model whose levels are used for all models; null: the program finds the architecture by itself.</summary>
    public long? LevelModelId
    {
        get => long.TryParse(Db?.GetSetting("levels.modelId"), out var id) ? id : null;
        set => Change("Levels from another model", () => Db?.SetSetting("levels.modelId", value?.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    public List<ElementFilter> SavedFilters
    {
        get => ElementFilter.Deserialize(Db?.GetSetting(SettingKeys.SavedFilters));
        set => Change("Change the saved filters", () => { Db?.SetSetting(SettingKeys.SavedFilters, value.Count == 0 ? null : ElementFilter.Serialize(value)); });
    }

    // ---------- Data ----------
    public void Refresh()
    {
        _orders = Db?.GetWorkOrders() ?? new List<WorkOrder>();
        SelectionSets = Db?.GetSelectionSets() ?? new List<SelectionSet>();
        RoomNames = Db?.GetRoomNames() ?? new List<RoomName>();
        Companies = Db?.GetCompanies() ?? new List<Company>();
        AllPeople = Db?.GetPeople() ?? new List<Person>();
        var today = Today;

        ProjectCurrencies = Db?.GetCurrencies() ?? new ProjectCurrencies(Currencies.Default, null);
        Stats = Dashboard.Compute(_orders, today, ProjectCurrencies.Second);
        foreach (var name in CurrencyProperties) OnPropertyChanged(name);
        Reset(UrgentOrders, Dashboard.UrgentOrOverdue(_orders, today).Select(Row));
        Reset(UpcomingRecurring, Dashboard.UpcomingRecurring(_orders, today, 30).Select(Row));
        Documents.Refresh();
        var panel = PanelOrder?.Order.Id;
        _filtering = true; // rebuilding the drop-down empties it for a moment
        RebuildAssigneeFilters();
        _filtering = false;
        ApplyOrderFilter();
        PanelOrder = panel is { } id && _orders.FirstOrDefault(o => o.Id == id) is { } shown ? Row(shown) : null;
        People.Refresh();
        OnPropertyChanged(nameof(KnownLocations));
        OnPropertyChanged(nameof(KnownEquipment));
        DataChanged?.Invoke();
    }

    private static readonly string[] CurrencyProperties =
    {
        nameof(ProjectCurrencies), nameof(CurrencyButtonText), nameof(CostThisMonthText), nameof(SecondCostText),
        nameof(MainCurrencies), nameof(SecondCurrencies), nameof(MainCurrency), nameof(UseSecondCurrency), nameof(SecondCurrency),
    };

    public WorkOrderRow Row(WorkOrder o) => new(o, Today, ProjectCurrencies);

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

    private static bool InFilter(WorkOrder o, OrderFilter f, DateTime today) => f switch
    {
        OrderFilter.Open => o.IsOpen,
        OrderFilter.Overdue => o.IsOverdue(today),
        OrderFilter.Reported => o.Status == WorkOrderStatus.Reported,
        OrderFilter.InProgress => o.Status == WorkOrderStatus.InProgress,
        OrderFilter.Waiting => o.Status == WorkOrderStatus.Waiting,
        OrderFilter.Done => !o.IsOpen,
        OrderFilter.Urgent => o.IsOpen && o.Priority == Priority.Urgent,
        OrderFilter.DueSoon => Dashboard.IsDueSoon(o, today),
        OrderFilter.DoneThisMonth => Dashboard.IsDoneThisMonth(o, today),
        OrderFilter.Recurring => o.IsOpen && o.Recurrence.IsSet,
        _ => true,
    };

    private bool _filtering;

    private void ApplyOrderFilter()
    {
        if (_filtering) return;
        var today = Today;
        var who = AssigneeFilter ?? AssigneeFilter.All;
        var type = TypeFilter?.Value;
        // The counts on the buttons follow the search and the two lists next to it
        var found = _orders.Where(o => who.Matches(o) && (type is null || o.Type == type) && Dashboard.Matches(o, Search)).ToList();
        foreach (var chip in OrderChips)
        {
            chip.Count = found.Count(o => InFilter(o, chip.Filter, today));
            chip.IsSelected = chip.Filter == OrderFilter;
            chip.IsShown = !chip.IsExtra || chip.IsSelected;
        }
        var selected = PanelOrder?.Order.Id;
        Reset(Orders, Dashboard.Sort(found.Where(o => InFilter(o, OrderFilter, today)), today).Select(Row));
        SelectedOrder = Orders.FirstOrDefault(r => r.Order.Id == selected);
        if (SelectedOrder is null) PanelOrder = null;
    }

    /// <summary>Shows orders on the orders tab, without the search and the other filters.</summary>
    public void ShowOrders(OrderFilter filter, long? companyId = null, long? personId = null)
    {
        _filtering = true;
        Search = "";
        TypeFilter = TypeFilters[0];
        OrderFilter = filter;
        AssigneeFilter = AssigneeFilters.FirstOrDefault(f => f.CompanyId == companyId && f.PersonId == personId && !f.Unassigned) ?? AssigneeFilter.All;
        _filtering = false;
        ApplyOrderFilter();
    }

    /// <summary>Shows the orders of one company or person on the orders tab, also the done ones.</summary>
    public void FilterOrdersBy(long? companyId, long? personId) => ShowOrders(OrderFilter.All, companyId, personId);

    /// <summary>Changes only the status; returns the next order of the series if this completed a recurring one.</summary>
    public WorkOrder? SetStatus(WorkOrder order, WorkOrderStatus status)
    {
        if (order.Status == status) return null;
        var o = order.Clone();
        o.Status = status;
        WorkOrder? next = null;
        Change($"Status of work order {order.Number}", () => next = SaveOrder(o));
        return next;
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
        bool isNew = o.Id == 0;
        Change(() => $"{(isNew ? "New" : "Change")} work order {o.Number}", () =>
        {
            Db!.SaveWorkOrder(o);
            if (o.DocumentIds is { } docs) Db.SetOrderDocuments(o.Id, docs);
            Refresh();
        });
        return hadNext is null && o.NextOrderId is { } id ? _orders.FirstOrDefault(x => x.Id == id) : null;
    }

    // ---------- Elements of an order ----------

    /// <summary>
    /// Marks elements of an order as done (or not). With the first one the order can become "In progress", with the last
    /// one "Done": it asks. Returns the next order of the series if that completed a recurring one.
    /// </summary>
    public WorkOrder? SetElementsDone(WorkOrder order, IReadOnlyCollection<string> guids, bool done)
    {
        WorkOrder? next = null;
        var elements = order.Elements.Where(e => guids.Contains(e.Guid)).ToList();
        if (Db is null || elements.Count == 0) return null;
        var what = elements.Count == 1 ? elements[0].FmCode ?? elements[0].Name ?? "an element" : $"{elements.Count} elements";
        Change($"{(done ? "Done" : "Not done")}: {what} (work order {order.Number})", () =>
        {
            Db.SetElementsDone(order.Id, guids, done ? Today : null);
            Refresh();
            if (!done || _orders.FirstOrDefault(o => o.Id == order.Id) is not { IsOpen: true } now) return;
            if (now.DoneElements == now.Elements.Count)
            {
                if (ConfirmStatus($"All {Look.Count(now.Elements.Count, "element")} of work order {now.Number} are done.\n\nMark the work order as done too?")) next = SetStatus(now, WorkOrderStatus.Done);
            }
            else if (now.Status == WorkOrderStatus.Reported && now.DoneElements == elements.Count
                     && ConfirmStatus($"Work on order {now.Number} has started.\n\nChange its status to \"In progress\"?")) SetStatus(now, WorkOrderStatus.InProgress);
        });
        return next;
    }

    /// <summary>Asks whether the status of an order changes with its elements.</summary>
    public Func<string, bool> ConfirmStatus { get; set; } = _ => false;

    // ---------- Rooms and selection sets ----------
    public IReadOnlyList<SelectionSet> SelectionSets { get; private set; } = Array.Empty<SelectionSet>();
    public IReadOnlyList<RoomName> RoomNames { get; private set; } = Array.Empty<RoomName>();

    /// <summary>Names a room; the orders in it get the new name too.</summary>
    public void RenameRoom(RoomName room, IEnumerable<(long OrderId, string? Room, string? Location)> orders, (string Level, string Old, string Now)? elements = null)
    {
        Change("Rename a room", () =>
        {
            Db!.SetRoomName(room);
            foreach (var (id, name, location) in orders) Db.SetOrderRoom(id, name, location);
            if (elements is { } e) Db.RenameElementRoom(e.Level, e.Old, e.Now);
            Refresh();
        });
    }

    /// <summary>Adds elements to a set (a new one when it has no Id). Returns how many were not in it yet.</summary>
    public int AddToSet(SelectionSet set, IEnumerable<OrderElement> elements)
    {
        int n = 0;
        Change(set.Id == 0 ? $"New selection set \"{set.Name}\"" : $"Add to \"{set.Name}\"", () =>
        {
            if (set.Id == 0) Db!.SaveSelectionSet(set);
            n = Db!.AddToSelectionSet(set.Id, elements);
            Refresh();
        });
        return n;
    }

    public void RemoveFromSet(SelectionSet set, IEnumerable<string> guids) =>
        Change($"Take out of \"{set.Name}\"", () => { Db!.RemoveFromSelectionSet(set.Id, guids); Refresh(); });
    public void RenameSet(SelectionSet set, string name) =>
        Change($"Rename \"{set.Name}\"", () => { Db!.SaveSelectionSet(new SelectionSet { Id = set.Id, Name = name }); Refresh(); });
    public void DeleteSet(SelectionSet set) =>
        Change($"Delete the selection set \"{set.Name}\"", () => { Db!.DeleteSelectionSet(set.Id); Refresh(); });

    /// <summary>Reloads everything after a change made directly in the database.</summary>
    public void NotifyChanged() => Refresh();

    public void DeleteOrder(WorkOrder o) =>
        Change($"Delete work order {o.Number}", () => { Db!.DeleteWorkOrder(o.Id); Refresh(); });

    public int LinkElements(WorkOrder o, IEnumerable<OrderElement> elements)
    {
        int n = 0;
        Change($"Link elements to work order {o.Number}", () => { n = Db!.LinkElements(o.Id, elements); Refresh(); });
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

    public void SaveCompany(Company c) => Change(c.Id == 0 ? $"New company \"{c.Name}\"" : $"Change \"{c.Name}\"", () => { Db!.SaveCompany(c); Refresh(); });
    public void DeleteCompany(Company c) => Change($"Delete \"{c.Name}\"", () => { Db!.DeleteCompany(c.Id); Refresh(); });
    public void SavePerson(Person p) => Change(p.Id == 0 ? $"New person \"{p.Name}\"" : $"Change \"{p.Name}\"", () => { Db!.SavePerson(p); Refresh(); });
    public void DeletePerson(Person p) => Change($"Delete \"{p.Name}\"", () => { Db!.DeletePerson(p.Id); Refresh(); });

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
        sb.AppendLine("Number;Title;Type;Priority;Status;Location;Equipment;Description;Due;Repeats;Company;Person;Cost;Currency;Created;Completed;Model elements;GlobalIds;Note");
        foreach (var o in _orders.OrderBy(o => o.Number))
        {
            sb.AppendLine(string.Join(";", new object?[]
            {
                o.Number, o.Title, Labels.Of(o.Type), Labels.Of(o.Priority), Labels.Of(o.Status), o.Location, o.Equipment,
                o.Description, o.DueDate, o.Recurrence.IsSet ? o.Recurrence.ToString() : "", o.CompanyName, o.PersonName, o.Cost, o.Cost is null ? "" : ProjectCurrencies.Of(o),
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
