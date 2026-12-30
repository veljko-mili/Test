using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Fm.App.ViewModels;
using Fm.Core;
using Fm.Ifc;

namespace Fm.App.Views;

/// <summary>
/// Selection sets (groups of elements with a name, kept in the project), and going through the elements of a work order or
/// a set one by one.
/// </summary>
public partial class ModelView
{
    // ---------- One by one ----------

    /// <summary>The elements that are gone through: of a work order or a set. Current: -1 when several are shown.</summary>
    private sealed class Steps
    {
        public required string Title { get; set; }
        public required List<(OrderElement Element, int Label)> Items { get; set; }
        public int Missing { get; init; }
        public SelectionSet? Set { get; init; }
        /// <summary>The work order (its Id), and its priority for the colour of the dots.</summary>
        public long? Order { get; init; }
        public Priority Priority { get; set; }
        public int Current { get; set; } = -1;
        public List<int> Labels => Items.Select(i => i.Label).ToList();
        public HashSet<int> All { get; init; } = new();
    }

    private Steps? _steps;
    private bool _stepping, _fillingPlaces;
    /// <summary>The level (as in the lists) and room of elements, as far as they were asked for.</summary>
    private readonly Dictionary<int, (string? Level, string? Room)> _rooms = new();

    private static readonly Brush DoneColor = PinBrush(0x2E, 0x7D, 0x32), SetColor = PinBrush(0x3A, 0x78, 0xB5);

    // For tests
    internal int StepCount => _steps?.Items.Count ?? 0;
    internal int CurrentStep => _steps?.Current ?? -1;
    internal Task StepsLocated { get; private set; } = Task.CompletedTask;

    private List<int> LabelsOf(IEnumerable<OrderElement> elements) => _model is null ? new()
        : elements.Select(e => _model.ByGlobalId.TryGetValue(e.Guid, out var el) ? el.Label : (int?)null).OfType<int>().Distinct().ToList();

    private void ShowSteps(string title, IReadOnlyCollection<OrderElement> elements, bool zoom, SelectionSet? set = null, WorkOrder? order = null)
    {
        if (_model is null) return;
        var items = elements.DistinctBy(e => e.Guid).Select(e => (e, El: _model.ByGlobalId.GetValueOrDefault(e.Guid))).Where(x => x.El is not null)
            .Select(x => (Placed(x.e, x.El!.Label), x.El!.Label)).ToList();
        if (items.Count == 0 && order?.Place is null)
        {
            CloseSteps();
            StatusText.Text = elements.Count == 0 ? "There are no elements in it." : "None of its elements is in the loaded models.";
            return;
        }
        _steps = new Steps
        {
            Title = title, Items = SortSteps(items), Missing = elements.Count - items.Count, Set = set,
            Order = order?.Id, Priority = order?.Priority ?? Priority.Medium, All = items.Select(i => i.Label).ToHashSet(),
        };
        RightTabs.SelectedItem = PropertiesTab;
        ShowAllSteps(zoom);
        StepsLocated = LocateStepsAsync(_steps);
    }

    /// <summary>A copy of the element with its level and room as they are known now.</summary>
    private OrderElement Placed(OrderElement e, int label)
    {
        var c = e.Clone();
        if (_rooms.TryGetValue(label, out var known)) (c.Level, c.Room) = known;
        else c.Level = ListName(c.Level);
        c.Name = _model?.Find(label)?.DisplayName ?? c.Name;
        return c;
    }

    private List<(OrderElement Element, int Label)> SortSteps(List<(OrderElement Element, int Label)> items)
    {
        var labels = items.ToDictionary(i => i.Element.Guid, i => i.Label);
        return ElementItem.Sorted(items.Select(i => i.Element), PlanLevels()).Select(e => (e, labels[e.Guid])).ToList();
    }

