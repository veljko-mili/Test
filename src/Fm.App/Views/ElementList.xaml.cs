using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Fm.App.ViewModels;
using Fm.Core;
using Fm.Ifc;

namespace Fm.App.Views;

/// <summary>An element of a work order or a selection set in <see cref="ElementList"/>.</summary>
public sealed class ElementItem
{
    /// <summary>Its place in the whole list, from 0 (filters do not change it).</summary>
    public int Index { get; init; }
    public required string Guid { get; init; }
    public string Name { get; init; } = "";
    public string? Level { get; init; }
    public string? Room { get; init; }
    public DateTime? DoneAt { get; init; }
    public bool CanCheck { get; init; }
    public bool CanRemove { get; init; }
    public bool IsCurrent { get; init; }
    /// <summary>The values of the chosen columns.</summary>
    public IReadOnlyList<(string Column, string Value)> Values { get; init; } = Array.Empty<(string, string)>();

    // Set by the list, which knows how many columns have room and how deep the row is
    public IReadOnlyList<Cell> Cells { get; set; } = Array.Empty<Cell>();
    public Thickness Indent { get; set; }

    public bool IsDone => DoneAt is not null;
    public string DoneText => DoneAt is { } d ? $"Done {Look.Date(d)}" : "Mark as done";
    /// <summary>The full name, and all chosen columns (a narrow list shows only some).</summary>
    public string ToolTip => string.Join("\n", new[] { Name }.Concat(Values.Where(v => v.Column != ElementColumns.Name && v.Value.Length > 0).Select(v => $"{v.Column}: {v.Value}")));

    /// <summary>Elements by level, room, name and code; levels in the order of <paramref name="levels"/> when it is known.</summary>
    public static IEnumerable<OrderElement> Sorted(IEnumerable<OrderElement> elements, IReadOnlyList<string>? levels = null)
    {
        var place = levels?.Select((l, i) => (l, i)).ToDictionary(x => x.l, x => x.i);
        return elements
            .OrderBy(e => e.Level is null ? int.MaxValue : place is null ? 0 : place.GetValueOrDefault(e.Level, int.MaxValue - 1))
            .ThenBy(e => e.Level ?? "", NaturalComparer.Instance)
            .ThenBy(e => e.Room is null ? 1 : 0).ThenBy(e => e.Room ?? "", NaturalComparer.Instance)
            .ThenBy(e => e.Name ?? "", NaturalComparer.Instance).ThenBy(e => e.FmCode ?? "", NaturalComparer.Instance);
    }

    public static List<ElementItem> From(IEnumerable<OrderElement> elements, MainViewModel vm, bool canCheck, bool canRemove = false, int current = -1) =>
        elements.Select((e, i) => new ElementItem
        {
            Index = i, Guid = e.Guid, Name = e.Name ?? e.Guid, Level = e.Level, Room = e.Room, DoneAt = e.DoneAt,
            CanCheck = canCheck, CanRemove = canRemove, IsCurrent = i == current,
            Values = vm.ElementColumns.Select(c => (c, vm.ColumnText(e, c))).ToList(),
        }).ToList();
}

/// <summary>A level or a room in the list, with its elements.</summary>
public sealed class ElementGroup
{
    public required string Title { get; init; }
    public required IReadOnlyList<ElementItem> Items { get; init; }
    /// <summary>What it is remembered by when it is folded.</summary>
    public required string Key { get; init; }
    public bool IsLevel { get; init; }
    public bool IsOpen { get; init; }
    public Thickness Indent { get; init; }
    public bool CanCheck => Items[0].CanCheck;
    public int Done => Items.Count(i => i.IsDone);
    public bool? Checked => Done == Items.Count ? true : Done == 0 ? false : null;
    public string CountText => CanCheck ? $"{Done} / {Items.Count}" : $"{Items.Count}";
    public string Hint { get; init; } = "";
    public string CheckHint => IsLevel ? "Done: the whole level" : "Done: the whole room";
}

/// <summary>
/// The elements of a work order or a selection set: by level and room (which can be folded), each with a "done" check box,
/// the chosen columns, and how many are done.
/// </summary>
public partial class ElementList : UserControl
{
    private enum Filter { All, ToDo, Done }

    /// <summary>With more elements than this only the levels and rooms are open at first.</summary>
    public const int FoldAbove = 20;

    // Which groups are not as they are at first, by list; kept while the program runs
    private static readonly Dictionary<string, HashSet<string>> Toggled = new();
    internal static void ForgetFolding() => Toggled.Clear();

