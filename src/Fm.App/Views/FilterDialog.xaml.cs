using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Fm.App.ViewModels;
using Fm.Core;
using Fm.Ifc;

namespace Fm.App.Views;

public sealed partial class ConditionRow : ObservableObject
{
    private readonly ParameterIndex _index;
    private readonly Action _changed;

    public ConditionRow(ParameterIndex index, FilterCondition c, Action changed)
    {
        _index = index;
        _changed = changed;
        _parameter = c.Parameter;
        _operator = c.Operator;
        _value = c.Value;
        UpdateValues();
    }

    public IReadOnlyList<string> Parameters => _index.Parameters;
    public static IReadOnlyList<Option<FilterOperator>> Operators { get; } =
        Enum.GetValues<FilterOperator>().Select(o => new Option<FilterOperator>(o, FilterCondition.Text(o))).ToList();

    [ObservableProperty] private string _parameter;
    [ObservableProperty] private FilterOperator _operator;
    [ObservableProperty] private string _value;
    [ObservableProperty] private IReadOnlyList<string> _values = Array.Empty<string>();

    public bool NeedsValue => FilterCondition.NeedsValue(Operator);

    partial void OnParameterChanged(string value) { UpdateValues(); _changed(); }
    partial void OnOperatorChanged(FilterOperator value) { OnPropertyChanged(nameof(NeedsValue)); _changed(); }
    partial void OnValueChanged(string value) => _changed();

    private void UpdateValues() =>
        Values = string.IsNullOrWhiteSpace(Parameter) ? Array.Empty<string>() : _index.ValuesOf(Parameter.Trim());

    public FilterCondition ToCondition() => new() { Parameter = Parameter.Trim(), Operator = Operator, Value = Value ?? "" };
}

public sealed partial class FilterEditor : ObservableObject
{
    private readonly ParameterIndex _index;

    public FilterEditor(ParameterIndex index, ElementFilter filter, List<ElementFilter> saved)
    {
        _index = index;
        Saved = new ObservableCollection<ElementFilter>(saved);
        Load(filter);
    }

    public ObservableCollection<ConditionRow> Conditions { get; } = new();
    public ObservableCollection<ElementFilter> Saved { get; }

    [ObservableProperty] private ElementFilter? _selectedSaved;
    [ObservableProperty] private bool _matchAll = true;
    [ObservableProperty] private string _countText = "";

    public bool MatchAny { get => !MatchAll; set => MatchAll = !value; }
    public bool HasSavedSelection => SelectedSaved is not null;

    partial void OnMatchAllChanged(bool value) { OnPropertyChanged(nameof(MatchAny)); Recount(); }

    partial void OnSelectedSavedChanged(ElementFilter? value)
    {
        OnPropertyChanged(nameof(HasSavedSelection));
        if (value is not null) Load(value);
    }

    public void Load(ElementFilter f)
    {
        Conditions.Clear();
        foreach (var c in f.Conditions) Conditions.Add(new ConditionRow(_index, c, Recount));
        if (Conditions.Count == 0) AddCondition();
        MatchAll = f.MatchAll;
        Recount();
    }

    public void AddCondition()
    {
        Conditions.Add(new ConditionRow(_index, new FilterCondition { Parameter = ParameterIndex.CategoryParam }, Recount));
        Recount();
    }

    public ElementFilter ToFilter(string name = "") => new()
    {
        Name = name,
        MatchAll = MatchAll,
        Conditions = Conditions.Select(c => c.ToCondition()).Where(c => c.Parameter.Length > 0).ToList(),
    };

    public List<int> Matches() => _index.Select(ToFilter());

    public void Recount()
    {
        var f = ToFilter();
        CountText = f.IsEmpty ? "No conditions" : $"{_index.Select(f).Count} of {_index.ElementCount} elements match";
    }
}

/// <summary>Builds a filter on Revit/IFC parameters and returns the matching elements.</summary>
public partial class FilterDialog : Window
{
    private readonly FilterEditor _editor;
    private readonly Action<List<ElementFilter>> _saveFilters;

    public List<int> Result { get; private set; } = new();
    public bool AddToSelection { get; private set; }
    public ElementFilter LastFilter => _editor.ToFilter();

    public FilterDialog(ParameterIndex index, ElementFilter initial, List<ElementFilter> saved, Action<List<ElementFilter>> saveFilters)
    {
        InitializeComponent();
        _saveFilters = saveFilters;
        _editor = new FilterEditor(index, initial, saved);
        DataContext = _editor;
    }

    private void AddCondition_Click(object sender, RoutedEventArgs e) => _editor.AddCondition();

    private void RemoveCondition_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ConditionRow r })
        {
            _editor.Conditions.Remove(r);
            _editor.Recount();
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var f = _editor.ToFilter();
        if (f.IsEmpty) return;
        var dlg = new TextPromptDialog("Save filter", "Name of the filter (e.g. \"Fire doors EI 60\"):",
            _editor.SelectedSaved?.Name ?? "", _editor.Saved.Select(s => s.Name)) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        f.Name = dlg.Value;
        var existing = _editor.Saved.FirstOrDefault(s => string.Equals(s.Name, f.Name, StringComparison.CurrentCultureIgnoreCase));
        if (existing is not null) _editor.Saved[_editor.Saved.IndexOf(existing)] = f;
        else _editor.Saved.Add(f);
        _saveFilters(_editor.Saved.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
        _editor.SelectedSaved = f;
    }

    private void DeleteSaved_Click(object sender, RoutedEventArgs e)
    {
        if (_editor.SelectedSaved is not { } s) return;
        _editor.Saved.Remove(s);
        _saveFilters(_editor.Saved.ToList());
        _editor.SelectedSaved = null;
    }

    private void Select_Click(object sender, RoutedEventArgs e) => Finish(add: false);
    private void Add_Click(object sender, RoutedEventArgs e) => Finish(add: true);

    private void Finish(bool add)
    {
        // Editable combo boxes write their text when they lose focus
        if (System.Windows.Input.Keyboard.FocusedElement is FrameworkElement fe)
            fe.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next));
        Result = _editor.Matches();
        if (Result.Count == 0)
        {
            Ui.Show(this, "No elements match these conditions.", "Select by parameters", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        AddToSelection = add;
        DialogResult = true;
    }
}
