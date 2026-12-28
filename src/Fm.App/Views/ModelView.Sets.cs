using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Fm.App.ViewModels;
using Fm.Core;
using Fm.Ifc;

namespace Fm.App.Views;

/// <summary>An element in the list of a work order or a selection set.</summary>
public sealed record StepRow(int Index, string Name, string Detail, bool IsCurrent)
{
    public string NumberText => $"{Index + 1}";
}

/// <summary>
/// Selection sets (groups of elements with a name, kept in the project), and going through the elements of a work order or
/// a set one by one.
/// </summary>
public partial class ModelView
{
    // ---------- One by one ----------

    /// <summary>The elements that are gone through: of a work order or a set. Current: -1 when all are shown.</summary>
    private sealed record Steps(string Title, List<int> Labels, int Missing, SelectionSet? Set)
    {
        public HashSet<int> All { get; } = Labels.ToHashSet();
        public int Current { get; set; } = -1;
    }

    private Steps? _steps;
    private bool _stepping;

    // For tests
    internal int StepCount => _steps?.Labels.Count ?? 0;
    internal int CurrentStep => _steps?.Current ?? -1;

    private List<int> LabelsOf(IEnumerable<OrderElement> elements) => _model is null ? new()
        : elements.Select(e => _model.ByGlobalId.TryGetValue(e.Guid, out var el) ? el.Label : (int?)null).OfType<int>().Distinct().ToList();

    private void ShowSteps(string title, IReadOnlyCollection<OrderElement> elements, bool zoom, SelectionSet? set = null)
    {
        var labels = LabelsOf(elements);
        if (labels.Count == 0)
        {
            CloseSteps();
            StatusText.Text = elements.Count == 0 ? "There are no elements in it." : "None of its elements is in the loaded models.";
            return;
        }
        _steps = new Steps(title, labels, elements.Count - labels.Count, set);
        RightTabs.SelectedItem = PropertiesTab;
        ShowAllSteps(zoom);
    }

    /// <summary>All elements, selected together.</summary>
    internal void ShowAllSteps(bool zoom = true)
    {
        if (_steps is not { } s) return;
        s.Current = -1;
        Stepping(() => SetSelection(s.Labels));
        if (zoom) { StopWalk(); ZoomTo(s.Labels); }
    }

    /// <summary>Goes to one element: selected alone, near in 3D and in sight on the plan.</summary>
    internal void GoToStep(int index)
    {
        if (_steps is not { } s) return;
        s.Current = (index % s.Labels.Count + s.Labels.Count) % s.Labels.Count;
        var label = s.Labels[s.Current];
        Stepping(() => SetSelection(new[] { label }));
        if (_model?.Find(label) is not { } el || !_parts.ContainsKey(label)) return;
        var (at, level) = MiddleOf(el);
        if (IsSplit && SameFloor(level, SplitLevel)) Plan.Reveal(new Point(at.X, at.Y));
        StopWalk();
        ZoomTo(new[] { label });
    }

    private void Stepping(Action select)
    {
        _stepping = true;
        try { select(); }
        finally { _stepping = false; }
        ShowStepsPanel();
    }

    /// <summary>After the selection changed: the list stays while you select its elements, and goes with anything else.</summary>
    private void SyncSteps()
    {
        if (_steps is not { } s || _stepping || IsOrderFormOpen) return;
        if (_selection.Count == 0 || _selection.Any(l => !s.All.Contains(l))) { CloseSteps(); return; }
        s.Current = _selection.Count == 1 ? s.Labels.IndexOf(_selection.First()) : -1;
        ShowStepsPanel();
    }

    private void CloseSteps()
    {
        _steps = null;
        StepsPanel.Visibility = Visibility.Collapsed;
        StepsList.ItemsSource = null;
    }

    private void ShowStepsPanel()
    {
        if (_steps is not { } s || _model is null) return;
        StepsPanel.Visibility = Visibility.Visible;
        StepsTitle.Text = s.Title;
        StepsPosition.Text = s.Current < 0 ? $"All {s.Labels.Count}" : $"{s.Current + 1} / {s.Labels.Count}";
        StepsMissing.Text = $"{Look.Count(s.Missing, "element")} not in the loaded models";
        StepsMissing.Visibility = s.Missing > 0 ? Visibility.Visible : Visibility.Collapsed;
        StepsRemove.Visibility = s.Set is not null ? Visibility.Visible : Visibility.Collapsed;
        StepsRemove.Content = s.Current < 0 ? "Delete set…" : "Take out of the set";
        Look.SetIsActive(StepsAll, s.Current < 0);
        StepsList.ItemsSource = s.Labels.Select((l, i) => (El: _model.Find(l), i)).Where(x => x.El is not null)
            .Select(x => new StepRow(x.i, x.El!.DisplayName, x.El.Storey ?? "", x.i == s.Current)).ToList();
    }

    private void StepBack_Click(object sender, RoutedEventArgs e) { if (_steps is { } s) GoToStep(s.Current < 0 ? s.Labels.Count - 1 : s.Current - 1); }
    private void StepNext_Click(object sender, RoutedEventArgs e) { if (_steps is { } s) GoToStep(s.Current + 1); }
    private void StepAll_Click(object sender, RoutedEventArgs e) => ShowAllSteps();
    private void StepsClose_Click(object sender, RoutedEventArgs e) => CloseSteps();