    /// <summary>Finds the rooms of the elements (the plans of their levels are needed for that); the list is then sorted by them.</summary>
    private async Task LocateStepsAsync(Steps s)
    {
        await FindRoomsAsync(s.Items.Select(i => i.Label).ToList());
        if (!ReferenceEquals(s, _steps)) return;
        int? current = s.Current >= 0 ? s.Items[s.Current].Label : null;
        s.Items = SortSteps(s.Items.Select(i => (Placed(i.Element, i.Label), i.Label)).ToList());
        if (current is { } c) s.Current = s.Items.FindIndex(i => i.Label == c);
        ShowStepsPanel();
        RefreshPins();
    }

    private async Task FindRoomsAsync(IReadOnlyCollection<int> labels)
    {
        if (_model is not { } model) return;
        var where = labels.Where(l => !_rooms.ContainsKey(l) && _parts.ContainsKey(l)).Select(l =>
        {
            var b = BoundsOf(new[] { l });
            return (Label: l, At: new Point(b.X + b.SizeX / 2, b.Y + b.SizeY / 2), Level: LevelOf(model.Find(l), b.Z + b.SizeZ / 2));
        }).ToList();
        foreach (var g in where.GroupBy(x => x.Level))
        {
            PlanData? data = null;
            if (g.Key is not null)
                try { data = await PlanOf(g.Key); }
                catch (Exception) { /* no rooms then */ }
            if (!ReferenceEquals(model, _model)) return;
            foreach (var x in g) _rooms[x.Label] = (g.Key, data?.RoomAt(x.At, 0.4)?.Label);
        }
    }

    /// <summary>
    /// After the models are loaded or an order was changed: writes the level and room of the elements of open orders into the project, so the list
    /// on the Work orders tab has them too.
    /// </summary>
    private async Task FillElementPlacesAsync()
    {
        if (_fillingPlaces || _vm?.Db is not { } db || _model is not { } model) return;
        var todo = _vm.AllOrders.Where(o => o.IsOpen).SelectMany(o => o.Elements).Where(e => e.Level is null && model.ByGlobalId.ContainsKey(e.Guid)).DistinctBy(e => e.Guid).ToList();
        if (todo.Count == 0) return;
        _fillingPlaces = true;
        try { await FindRoomsAsync(LabelsOf(todo)); }
        finally { _fillingPlaces = false; }
        if (!ReferenceEquals(model, _model) || !ReferenceEquals(db, _vm.Db)) return;
        var found = todo.Select(e => (e.Guid, Place: _rooms.GetValueOrDefault(model.ByGlobalId[e.Guid].Label))).Where(x => x.Place.Level is not null).ToList();
        if (found.Count == 0) return;
        db.SetElementPlaces(found.Select(x => (x.Guid, x.Place.Level, x.Place.Room)));
        _vm.NotifyChanged();
    }

    /// <summary>All elements, selected together.</summary>
    internal void ShowAllSteps(bool zoom = true)
    {
        if (_steps is not { } s) return;
        s.Current = -1;
        _framed = null;
        Stepping(() => SetSelection(s.All));
        if (zoom && s.Items.Count > 0) { StopWalk(); ZoomTo(s.Labels); }
    }

    /// <summary>Goes to one element: selected alone, seen in 3D from inside its room, and in sight on the plan.</summary>
    internal void GoToStep(int index)
    {
        if (_steps is not { Items.Count: > 0 } s) return;
        s.Current = (index % s.Items.Count + s.Items.Count) % s.Items.Count;
        var label = s.Items[s.Current].Label;
        Stepping(() => SetSelection(new[] { label }));
        StepsList.Reveal(s.Current);
        if (_model?.Find(label) is not { } el || !_parts.ContainsKey(label)) return;
        var (at, level) = MiddleOf(el);
        if (IsSplit && SameFloor(level, SplitLevel)) Plan.Reveal(new Point(at.X, at.Y));
        _ = LookAtElementAsync(label);
    }

