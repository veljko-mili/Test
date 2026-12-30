using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using Fm.App.ViewModels;
using Fm.Core;

namespace Fm.App.Views;

/// <summary>A choice in the "Repeats" drop-down.</summary>
public sealed record RepeatChoice(Recurrence Recurrence, string Text, bool IsCustom = false)
{
    public override string ToString() => Text;
}

public sealed partial class WorkOrderEditor : ObservableObject
{
    private readonly IReadOnlyList<Person> _people;
    private readonly MainViewModel _vm;

    public WorkOrderEditor(WorkOrder order, MainViewModel vm)
    {
        Order = order;
        _vm = vm;
        _people = vm.AllPeople;
        KnownLocations = vm.KnownLocations;
        KnownEquipment = vm.KnownEquipment;
        CostText = order.Cost?.ToString("0.##", CultureInfo.CurrentCulture) ?? "";
        var currencies = vm.ProjectCurrencies;
        CurrencyCodes = currencies.Second is { } second ? new[] { currencies.Main, second } : new[] { currencies.Main };
        CurrencyCode = currencies.Of(order);
        Elements = new ObservableCollection<OrderElement>(order.Elements);
        Elements.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(HasElements)); OnPropertyChanged(nameof(CanShowInModel)); OnPropertyChanged(nameof(ElementsTitle)); };
        var docIds = order.DocumentIds ?? (order.Id == 0 ? new List<long>() : vm.Documents.ForOrder(order.Id).Select(d => d.Id).ToList());
        Documents = new ObservableCollection<DocumentRow>(docIds
            .Select(id => vm.Documents.AllDocuments.FirstOrDefault(d => d.Id == id)).OfType<DocumentInfo>().Select(vm.Documents.Row));
        Documents.CollectionChanged += (_, _) => OnPropertyChanged(nameof(DocumentsTitle));

        Companies = new[] { new Option<long?>(null, "(not assigned)") }
            .Concat(vm.Companies.Select(c => new Option<long?>(c.Id, c.Name))).ToList();
        // One list of companies with their people (the short form next to the model)
        Assignees = new[] { new Option<(long?, long?)>((null, null), "Not assigned") }
            .Concat(vm.Companies.SelectMany(c => new[] { new Option<(long?, long?)>((c.Id, null), c.Name) }
                .Concat(vm.AllPeople.Where(p => p.CompanyId == c.Id && (p.Active || p.Id == order.PersonId))
                    .Select(p => new Option<(long?, long?)>((c.Id, p.Id), "    " + p.Name))))).ToList();
        _companyId = order.CompanyId;
        _personId = order.PersonId;
        UpdatePeople();

        RepeatChoices = Fm.Core.Recurrence.Presets.Select(r => new RepeatChoice(r, r.ToString()))
            .Append(new RepeatChoice(Fm.Core.Recurrence.None, "Custom…", IsCustom: true)).ToList();
        var current = order.Recurrence;
        _repeat = RepeatChoices.FirstOrDefault(c => !c.IsCustom && c.Recurrence == current) ?? RepeatChoices[^1];
        _customUnit = current.IsSet ? current.Unit : RepeatUnit.Months;
        _everyText = current.IsSet ? current.Every.ToString(CultureInfo.CurrentCulture) : "2";
    }

    public WorkOrder Order { get; }
    public IReadOnlyList<string> KnownLocations { get; }
    public IReadOnlyList<string> KnownEquipment { get; }
    public string CostText { get; set; }
    public IReadOnlyList<string> CurrencyCodes { get; }
    public bool HasTwoCurrencies => CurrencyCodes.Count > 1;
    /// <summary>The currency of the cost; can be chosen when the project uses two.</summary>
    public string CurrencyCode { get; set; }
    public ObservableCollection<OrderElement> Elements { get; }
    public bool HasElements => Elements.Count > 0;
    public bool CanShowInModel => HasElements || Order.Place is not null;
    public ObservableCollection<DocumentRow> Documents { get; }
    public string DocumentsTitle => Documents.Count switch
    {
        0 => "No attached documents",
        1 => "1 attached document",
        var n => $"{n} attached documents",
    };
    public string ElementsTitle => Elements.Count == 0 ? "Not linked to the model"
        : Order.Id == 0 ? $"Model elements · {Elements.Count}"
        : $"Model elements · {Elements.Count(e => e.DoneAt is not null)} / {Elements.Count} done";
    public void ElementsChanged() => OnPropertyChanged(nameof(ElementsTitle));

    public IReadOnlyList<Option<WorkOrderType>> Types { get; } = Enum.GetValues<WorkOrderType>().Select(v => new Option<WorkOrderType>(v, Labels.Of(v))).ToList();
    public IReadOnlyList<Option<Priority>> Priorities { get; } = Enum.GetValues<Priority>().Select(v => new Option<Priority>(v, Labels.Of(v))).ToList();
    public IReadOnlyList<Option<WorkOrderStatus>> Statuses { get; } = Enum.GetValues<WorkOrderStatus>().Select(v => new Option<WorkOrderStatus>(v, Labels.Of(v))).ToList();
    public IReadOnlyList<Option<RepeatUnit>> Units { get; } = new[]
    {
        new Option<RepeatUnit>(RepeatUnit.Days, "days"), new Option<RepeatUnit>(RepeatUnit.Weeks, "weeks"), new Option<RepeatUnit>(RepeatUnit.Months, "months"),
    };

    // ----- Company and person -----
    public IReadOnlyList<Option<long?>> Companies { get; }
    [ObservableProperty] private IReadOnlyList<Option<long?>> _peopleOfCompany = Array.Empty<Option<long?>>();
    [ObservableProperty] private long? _companyId;
    [ObservableProperty] private long? _personId;
    public bool HasCompany => CompanyId is not null;
    public IReadOnlyList<Option<(long? Company, long? Person)>> Assignees { get; }
    public (long? Company, long? Person) Assignee
    {
        get => (CompanyId, PersonId);
        set { CompanyId = value.Company; PersonId = value.Person; OnPropertyChanged(); }
    }

    partial void OnCompanyIdChanged(long? value)
    {
        UpdatePeople();
        OnPropertyChanged(nameof(HasCompany));
    }

    private void UpdatePeople()
    {
        var keep = PersonId;
        PeopleOfCompany = new[] { new Option<long?>(null, "(anyone)") }
            .Concat(_people.Where(p => p.CompanyId == CompanyId && (p.Active || p.Id == keep))
                .Select(p => new Option<long?>(p.Id, string.IsNullOrWhiteSpace(p.Role) ? p.Name : $"{p.Name} – {p.Role}")))
            .ToList();
        PersonId = PeopleOfCompany.Any(o => o.Value == keep) ? keep : null;
    }

    // ----- Recurrence -----
    public IReadOnlyList<RepeatChoice> RepeatChoices { get; }
    [ObservableProperty] private RepeatChoice _repeat;
    [ObservableProperty] private string _everyText;
    [ObservableProperty] private RepeatUnit _customUnit;

    public bool IsCustomRepeat => Repeat.IsCustom;
    public bool HasRepeat => Recurrence is { IsSet: true };

    partial void OnRepeatChanged(RepeatChoice value) => RecurrenceChanged();
    partial void OnEveryTextChanged(string value) => RecurrenceChanged();
    partial void OnCustomUnitChanged(RepeatUnit value) => RecurrenceChanged();

    public void RecurrenceChanged()
    {
        OnPropertyChanged(nameof(IsCustomRepeat));
        OnPropertyChanged(nameof(HasRepeat));
        OnPropertyChanged(nameof(RepeatHint));
    }

    /// <summary>The chosen recurrence, or null if the custom number is not valid.</summary>
    public Recurrence? Recurrence
    {
        get
        {
            if (!Repeat.IsCustom) return Repeat.Recurrence;
            return int.TryParse(EveryText.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var n) && n is >= 1 and <= 1000
                ? new Fm.Core.Recurrence(CustomUnit, n)
                : null;
        }
    }

    public string RepeatHint => Recurrence is { IsSet: true } r
        ? $"{r}. When this order is marked Done, the next one is created automatically" +
          (Order.DueDate is { } d ? $" (due {Look.Date(r.After(d))})." : ".")
        : "";

    // ----- Place -----
    public string PlaceTitle => Order.Place?.Text ?? "No place on the floor plan";

    /// <summary>Copies the state of the editor into the order.</summary>
    public void Apply()
    {
        Order.Recurrence = Recurrence ?? Fm.Core.Recurrence.None;
        Order.Currency = CurrencyCode;
        Order.CompanyId = CompanyId;
        Order.PersonId = CompanyId is null ? null : PersonId;
        Order.Elements = Elements.ToList();
        Order.DocumentIds = Documents.Select(d => d.Document.Id).ToList();
    }

    // ----- Documents -----
    /// <summary>The number the order has (or will get when it is saved).</summary>
    public int OrderNumber => Order.Number > 0 ? Order.Number : (_vm.AllOrders.Count == 0 ? 0 : _vm.AllOrders.Max(o => o.Number)) + 1;

    /// <summary>Adds documents to the order (saved with the order).</summary>
    public void AttachDocuments(IEnumerable<DocumentInfo> docs)
    {
        foreach (var d in docs)
            if (Documents.All(x => x.Document.Id != d.Id))
                Documents.Add(_vm.Documents.Row(_vm.Documents.AllDocuments.FirstOrDefault(x => x.Id == d.Id) ?? d));
    }

    /// <summary>Copies new files into the "Work orders" folder with the "#N " prefix and attaches them.</summary>
    public void AttachNewFiles(Window? owner, IEnumerable<string> files)
    {
        if (_vm.Documents.Library is not { } lib) return;
        AttachDocuments(DocumentUi.AddFiles(owner!, _vm, files, lib.WorkOrdersFolder(), $"#{OrderNumber} "));
    }

    public void ChooseDocuments(Window? owner)
    {
        if (_vm.Documents.Library is not { } lib) return;
        var dlg = new DocumentPickerDialog(_vm, $"Attach documents to work order {OrderNumber}",
            Documents.Select(d => d.Document.Id), () => lib.WorkOrdersFolder(), $"#{OrderNumber} ", "Attach") { Owner = owner };
        if (dlg.ShowDialog() == true) AttachDocuments(dlg.Result);
    }
}