    private Filter _filter;
    private IReadOnlyList<ElementItem> _items = Array.Empty<ElementItem>();
    private string _key = "";
    private ScrollViewer? _around;

    public event Action<ElementItem>? ItemClicked;
    public event Action<ElementGroup>? GroupClicked;
    /// <summary>Elements were marked as done (or as not done).</summary>
    public event Action<IReadOnlyList<ElementItem>, bool>? DoneChanged;
    public event Action<ElementItem>? RemoveClicked;
    public event Action? ColumnsClicked;

    /// <summary>What a click on a room does ("Show these in the model").</summary>
    public string GroupHint { get; set; } = "";
    /// <summary>How high the list may be when there is room; it is never higher than the window lets it be.</summary>
    public double ListMaxHeight { get; set; } = 400;
    /// <summary>How many columns have room; the others are in the tool tip.</summary>
    public int MaxColumns { get; set; } = 2;
    /// <summary>"Model elements · 4 / 169 done" above the list (not where it is written beside the buttons).</summary>
    public bool ShowsTitle { get; set; } = true;

    public ElementList()
    {
        InitializeComponent();
        SizeChanged += (_, _) => ShowProgress();
        Loaded += (_, _) =>
        {
            DependencyObject? d = this;
            while (d is not null and not ScrollViewer) d = VisualTreeHelper.GetParent(d);
            if (ReferenceEquals(d, _around)) { FitHeight(); return; }
            if (_around is not null) _around.SizeChanged -= Around_SizeChanged;
            _around = d as ScrollViewer;
            if (_around is not null) _around.SizeChanged += Around_SizeChanged;
            FitHeight();
        };
    }

    private void Around_SizeChanged(object sender, SizeChangedEventArgs e) => FitHeight();

    /// <summary>
    /// The list fits into what scrolls around it, so all of it can be brought into sight, also in a small window.
    /// </summary>
    private void FitHeight()
    {
        var room = _around is { ActualHeight: > 1 } a ? a.ActualHeight - 100 : ListMaxHeight;
        List.MaxHeight = Math.Clamp(room, 110, Math.Max(110, ListMaxHeight));
    }

    // For tests
    internal IReadOnlyList<ElementItem> Items => _items;
    internal IReadOnlyList<object> Rows => (List.ItemsSource as IReadOnlyList<object>) ?? Array.Empty<object>();
    internal IEnumerable<ElementGroup> Levels => Rows.OfType<ElementGroup>().Where(g => g.IsLevel);
    internal IEnumerable<ElementGroup> Groups => Rows.OfType<ElementGroup>().Where(g => !g.IsLevel);
    internal string ProgressLine => ProgressText.Text;
    internal string FoldText => (string)FoldButton.Content;
    internal ScrollViewer? Scroll { get { List.ApplyTemplate(); return List.Template.FindName("Scroll", List) as ScrollViewer; } }