    /// <summary>The elements of one room: selected together, and the 3D view goes into the room.</summary>
    private void ShowGroup(ElementGroup g)
    {
        if (_steps is not { } s) return;
        var labels = g.Items.Select(i => s.Items[i.Index].Label).ToList();
        s.Current = -1;
        _framed = null;
        Stepping(() => SetSelection(labels));
        var b = BoundsOf(labels);
        if (b.IsEmpty) return;
        var middle = Center(b);
        var level = _rooms.TryGetValue(labels[0], out var r) ? r.Level : LevelAt(middle.Z);
        if (IsSplit && SameFloor(level, SplitLevel)) Plan.Reveal(new Point(middle.X, middle.Y));
        if (!g.IsLevel && r.Room is not null) _ = LookAtPointAsync(middle, level, null);
        else ZoomTo(labels);
    }

    private void Stepping(Action select)
    {
        _stepping = true;
        try { select(); }
        finally { _stepping = false; }
        ShowStepsPanel();
        RefreshPins();
        UpdatePlanNote();
    }

    /// <summary>After the selection changed: the list stays while you select its elements, and goes with anything else.</summary>
    private void SyncSteps()
    {
        if (_steps is not { } s || _stepping || IsOrderFormOpen) return;
        if (_selection.Count == 0 && s.All.Count > 0 || _selection.Any(l => !s.All.Contains(l))) { CloseSteps(); return; }
        s.Current = _selection.Count == 1 ? s.Items.FindIndex(i => i.Label == _selection.First()) : -1;
        ShowStepsPanel();
        RefreshPins();
        StepsList.Reveal(s.Current);
    }

    private void CloseSteps()
    {
        if (_steps is null && StepsPanel.Visibility != Visibility.Visible) return;
        _steps = null;
        _framed = null;
        StepsPanel.Visibility = Visibility.Collapsed;
        StepsList.Show(Array.Empty<ElementItem>());
        OrdersPanel.Visibility = Visibility.Visible;
        RefreshPins();
        UpdatePlanNote();
    }

    private void ShowStepsPanel()
    {
        if (_steps is not { } s || _model is null) return;
        StepsPanel.Visibility = Visibility.Visible;
        OrdersPanel.Visibility = Visibility.Collapsed;
        StepsTitle.Text = s.Title;
        var order = s.Order is { } id ? _vm?.AllOrders.FirstOrDefault(o => o.Id == id) : null;
        StepsOrder.Visibility = order is null ? Visibility.Collapsed : Visibility.Visible;
        if (order is not null && _vm is not null)
        {
            var row = _vm.Row(order);
            StepsState.Text = string.Join(" · ", new[] { row.PriorityText, row.StatusShort, row.DueLateText, order.AssigneeText }.Where(t => !string.IsNullOrEmpty(t)));
            StepsDescription.Text = order.Description ?? "";
            StepsDescription.Visibility = string.IsNullOrWhiteSpace(order.Description) ? Visibility.Collapsed : Visibility.Visible;
        }
        StepsMove.Visibility = s.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        StepsList.Visibility = s.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        StepsPosition.Text = s.Current >= 0 ? $"{s.Current + 1} / {s.Items.Count}" : _selection.Count == s.Items.Count ? $"All {s.Items.Count}" : $"{_selection.Count} of {s.Items.Count}";
        StepsMissing.Text = $"{Look.Count(s.Missing, "element")} not in the loaded models";
        StepsMissing.Visibility = s.Missing > 0 ? Visibility.Visible : Visibility.Collapsed;
        StepsRemove.Visibility = s.Set is not null ? Visibility.Visible : Visibility.Collapsed;
        StepsRemove.Content = s.Current < 0 ? "Delete set…" : "Take out of the set";
        Look.SetIsActive(StepsAll, s.Current < 0 && _selection.Count == s.Items.Count);
        StepsList.Show(_vm is null ? new List<ElementItem>() : ElementItem.From(s.Items.Select(i => i.Element), _vm, canCheck: s.Order is not null, current: s.Current),
            s.Order is { } o ? $"order {o}" : $"set {s.Set?.Id}");
    }