public enum WorkOrderDialogResult { Cancelled, Saved, Deleted, ShowInModel, PickElements, PickPlace }

public partial class WorkOrderDialog : Window
{
    private readonly WorkOrderEditor _editor;
    private readonly MainViewModel _vm;

    public WorkOrderDialogResult Outcome { get; private set; } = WorkOrderDialogResult.Cancelled;
    /// <summary>The edited copy of the order (the original is unchanged until it is saved).</summary>
    public WorkOrder Result => _editor.Order;

    /// <param name="original">The saved order, or a new one.</param>
    /// <param name="draft">Unsaved edits to continue with (after picking elements in the model).</param>
    public WorkOrderDialog(WorkOrder original, WorkOrder? draft, MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        _editor = new WorkOrderEditor((draft ?? original).Clone(), vm);
        DataContext = _editor;

        MaxHeight = Math.Min(MaxHeight, SystemParameters.WorkArea.Height); // the buttons stay on a small screen
        ShowElements();
        ElementRows.ColumnsClicked += async () =>
        {
            if (await ColumnsDialog.ChooseAsync(this, _vm, _editor.Elements.Select(x => x.Guid).ToList())) ShowElements();
        };
        ElementRows.RemoveClicked += i => { if (_editor.Elements.FirstOrDefault(x => x.Guid == i.Guid) is { } x) _editor.Elements.Remove(x); ShowElements(); };
        ElementRows.DoneChanged += (items, done) =>
        {
            // Saved with the order, like everything else in this window
            var guids = items.Select(i => i.Guid).ToHashSet();
            foreach (var x in _editor.Elements.Where(x => guids.Contains(x.Guid))) x.DoneAt = done ? MainViewModel.Today : null;
            ShowElements();
        };

        var isNew = original.Id == 0;
        HeaderText.Text = isNew ? "New work order" : $"Work order {original.Number}";
        DeleteButton.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;
        NoCompaniesHint.Visibility = vm.Companies.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MetaText.Text = isNew ? "" : $"Created {Look.Date(original.CreatedAt)}" + (original.CompletedAt is { } c ? $" · Done {Look.Date(c)}" : "")
            + (original.NextOrderId is not null ? " · The next order of the series was already created" : "");
    }