    /// <param name="key">Which list it is ("order 3"): its folded levels and rooms are remembered.</param>
    public void Show(IReadOnlyList<ElementItem> items, string key = "")
    {
        _items = items;
        _key = key;
        bool check = items.Count > 0 && items[0].CanCheck;
        ProgressPanel.Visibility = check ? Visibility.Visible : Visibility.Collapsed;
        ProgressText.Visibility = ShowsTitle ? Visibility.Visible : Visibility.Collapsed;
        Filters.Visibility = check && items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        Tools.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!check) _filter = Filter.All;
        var columns = items.Count > 0 ? items[0].Values.Take(MaxColumns).Select(v => new Cell(v.Column, Weight(v.Column))).ToList() : new();
        // One column that is the name needs no heading
        HeaderRow.Visibility = columns.Count > 1 || columns.Count == 1 && columns[0].Text != ElementColumns.Name ? Visibility.Visible : Visibility.Collapsed;
        HeaderCells.Content = columns;
        foreach (var i in items) i.Cells = i.Values.Take(MaxColumns).Select(v => new Cell(v.Value, Weight(v.Column))).ToList();
        Fill();
    }

    private static double Weight(string column) => column == ElementColumns.Name ? 2.4 : 1;

    // ---------- Levels and rooms ----------

    private static string LevelKey(ElementItem i) => "L|" + i.Level;
    private static string RoomKey(ElementItem i) => $"R|{i.Level}|{i.Room}";

    private bool IsOpen(string group) =>
        (group[0] == 'L' || _items.Count <= FoldAbove) != (Toggled.TryGetValue(_key, out var t) && t.Contains(group));

    private void SetOpen(string group, bool open)
    {
        if (IsOpen(group) == open) return;
        if (!Toggled.TryGetValue(_key, out var t)) Toggled[_key] = t = new();
        if (!t.Remove(group)) t.Add(group);
    }

    private IEnumerable<string> AllGroups() => _items.SelectMany(i => new[] { LevelKey(i), RoomKey(i) }).Distinct();

    internal void SetAllOpen(bool open)
    {
        foreach (var g in AllGroups().ToList()) SetOpen(g, open);
        Fill();
    }

    /// <summary>Opens or folds a level (with its rooms) or a room.</summary>
    internal void SetGroupOpen(ElementGroup g, bool open, bool withRooms = false)
    {
        SetOpen(g.Key, open);
        if (withRooms && g.IsLevel) foreach (var r in g.Items.Select(RoomKey).Distinct()) SetOpen(r, open);
        Fill();
    }

    /// <summary>Brings an element into sight; its level and room are opened for that.</summary>
    public void Reveal(int index)
    {
        if (index < 0 || index >= _items.Count) return;
        var item = _items[index];
        if (!IsOpen(LevelKey(item)) || !IsOpen(RoomKey(item)))
        {
            SetOpen(LevelKey(item), true);
            SetOpen(RoomKey(item), true);
            Fill();
        }
        int row = Rows.ToList().FindIndex(r => ReferenceEquals(r, item));
        if (row < 0) return;
        UpdateLayout();
        if (Scroll is not { ViewportHeight: > 0 } sv) return;
        double each = sv.ExtentHeight / Rows.Count, top = row * each;
        if (top < sv.VerticalOffset || top + each > sv.VerticalOffset + sv.ViewportHeight) sv.ScrollToVerticalOffset(Math.Max(0, top - sv.ViewportHeight / 2));
    }

    private void Fill()
    {
        bool Shown(ElementItem i) => _filter == Filter.All || i.IsDone == (_filter == Filter.Done);
        static Thickness Pad(int depth) => new(6 + depth * 14, 4, 6, 4);
        var shown = _items.Where(Shown).ToList();
        var rows = new List<object>();
        bool levels = shown.Any(i => !string.IsNullOrWhiteSpace(i.Level)), anyRoom = shown.Any(i => !string.IsNullOrWhiteSpace(i.Room));
        void Elements(IEnumerable<ElementItem> items, int depth)
        {
            foreach (var i in items) { i.Indent = Pad(depth); rows.Add(i); }
        }
        if (!levels && !anyRoom) Elements(shown, 0);
        else
            foreach (var level in shown.GroupBy(i => i.Level))
            {
                // The check box and the numbers are about the whole level or room, also when only a part of it is listed
                var lk = LevelKey(level.First());
                bool open = IsOpen(lk);
                rows.Add(new ElementGroup { Title = level.Key ?? "Not on a level", Key = lk, IsLevel = true, IsOpen = open, Indent = Pad(0) with { Left = 0 }, Hint = GroupHint,
                    Items = _items.Where(i => i.Level == level.Key).ToList() });
                if (!open) continue;
                if (level.All(i => string.IsNullOrWhiteSpace(i.Room))) { Elements(level, 2); continue; }
                foreach (var room in level.GroupBy(i => i.Room))
                {
                    var rk = RoomKey(room.First());
                    open = IsOpen(rk);
                    rows.Add(new ElementGroup { Title = room.Key ?? "Not in a room", Key = rk, IsOpen = open, Indent = Pad(1) with { Left = 14 }, Hint = GroupHint,
                        Items = _items.Where(i => i.Level == level.Key && i.Room == room.Key).ToList() });
                    if (open) Elements(room, 3);
                }
            }
        List.ItemsSource = rows;
        EmptyText.Text = _filter == Filter.ToDo ? "Everything is done." : "Nothing is done yet.";
        EmptyText.Visibility = shown.Count == 0 && _items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FoldButton.Visibility = levels || anyRoom ? Visibility.Visible : Visibility.Collapsed;
        FoldButton.Content = AllGroups().Any(IsOpen) ? "Collapse all" : "Expand all";
        PlaceHeader();
        Look.SetIsActive(AllButton, _filter == Filter.All);
        Look.SetIsActive(ToDoButton, _filter == Filter.ToDo);
        Look.SetIsActive(DoneButton, _filter == Filter.Done);
        ShowProgress();
    }

    /// <summary>The headings stand over their values: beside the check boxes, the ✕ and the scroll bar of the rows.</summary>
    private void PlaceHeader()
    {
        var rows = Rows.OfType<ElementItem>().ToList();
        double left = rows.Count > 0 ? rows.Max(r => r.Indent.Left) : 6;
        bool check = _items.Count > 0 && _items[0].CanCheck, remove = _items.Count > 0 && _items[0].CanRemove;
        double bar = Scroll is { ViewportWidth: > 0 } sv ? Math.Max(0, sv.ActualWidth - sv.ViewportWidth) : 0;
        HeaderRow.Padding = new Thickness(left + (check ? 24 : 0), 3, 6 + (remove ? 24 : 0) + bar, 3);
    }

    private void Scroll_Changed(object sender, ScrollChangedEventArgs e)
    {
        if (e.ViewportWidthChange != 0) PlaceHeader();
    }

    private void ShowProgress()
    {
        int done = _items.Count(i => i.IsDone);
        ProgressText.Text = $"Model elements · {done} / {_items.Count} done";
        ProgressBar.Width = _items.Count == 0 ? 0 : Math.Max(0, ActualWidth) * done / _items.Count;
    }

    // ---------- Mouse ----------

    private void SetFilter(Filter f) { _filter = f; Fill(); }
    private void All_Click(object sender, RoutedEventArgs e) => SetFilter(Filter.All);
    private void ToDo_Click(object sender, RoutedEventArgs e) => SetFilter(Filter.ToDo);
    private void Done_Click(object sender, RoutedEventArgs e) => SetFilter(Filter.Done);
    private void Fold_Click(object sender, RoutedEventArgs e) => SetAllOpen(FoldText == "Expand all");
    private void Columns_Click(object sender, RoutedEventArgs e) => ColumnsClicked?.Invoke();

    /// <summary>At the end of the list the wheel goes on with what is around it.</summary>
    private void List_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || Scroll is not { } sv) return;
        bool more = e.Delta > 0 ? sv.VerticalOffset > 0.5 : sv.VerticalOffset < sv.ScrollableHeight - 0.5;
        if (more || VisualTreeHelper.GetParent(this) is not UIElement parent) return;
        e.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = this });
    }

    /// <summary>A click on the check box or ✕ of a row is not a click on the row.</summary>
    private static bool OnButton(MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d is Visual; d = VisualTreeHelper.GetParent(d))
            if (d is ButtonBase) return true;
        return false;
    }

    private void Item_Click(object sender, MouseButtonEventArgs e)
    {
        if (!OnButton(e) && sender is FrameworkElement { Tag: ElementItem i }) ItemClicked?.Invoke(i);
    }

    private void Group_Click(object sender, MouseButtonEventArgs e)
    {
        if (OnButton(e) || sender is not FrameworkElement { Tag: ElementGroup g }) return;
        if (GroupClicked is not null) GroupClicked(g);
        else SetGroupOpen(g, !g.IsOpen);
    }

    private void Arrow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ElementGroup g }) SetGroupOpen(g, !g.IsOpen);
    }

    private void Row_RightUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: { } row } at) return;
        e.Handled = true;
        FoldMenu(row, at).IsOpen = true;
    }

    internal ContextMenu FoldMenu(object row, FrameworkElement at)
    {
        // On an element: the room (or level) it is in
        var group = row as ElementGroup ?? Rows.TakeWhile(r => !ReferenceEquals(r, row)).OfType<ElementGroup>().LastOrDefault();
        var menu = new ContextMenu { PlacementTarget = at, Placement = PlacementMode.MousePoint };
        void Add(string text, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("Collapse", () => SetGroupOpen(group!, false, withRooms: true), group is { IsOpen: true });
        Add("Expand", () => SetGroupOpen(group!, true, withRooms: true), group is not null && row is ElementGroup);
        menu.Items.Add(new Separator());
        Add("Collapse all", () => SetAllOpen(false));
        Add("Expand all", () => SetAllOpen(true));
        return menu;
    }

    private void ItemCheck_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ElementItem i }) SetDone(new[] { i }, !i.IsDone);
    }

    private void GroupCheck_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ElementGroup g }) SetDone(g.Items, g.Checked != true);
    }

    internal void SetDone(IReadOnlyList<ElementItem> items, bool done)
    {
        DoneChanged?.Invoke(items.Where(i => i.IsDone != done).ToList(), done);
        Fill(); // a check box goes back when nothing was changed
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ElementItem i }) RemoveClicked?.Invoke(i);
    }
}