    private void Step_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: StepRow row }) GoToStep(row.Index);
    }

    // ---------- Sets ----------

    internal void ShowSet(SelectionSet set) => ShowSteps(set.Name, set.Elements, zoom: true, set);

    /// <summary>After a change in the project: the lists of sets.</summary>
    private void SetsChanged()
    {
        var sets = _vm?.SelectionSets ?? Array.Empty<SelectionSet>();
        SetsList.ItemsSource = sets;
        SetsPanel.Visibility = sets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowSetsHint();
        if (_steps is { Set: { } shown } s)
        {
            // The set that is shown was changed or deleted
            if (sets.FirstOrDefault(x => x.Id == shown.Id) is not { } now || LabelsOf(now.Elements) is not { Count: > 0 } labels) CloseSteps();
            else if (now.Name != s.Title || !labels.SequenceEqual(s.Labels))
            {
                _steps = new Steps(now.Name, labels, now.Elements.Count - labels.Count, now);
                ShowAllSteps(zoom: false);
            }
        }
        if (_model is null || _treeMode != TreeMode.Sets) return;
        var open = _treeRoots.Where(n => n.IsExpanded).Select(n => n.Set?.Id).ToHashSet();
        BuildTree(_model);
        foreach (var n in _treeRoots) n.IsExpanded = open.Contains(n.Set?.Id);
        SyncTree();
        if (TreeSearch.Text.Trim().Length > 0) FilterTree();
    }

    private void ShowSetsHint() =>
        SetsHint.Visibility = _treeMode == TreeMode.Sets && (_vm?.SelectionSets.Count ?? 0) == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void Set_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SelectionSet set }) ShowSet(set);
    }

    /// <summary>"Add to selection set…": the sets there are, and a new one.</summary>
    private void AddToSet_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.Db is null || sender is not FrameworkElement button) return;
        var elements = SelectedOrderElements();
        if (elements.Count == 0) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, MinWidth = button.ActualWidth };
        foreach (var s in _vm.SelectionSets)
        {
            var item = new MenuItem { Header = s.Name.Replace("_", "__"), InputGestureText = s.Elements.Count.ToString() };
            item.Click += (_, _) => AddToSet(s, elements);
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var fresh = new MenuItem { Header = "New selection set…" };
        fresh.Click += (_, _) =>
        {
            var dlg = new TextPromptDialog("New selection set", $"Name of the set for {Look.Count(elements.Count, "element")}:", "") { Owner = Owner };
            if (dlg.ShowDialog() == true) AddToSet(new SelectionSet { Name = dlg.Value }, elements);
        };
        menu.Items.Add(fresh);
        menu.IsOpen = true;
    }

    internal void AddToSet(SelectionSet set, IReadOnlyCollection<OrderElement> elements) => TrySet(() =>
    {
        bool isNew = set.Id == 0;
        var n = _vm!.AddToSet(set, elements);
        StatusText.Text = isNew ? $"Selection set \"{set.Name}\" made with {Look.Count(n, "element")}."
            : n == 0 ? $"Already in \"{set.Name}\"." : $"{Look.Count(n, "element")} added to \"{set.Name}\".";
    });

    private void TrySet(Action change)
    {
        try { change(); }
        catch (Exception ex) { Ui.Show(Owner, ex.Message, "Selection set", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    /// <summary>Takes the selected elements out of the set that is shown.</summary>
    private void StepsRemove_Click(object sender, RoutedEventArgs e)
    {
        if (_steps is not { Set: { } set } s || _model is null) return;
        if (s.Current < 0) { DeleteSet(set); return; }
        if (_model.Find(s.Labels[s.Current]) is { } el) TrySet(() => _vm!.RemoveFromSet(set, new[] { el.GlobalId }));
    }

    private void DeleteSet(SelectionSet set)
    {
        if (Ui.Show(Owner, $"Delete the selection set \"{set.Name}\"?\nThe elements and work orders are not changed.", "Selection set", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            TrySet(() => _vm!.DeleteSet(set));
    }

    private void RenameSet(SelectionSet set)
    {
        var dlg = new TextPromptDialog("Selection set", "Name of the set:", set.Name) { Owner = Owner };
        if (dlg.ShowDialog() == true) TrySet(() => _vm!.RenameSet(set, dlg.Value));
    }

    /// <summary>Right click on a set, or on an element in it.</summary>
    private void Node_RightUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TreeNodeVm node } || (node.Set ?? node.Parent?.Set) is not { } set) return;
        e.Handled = true;
        SetMenu(set, node.Element, (FrameworkElement)sender).IsOpen = true;
    }

    private void Set_RightUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SelectionSet set } row) return;
        e.Handled = true;
        SetMenu(set, null, row).IsOpen = true;
    }

    private ContextMenu SetMenu(SelectionSet set, ElementInfo? element, FrameworkElement at)
    {
        var menu = new ContextMenu { PlacementTarget = at, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        void Add(string text, Action action)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        if (element is not null) Add("Take out of the set", () => TrySet(() => _vm!.RemoveFromSet(set, new[] { element.GlobalId })));
        else
        {
            Add("Show all", () => ShowSet(set));
            Add("Rename…", () => RenameSet(set));
            Add("Delete…", () => DeleteSet(set));
        }
        return menu;
    }
}
