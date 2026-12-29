namespace Fm.Core;

public sealed record DashboardStats(
    int OpenOrders,
    int UrgentOrders,
    int OverdueOrders,
    int DueThisWeek,
    int CompletedThisMonth,
    decimal CostThisMonth,
    decimal SecondCostThisMonth = 0m);

/// <summary>Open and completed order counts for a company or a person.</summary>
public sealed record WorkloadStats(int Open, int Overdue, int DoneThisMonth);

public static class Dashboard
{
    public static DashboardStats Compute(IReadOnlyCollection<WorkOrder> orders, DateTime today, string? secondCurrency = null)
    {
        var open = orders.Where(o => o.IsOpen).ToList();
        var doneThisMonth = orders
            .Where(o => IsDoneThisMonth(o, today))
            .ToList();
        return new DashboardStats(
            OpenOrders: open.Count,
            UrgentOrders: open.Count(o => o.Priority == Priority.Urgent),
            OverdueOrders: open.Count(o => o.IsOverdue(today)),
            DueThisWeek: open.Count(o => IsDueSoon(o, today)),
            CompletedThisMonth: doneThisMonth.Count,
            // Amounts in the second currency are added separately and never converted
            CostThisMonth: doneThisMonth.Where(o => !IsSecond(o)).Sum(o => o.Cost ?? 0m),
            SecondCostThisMonth: doneThisMonth.Where(IsSecond).Sum(o => o.Cost ?? 0m));

        bool IsSecond(WorkOrder o) => secondCurrency is not null && o.Currency == secondCurrency;
    }

    /// <summary>Open and due from today to 7 days from now.</summary>
    public static bool IsDueSoon(WorkOrder o, DateTime today) =>
        o.IsOpen && o.DueDate is { } d && d.Date >= today.Date && d.Date <= today.Date.AddDays(7);

    public static bool IsDoneThisMonth(WorkOrder o, DateTime today) =>
        o.Status == WorkOrderStatus.Done && o.CompletedAt is { } c && c.Year == today.Year && c.Month == today.Month;

    public static WorkloadStats Workload(IEnumerable<WorkOrder> orders, DateTime today)
    {
        int open = 0, overdue = 0, done = 0;
        foreach (var o in orders)
        {
            if (o.IsOpen) { open++; if (o.IsOverdue(today)) overdue++; }
            else if (o.CompletedAt is { } c && c.Year == today.Year && c.Month == today.Month) done++;
        }
        return new WorkloadStats(open, overdue, done);
    }

    /// <summary>Order: open before done, overdue first, then by priority, due date and number.</summary>
    public static IEnumerable<WorkOrder> Sort(IEnumerable<WorkOrder> orders, DateTime today) => orders
        .OrderBy(o => o.IsOpen ? 0 : 1)
        .ThenBy(o => o.IsOverdue(today) ? 0 : 1)
        .ThenByDescending(o => o.Priority)
        .ThenBy(o => o.DueDate ?? DateTime.MaxValue)
        .ThenByDescending(o => o.Number);

    public static IEnumerable<WorkOrder> UrgentOrOverdue(IEnumerable<WorkOrder> orders, DateTime today) =>
        Sort(orders.Where(o => o.IsOpen && (o.Priority == Priority.Urgent || o.IsOverdue(today))), today);

    /// <summary>Open recurring orders due within the given number of days (including overdue ones).</summary>
    public static IEnumerable<WorkOrder> UpcomingRecurring(IEnumerable<WorkOrder> orders, DateTime today, int days) => orders
        .Where(o => o.IsOpen && o.Recurrence.IsSet && o.DueDate is { } d && d.Date <= today.Date.AddDays(days))
        .OrderBy(o => o.DueDate)
        .ThenBy(o => o.Number);

    /// <summary>Highest priority of an open order per model element (for colouring the 3D view).</summary>
    public static Dictionary<string, Priority> OpenPriorityByElement(IEnumerable<WorkOrder> orders)
    {
        var map = new Dictionary<string, Priority>(StringComparer.Ordinal);
        foreach (var o in orders)
        {
            if (!o.IsOpen) continue;
            foreach (var e in o.Elements.Where(e => e.DoneAt is null))
                if (!map.TryGetValue(e.Guid, out var cur) || o.Priority > cur) map[e.Guid] = o.Priority;
        }
        return map;
    }

    public static bool Matches(WorkOrder o, string? search)
    {
        if (string.IsNullOrWhiteSpace(search)) return true;
        var q = search.Trim();
        return o.Number.ToString().Contains(q)
            || new[] { o.Title, o.Description, o.Location, o.PlaceLevel, o.PlaceRoom, o.Equipment, o.CompanyName, o.PersonName, o.Note }
                .Concat(o.Elements.SelectMany(e => new[] { e.Name, e.FmCode }))
                .Any(s => s?.Contains(q, StringComparison.CurrentCultureIgnoreCase) == true);
    }
}
