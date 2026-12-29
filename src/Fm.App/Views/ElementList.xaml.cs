using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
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
    public string? Code { get; init; }
    public string? Level { get; init; }
    public string? Room { get; init; }
    public DateTime? DoneAt { get; init; }
    public bool CanCheck { get; init; }
    public bool CanRemove { get; init; }
    public bool IsCurrent { get; init; }

    /// <summary>The FM code (Mark): elements of one type all have the same name.</summary>
    public string Title => string.IsNullOrWhiteSpace(Code) ? Name : Code;
    public string Detail => string.IsNullOrWhiteSpace(Code) ? "" : Name;
    public bool IsDone => DoneAt is not null;
    public string DoneText => DoneAt is { } d ? $"Done {Look.Date(d)}" : "Mark as done";
    public string Place => string.Join(" · ", new[] { Level, Room }.Where(t => !string.IsNullOrWhiteSpace(t)));

    /// <summary>Elements by level, room and code; levels in the order of <paramref name="levels"/> when it is known.</summary>
    public static IEnumerable<OrderElement> Sorted(IEnumerable<OrderElement> elements, IReadOnlyList<string>? levels = null) => elements
        .OrderBy(e => e.Level is null ? int.MaxValue : levels is null ? 0 : levels.ToList().IndexOf(e.Level) is >= 0 and var i ? i : int.MaxValue - 1)
        .ThenBy(e => e.Level ?? "", NaturalComparer.Instance)
        .ThenBy(e => e.Room is null ? 1 : 0).ThenBy(e => e.Room ?? "", NaturalComparer.Instance)
        .ThenBy(e => e.FmCode ?? e.Name ?? "", NaturalComparer.Instance);

    public static List<ElementItem> From(IEnumerable<OrderElement> elements, bool canCheck, bool canRemove = false, int current = -1) =>
        elements.Select((e, i) => new ElementItem
        {
            Index = i, Guid = e.Guid, Name = e.Name ?? e.Guid, Code = e.FmCode, Level = e.Level, Room = e.Room, DoneAt = e.DoneAt,
            CanCheck = canCheck, CanRemove = canRemove, IsCurrent = i == current,
        }).ToList();
}

/// <summary>A room (or a level) in the list, with its elements.</summary>
public sealed class ElementGroup
{
    public required string Title { get; init; }
    public required IReadOnlyList<ElementItem> Items { get; init; }
    public bool CanCheck => Items[0].CanCheck;
    public int Done => Items.Count(i => i.IsDone);
    public bool? Checked => Done == Items.Count ? true : Done == 0 ? false : null;
    public string CountText => CanCheck ? $"{Done} / {Items.Count}" : $"{Items.Count}";
    public string Hint { get; init; } = "";
}

/// <summary>
/// The elements of a work order or a selection set: by level and room, each with a "done" check box, and how many are done.
/// </summary>
public partial class ElementList : UserControl
{
    private enum Filter { All, ToDo, Done }

    private Filter _filter;
    private IReadOnlyList<ElementItem> _items = Array.Empty<ElementItem>();

    public event Action<ElementItem>? ItemClicked;
    public event Action<ElementGroup>? GroupClicked;
    /// <summary>Elements were marked as done (or as not done).</summary>
    public event Action<IReadOnlyList<ElementItem>, bool>? DoneChanged;
    public event Action<ElementItem>? RemoveClicked;

    /// <summary>What a click on a room does ("Show these in the model").</summary>
    public string GroupHint { get; set; } = "";
    public double ListMaxHeight { get => List.MaxHeight; set => List.MaxHeight = value; }

    public ElementList()
    {
        InitializeComponent();
        SizeChanged += (_, _) => ShowProgress();
    }

    // For tests
    internal IReadOnlyList<ElementItem> Items => _items;
    internal IReadOnlyList<object> Rows => (List.ItemsSource as IReadOnlyList<object>) ?? Array.Empty<object>();
    internal IEnumerable<ElementGroup> Groups => Rows.OfType<ElementGroup>();
    internal string ProgressLine => ProgressText.Text;

    public void Show(IReadOnlyList<ElementItem> items)
    {
        _items = items;
        bool check = items.Count > 0 && items[0].CanCheck;
        ProgressPanel.Visibility = check ? Visibility.Visible : Visibility.Collapsed;
        Filters.Visibility = check && items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (!check) _filter = Filter.All;
        Fill();
    }

    /// <summary>Brings an element into sight.</summary>
    public void Reveal(int index)
    {
        if (Rows.Count == 0 || index < 0) return;
        int row = Rows.ToList().FindIndex(r => r is ElementItem i && i.Index == index);
        if (row < 0) return;
        List.ApplyTemplate();
        if (List.Template.FindName("Scroll", List) is not ScrollViewer sv || sv.ViewportHeight <= 0) return;
        double each = sv.ExtentHeight / Rows.Count, top = row * each;
        if (top < sv.VerticalOffset || top + each > sv.VerticalOffset + sv.ViewportHeight) sv.ScrollToVerticalOffset(Math.Max(0, top - sv.ViewportHeight / 2));
    }

    private void Fill()
    {
        var shown = _items.Where(i => _filter == Filter.All || i.IsDone == (_filter == Filter.Done)).ToList();
        var rows = new List<object>();
        if (shown.Any(i => i.Place.Length > 0))
            foreach (var g in shown.GroupBy(i => i.Place))
            {
                // The check box and the numbers are about the whole room, also when only a part of it is listed
                rows.Add(new ElementGroup { Title = g.Key.Length > 0 ? g.Key : "Not in a room", Items = _items.Where(i => i.Place == g.Key).ToList(), Hint = GroupHint });
                rows.AddRange(g);
            }
        else rows.AddRange(shown);
        List.ItemsSource = rows;
        EmptyText.Text = _filter == Filter.ToDo ? "Everything is done." : "Nothing is done yet.";
        EmptyText.Visibility = shown.Count == 0 && _items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Look.SetIsActive(AllButton, _filter == Filter.All);
        Look.SetIsActive(ToDoButton, _filter == Filter.ToDo);
        Look.SetIsActive(DoneButton, _filter == Filter.Done);
        ShowProgress();
    }

    private void ShowProgress()
    {
        int done = _items.Count(i => i.IsDone);
        ProgressText.Text = $"Model elements · {done} / {_items.Count} done";
        ProgressBar.Width = _items.Count == 0 ? 0 : Math.Max(0, ActualWidth) * done / _items.Count;
    }

    private void SetFilter(Filter f) { _filter = f; Fill(); }
    private void All_Click(object sender, RoutedEventArgs e) => SetFilter(Filter.All);
    private void ToDo_Click(object sender, RoutedEventArgs e) => SetFilter(Filter.ToDo);
    private void Done_Click(object sender, RoutedEventArgs e) => SetFilter(Filter.Done);

    /// <summary>A click on the check box or ✕ of a row is not a click on the row.</summary>
    private static bool OnButton(MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d is System.Windows.Media.Visual; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
            if (d is ButtonBase) return true;
        return false;
    }

    private void Item_Click(object sender, MouseButtonEventArgs e)
    {
        if (!OnButton(e) && sender is FrameworkElement { Tag: ElementItem i }) ItemClicked?.Invoke(i);
    }

    private void Group_Click(object sender, MouseButtonEventArgs e)
    {
        if (!OnButton(e) && sender is FrameworkElement { Tag: ElementGroup g }) GroupClicked?.Invoke(g);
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
