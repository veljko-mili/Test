using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Fm.Core;
using Fm.Ifc;

namespace Fm.App.Views;

/// <summary>An open work order in the panel on the right of the model.</summary>
public sealed record OrderLine(WorkOrder Order, string State, bool IsLate, Brush Color)
{
    public string Title => $"{Order.Number}  {Order.Title}";
}

/// <summary>
/// The open work orders in the Properties panel while nothing is selected: a click shows the order on the plan and in 3D.
/// Also the parameters of elements that the lists show (they are kept in the project).
/// </summary>
public partial class ModelView
{
    /// <summary>From this many orders on they can be searched.</summary>
    private const int SearchOrdersFrom = 11;
    private bool _ordersOfLevel;

    // For tests
    internal IReadOnlyList<OrderLine> OrderLines => (OrdersPanelList.ItemsSource as IReadOnlyList<OrderLine>) ?? Array.Empty<OrderLine>();

    /// <param name="pins">Where the orders are, on all levels.</param>
    private void ShowOrderLines(IReadOnlyList<PlanPin> pins)
    {
        if (_vm is null) return;
        var open = Dashboard.Sort(_vm.AllOrders.Where(o => o.IsOpen), ViewModels.MainViewModel.Today).ToList();
        OrderSearch.Visibility = open.Count >= SearchOrdersFrom ? Visibility.Visible : Visibility.Collapsed;
        var q = OrderSearch.Visibility == Visibility.Visible ? OrderSearch.Text : "";
        var level = SplitLevel;
        OrderLevels.Visibility = level is null ? Visibility.Collapsed : Visibility.Visible;
        Look.SetIsActive(OrdersThisLevel, _ordersOfLevel);
        Look.SetIsActive(OrdersAll, !_ordersOfLevel);
        var shown = open.Where(o => Dashboard.Matches(o, q));
        if (level is not null && _ordersOfLevel)
        {
            var here = pins.Where(p => SameFloor(p.Level, level)).Select(p => p.Order.Id).ToHashSet();
            shown = shown.Where(o => here.Contains(o.Id));
        }
        var lines = shown.Select(o =>
        {
            var row = _vm.Row(o);
            var done = o.Elements.Count > 1 || o.DoneElements > 0 ? $"{o.DoneElements} / {o.Elements.Count} done" : "";
            return new OrderLine(o, string.Join(" · ", new[] { row.StatusShort, done, row.WhenText }.Where(t => t.Length > 0)), row.IsOverdue, PinColors[o.Priority]);
        }).ToList();
        if (!lines.SequenceEqual(OrderLines)) OrdersPanelList.ItemsSource = lines;
        NoOpenOrders.Text = open.Count == 0 ? "There are no open work orders." : q.Trim().Length > 0 ? "No work order matches." : "No open work orders on this level.";
        NoOpenOrders.Visibility = lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OrderSearch_TextChanged(object sender, TextChangedEventArgs e) => RefreshPins();
    private void OrdersThisLevel_Click(object sender, RoutedEventArgs e) => SetOrdersOfLevel(true);
    private void OrdersAll_Click(object sender, RoutedEventArgs e) => SetOrdersOfLevel(false);

    internal void SetOrdersOfLevel(bool on)
    {
        _ordersOfLevel = on;
        RefreshPins();
    }

    private void OrderLine_Click(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d is Visual; d = VisualTreeHelper.GetParent(d))
            if (d is System.Windows.Controls.Primitives.ButtonBase) return; // Edit
        if (sender is FrameworkElement { Tag: OrderLine line }) ShowOrder(line.Order);
    }

    private void OrderLineEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OrderLine line }) OpenOrderRequested?.Invoke(line.Order);
    }

    private void OrderLine_Enter(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OrderLine line }) Plan.HighlightOrder(line.Order.Id);
    }

    private void OrderLine_Leave(object sender, MouseEventArgs e) => Plan.HighlightOrder(null);

    private void StepsEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_steps?.Order is { } id && _vm?.AllOrders.FirstOrDefault(o => o.Id == id) is { } order) OpenOrderRequested?.Invoke(order);
    }

    // ---------- Parameters of the elements in the lists ----------

    /// <summary>What was read from the loaded models already: "guid|parameter".</summary>
    private readonly HashSet<string> _paramsRead = new();
    private bool _readingParams;

    /// <summary>
    /// Keeps the values of the chosen columns in the project, for the elements of all orders and sets that are in the
    /// loaded models.
    /// </summary>
    internal async Task KeepElementParamsAsync()
    {
        if (_readingParams || _vm?.Db is not { } db || _model is not { } model) return;
        var columns = _vm.ElementColumns.Where(c => !ViewModels.ElementColumns.IsOwn(c)).ToList();
        if (columns.Count == 0) return;
        var todo = _vm.AllOrders.SelectMany(o => o.Elements).Concat(_vm.SelectionSets.SelectMany(s => s.Elements)).Select(e => e.Guid).Distinct()
            .Where(g => columns.Any(c => !_paramsRead.Contains(g + "|" + c)))
            .Select(g => model.ByGlobalId.GetValueOrDefault(g)).OfType<ElementInfo>().ToList();
        if (todo.Count == 0) return;
        _readingParams = true;
        try
        {
            var values = await Task.Run(() => todo.SelectMany(el =>
            {
                var all = ParameterIndex.Read(model, el);
                return columns.Select(c => (el.GlobalId, Name: c, Value: all.GetValueOrDefault(c) ?? ""));
            }).ToList());
            if (!ReferenceEquals(model, _model) || !ReferenceEquals(db, _vm.Db)) return;
            foreach (var v in values) _paramsRead.Add(v.GlobalId + "|" + v.Name);
            _readingParams = false;
            _vm.KeepElementParams(values);
        }
        catch (Exception) when (!ReferenceEquals(model, _model)) { /* another model is loaded now */ }
        finally { _readingParams = false; }
    }

    /// <summary>The names of the parameters that elements have, to choose columns from.</summary>
    private async Task<IReadOnlyList<string>> ParametersOfAsync(IReadOnlyCollection<string> guids)
    {
        if (_model is not { } model) return Array.Empty<string>();
        if (_index is not null) return _index.Parameters;
        // Elements of one kind have the same parameters: a few of each kind are enough
        var some = guids.Select(g => model.ByGlobalId.GetValueOrDefault(g)).OfType<ElementInfo>().GroupBy(e => (e.IfcType, e.Name)).Take(60).SelectMany(g => g.Take(2)).ToList();
        try
        {
            return await Task.Run(() => (IReadOnlyList<string>)some.SelectMany(e => ParameterIndex.Read(model, e).Keys)
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList());
        }
        catch (Exception) { return Array.Empty<string>(); }
    }
}