    /// <summary>After a change in the project: which elements of the order are done now, and whether it is still there.</summary>
    private void StepsOrderChanged()
    {
        if (_steps is not { Order: { } id } s || _vm is null) return;
        if (_vm.AllOrders.FirstOrDefault(o => o.Id == id) is not { } order) { CloseSteps(); return; }
        if (!LabelsOf(order.Elements).ToHashSet().SetEquals(s.All))
        {
            ShowSteps($"{order.Number}  {order.Title}", order.Elements, zoom: false, order: order);
            return;
        }
        var done = order.Elements.ToDictionary(e => e.Guid, e => e.DoneAt);
        foreach (var (e, _) in s.Items) e.DoneAt = done.GetValueOrDefault(e.Guid);
        s.Title = $"{order.Number}  {order.Title}";
        s.Priority = order.Priority;
        ShowStepsPanel();
    }

    private void StepsDone(IReadOnlyList<ElementItem> items, bool done)
    {
        if (_steps is not { Order: { } id } || _vm?.AllOrders.FirstOrDefault(o => o.Id == id) is not { } order) return;
        try { OrderDone(order, _vm.SetElementsDone(order, items.Select(i => i.Guid).ToHashSet(), done)); }
        catch (Exception ex) { Ui.Show(Owner, ex.Message, "Work order", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    /// <summary>Tells about the next order of a series that was made by finishing this one.</summary>
    public event Action<WorkOrder, WorkOrder>? NextOrderMade;
    private void OrderDone(WorkOrder order, WorkOrder? next) { if (next is not null) NextOrderMade?.Invoke(order, next); }

    // ---------- Undo ----------
    private void Undo_Click(object sender, RoutedEventArgs e) => UndoRequested?.Invoke(false);
    private void Redo_Click(object sender, RoutedEventArgs e) => UndoRequested?.Invoke(true);
    /// <summary>Undo (false) or redo (true): the main window does it, also for the keys on the other tabs.</summary>
    public event Action<bool>? UndoRequested;

    private void InitSteps()
    {
        StepsList.ItemClicked += i => GoToStep(i.Index);
        StepsList.GroupClicked += ShowGroup;
        StepsList.DoneChanged += StepsDone;
        StepsList.GroupHint = "Show these elements in the model";
        StepsList.ColumnsClicked += async () =>
        {
            if (_vm is not null) await ColumnsDialog.ChooseAsync(Owner, _vm, StepsList.Items.Select(i => i.Guid).ToList());
        };
    }

    private void StepBack_Click(object sender, RoutedEventArgs e) { if (_steps is { } s) GoToStep(s.Current < 0 ? s.Items.Count - 1 : s.Current - 1); }
    private void StepNext_Click(object sender, RoutedEventArgs e) { if (_steps is { } s) GoToStep(s.Current + 1); }
    private void StepAll_Click(object sender, RoutedEventArgs e) => ShowAllSteps();
    private void StepsClose_Click(object sender, RoutedEventArgs e) => CloseSteps();

    // ---------- On the plan ----------

    /// <summary>A dot for each element on the level of the plan; green when it is done.</summary>
    private List<PlanDot> StepDots(string? level)
    {
        var dots = new List<PlanDot>();
        if (_steps is not { Items.Count: > 1 } s || level is null || _model is null) return dots;
        for (int i = 0; i < s.Items.Count; i++)
        {
            var (e, label) = s.Items[i];
            if (i == s.Current || !_parts.ContainsKey(label) || _model.Find(label) is not { } el) continue;
            var (at, its) = MiddleOf(el);
            if (SameFloor(its, level))
                dots.Add(new PlanDot(i, at, e.DoneAt is not null ? DoneColor : s.Order is null ? SetColor : PinColors[s.Priority],
                    $"{i + 1}  {e.Name}{(e.DoneAt is not null ? "  (done)" : "")}"));
        }
        return dots;
    }

    /// <summary>The element you are at: a large pin with its number.</summary>
    private PlanPin? CurrentStepPin(string? level)
    {
        if (_steps is not { Current: >= 0, Items.Count: > 1 } s || _model?.Find(s.Items[s.Current].Label) is not { } el || !_parts.ContainsKey(el.Label)) return null;
        var (at, its) = MiddleOf(el);
        return its is null ? null : new PlanPin(new WorkOrder { Title = el.DisplayName }, (s.Current + 1).ToString(), DraftColor, at, its) { IsDraft = true };
    }

    /// <summary>The plan stays on its level. When you (or the element you look at) are on another one, it says so.</summary>
    private void UpdatePlanNote()
    {
        if (PlanNote is null) return;
        string? where = null, text = null;
        if (IsSplit && SplitLevel is { } shown)
        {
            if (_walking && LevelAt(_eye.Z - EyeHeight + 0.1) is { } here && !SameFloor(here, shown)) (where, text) = (here, $"You are on {here}");
            else if (!_walking && _steps is { Current: >= 0 } s && _model?.Find(s.Items[s.Current].Label) is { } el && _parts.ContainsKey(el.Label)
                     && MiddleOf(el).Level is { } its && !SameFloor(its, shown)) (where, text) = (its, $"This element is on {its}");
        }
        if (PlanNoteText.Text != (text ?? "")) PlanNoteText.Text = text ?? "";
        PlanNote.Tag = where;
        PlanNote.Visibility = where is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PlanNoteShow_Click(object sender, RoutedEventArgs e)
    {
        if (PlanNote.Tag is not string level) return;
        SetSplitLevel(level);
        var at = _walking ? new Point(_eye.X, _eye.Y)
            : _steps is { Current: >= 0 } s && _model?.Find(s.Items[s.Current].Label) is { } el ? new Point(MiddleOf(el).At.X, MiddleOf(el).At.Y) : (Point?)null;
        if (at is { } p) Plan.Reveal(p);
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
        StepsOrderChanged();
        if (_steps is { Set: { } shown } s)
        {
            // The set that is shown was changed or deleted
            if (sets.FirstOrDefault(x => x.Id == shown.Id) is not { } now || LabelsOf(now.Elements) is not { Count: > 0 } labels) CloseSteps();
            else if (now.Name != s.Title || !s.All.SetEquals(labels)) ShowSteps(now.Name, now.Elements, zoom: false, now);
            else ShowStepsPanel(); // perhaps other columns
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
        if (_model.Find(s.Items[s.Current].Label) is { } el) TrySet(() => _vm!.RemoveFromSet(set, new[] { el.GlobalId }));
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

    /// <summary>Right click in the element tree: folds it, and for a set what can be done with it.</summary>
    internal ContextMenu TreeMenu(TreeNodeVm node, FrameworkElement at)
    {
        var set = node.Set ?? node.Parent?.Set;
        var menu = set is not null ? SetMenu(set, node.Element, at)
            : new ContextMenu { PlacementTarget = at, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        if (set is not null) menu.Items.Add(new Separator());
        void Add(string text, Action action, bool enabled)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        // On an element: the group it is in
        var group = node.IsElement ? node.Parent : node;
        Add("Collapse", () => SetExpanded(group!, false), group is { IsExpanded: true });
        Add("Expand", () => SetExpanded(node, true), !node.IsElement);
        Add("Collapse all", () => { foreach (var r in _treeRoots) SetExpanded(r, false); }, _treeRoots.Any(r => r.IsExpanded));
        return menu;
    }

    /// <summary>With everything below it.</summary>
    private static void SetExpanded(TreeNodeVm node, bool open)
    {
        if (node.IsElement) return;
        foreach (var c in node.Children) SetExpanded(c, open);
        node.IsExpanded = open;
    }

    /// <summary>Right click on a set, or on an element in it.</summary>
    private void Node_RightUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TreeNodeVm node } at) return;
        e.Handled = true;
        TreeMenu(node, at).IsOpen = true;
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