    private bool Validate()
    {
        if (string.IsNullOrWhiteSpace(_editor.Order.Title))
        {
            Ui.Show(this, "Enter a title for the order.", "Work order", MessageBoxButton.OK, MessageBoxImage.Warning);
            TitleBox.Focus();
            return false;
        }
        var cost = _editor.CostText.Trim();
        if (cost.Length == 0) _editor.Order.Cost = null;
        else if (decimal.TryParse(cost, NumberStyles.Number, CultureInfo.CurrentCulture, out var c) && c >= 0) _editor.Order.Cost = c;
        else
        {
            Ui.Show(this, "The cost must be a number (e.g. 1500 or 1,500.50).", "Work order", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (_editor.Recurrence is not { } r)
        {
            Ui.Show(this, "Enter how often the order repeats (a whole number from 1 to 1000).", "Work order", MessageBoxButton.OK, MessageBoxImage.Warning);
            EveryBox.Focus();
            return false;
        }
        if (r.IsSet && _editor.Order.DueDate is null && _editor.Order.Status != WorkOrderStatus.Done)
            _editor.Order.DueDate = DateTime.Today;
        return true;
    }

    private void Apply() => _editor.Apply();

    // ----- Documents -----
    private void AttachDocument_Click(object sender, RoutedEventArgs e) => _editor.ChooseDocuments(this);
    // For tests
    internal void AttachDocuments(IEnumerable<DocumentInfo> docs) => _editor.AttachDocuments(docs);
    internal void AttachNewFiles(IEnumerable<string> files) => _editor.AttachNewFiles(this, files);

    private void Documents_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Documents_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AttachNewFiles(files);
        e.Handled = true;
    }

    private void RemoveDocument_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DocumentRow d }) _editor.Documents.Remove(d);
    }

    private void OpenDocument_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DocumentRow d }) DocumentUi.Open(this, _vm, d.Document);
    }

    internal int AttachedDocumentCount => _editor.Documents.Count;
    /// <summary>What Save does, without closing the window (for tests).</summary>
    internal WorkOrder? SaveForTests()
    {
        CommitFocusedField();
        if (!Validate()) return null;
        Apply();
        return Result;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        // An editable ComboBox writes its value only when it loses focus
        CommitFocusedField();
        if (!Validate()) return;
        Apply();
        Outcome = WorkOrderDialogResult.Saved;
        DialogResult = true;
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Ui.Show(this, $"Delete work order {_editor.Order.Number}?", "Delete", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Outcome = WorkOrderDialogResult.Deleted;
        DialogResult = true;
    }

    private void ShowInModel_Click(object sender, RoutedEventArgs e)
    {
        Apply();
        Outcome = WorkOrderDialogResult.ShowInModel;
        DialogResult = true;
    }

    private void PickElements_Click(object sender, RoutedEventArgs e)
    {
        CommitFocusedField();
        Apply();
        Outcome = WorkOrderDialogResult.PickElements;
        DialogResult = true;
    }

    private void PickPlace_Click(object sender, RoutedEventArgs e)
    {
        CommitFocusedField();
        Apply();
        Outcome = WorkOrderDialogResult.PickPlace;
        DialogResult = true;
    }

    private void DueDate_Changed(object? sender, System.Windows.Controls.SelectionChangedEventArgs e) => _editor.RecurrenceChanged();

    private void ShowElements()
    {
        ElementRows.Show(ElementItem.From(ElementItem.Sorted(_editor.Elements), _vm, canCheck: _editor.Order.Id != 0, canRemove: true), $"order {_editor.Order.Id}");
        _editor.ElementsChanged();
    }

    private void CommitFocusedField()
    {
        if (Keyboard.FocusedElement is FrameworkElement fe)
            fe.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    }
}
