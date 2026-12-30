using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Fm.App.ViewModels;

namespace Fm.App.Views;

/// <summary>Chooses what the lists of elements show: the name, the level, any parameter of the model.</summary>
public partial class ColumnsDialog : Window
{
    public sealed record ParamRow(string Name, bool IsOn);

    private readonly ObservableCollection<string> _chosen;
    private List<string> _all;
    private Point? _press;

    public IReadOnlyList<string> Result => _chosen.ToList();

    public ColumnsDialog(IEnumerable<string> chosen, IEnumerable<string>? parameters)
    {
        InitializeComponent();
        _chosen = new(chosen);
        ChosenList.ItemsSource = _chosen;
        _all = Names(parameters);
        ModelNote.Visibility = parameters is null ? Visibility.Visible : Visibility.Collapsed;
        ShowAll();
    }

    private List<string> Names(IEnumerable<string>? parameters) => ElementColumns.Own
        .Concat((parameters ?? Array.Empty<string>()).Concat(_chosen).Where(p => !ElementColumns.IsOwn(p)))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Asks for the columns of the project and sets them. False when cancelled.</summary>
    /// <param name="guids">The elements that are listed: their parameters are offered.</param>
    public static async Task<bool> ChooseAsync(Window? owner, MainViewModel vm, IReadOnlyCollection<string> guids)
    {
        IReadOnlyList<string>? names = null;
        if (vm.ParametersOf is { } ask)
        {
            Mouse.OverrideCursor = Cursors.Wait;
            try { names = await ask(guids); }
            finally { Mouse.OverrideCursor = null; }
        }
        var dlg = new ColumnsDialog(vm.ElementColumns, names is { Count: > 0 } ? names : null) { Owner = owner };
        if (dlg.ShowDialog() != true) return false;
        vm.ElementColumns = dlg.Result;
        return true;
    }

    private void ShowAll()
    {
        var q = SearchBox.Text.Trim();
        AllList.ItemsSource = _all.Where(n => q.Length == 0 || n.Contains(q, StringComparison.CurrentCultureIgnoreCase))
            .Select(n => new ParamRow(n, _chosen.Contains(n, StringComparer.OrdinalIgnoreCase))).ToList();
    }

    // For tests
    internal IEnumerable<ParamRow> Shown => (IEnumerable<ParamRow>)AllList.ItemsSource;

    internal void Toggle(string name)
    {
        if (_chosen.FirstOrDefault(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase)) is { } there)
        {
            if (_chosen.Count > 1) _chosen.Remove(there); // something must be shown
        }
        else _chosen.Add(name);
        var at = (VisualTreeHelper.GetChildrenCount(AllList) > 0 ? FindScroll(AllList) : null)?.VerticalOffset;
        ShowAll();
        if (at is { } offset) FindScroll(AllList)?.ScrollToVerticalOffset(offset);
    }

    private static ScrollViewer? FindScroll(DependencyObject d)
    {
        if (d is ScrollViewer s) return s;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (FindScroll(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => ShowAll();
    private void Param_Click(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { Tag: ParamRow p }) Toggle(p.Name); }
    private void Remove_Click(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { Tag: string name }) Toggle(name); }

    private void OnlyName_Click(object sender, RoutedEventArgs e)
    {
        _chosen.Clear();
        _chosen.Add(ElementColumns.Name);
        ShowAll();
    }

    internal void Move(int from, int to)
    {
        if (from < 0 || from >= _chosen.Count || to < 0 || to >= _chosen.Count || from == to) return;
        _chosen.Move(from, to);
        ChosenList.SelectedIndex = to;
    }

    private void Up_Click(object sender, RoutedEventArgs e) => Move(ChosenList.SelectedIndex, ChosenList.SelectedIndex - 1);
    private void Down_Click(object sender, RoutedEventArgs e) => Move(ChosenList.SelectedIndex, ChosenList.SelectedIndex + 1);

    private int IndexAt(object source)
    {
        var d = source as DependencyObject;
        while (d is Visual and not ListBoxItem) d = VisualTreeHelper.GetParent(d);
        return d is ListBoxItem i ? ChosenList.ItemContainerGenerator.IndexFromContainer(i) : -1;
    }

    private void Chosen_Down(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d is Visual; d = VisualTreeHelper.GetParent(d))
            if (d is ButtonBase) { _press = null; return; } // ✕, not a drag
        _press = e.GetPosition(ChosenList);
    }

    private void Chosen_Move(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _press is not { } p) return;
        var d = e.GetPosition(ChosenList) - p;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _press = null;
        if (IndexAt(e.OriginalSource) is >= 0 and var from) DragDrop.DoDragDrop(ChosenList, new DataObject("FmMaintenance.Column", from), DragDropEffects.Move);
    }

    private void Chosen_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent("FmMaintenance.Column") ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void Chosen_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("FmMaintenance.Column") is not int from) return;
        var to = IndexAt(e.OriginalSource);
        Move(from, to < 0 ? _chosen.Count - 1 : to);
        e.Handled = true;
    }

    private void Apply_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
