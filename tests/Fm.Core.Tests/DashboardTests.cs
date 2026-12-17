using Fm.Core;

public class DashboardTests
{
    private static readonly DateTime Today = new(2026, 12, 9);

    [Fact]
    public void Stats_count_open_urgent_overdue_due_and_monthly_cost()
    {
        var orders = new List<WorkOrder>
        {
            new() { Number = 1, Title = "a", Priority = Priority.Urgent },
            new() { Number = 2, Title = "b", DueDate = Today.AddDays(-1) },
            new() { Number = 3, Title = "c", Status = WorkOrderStatus.Done, CompletedAt = Today, Cost = 100m },
            new() { Number = 4, Title = "d", Status = WorkOrderStatus.Done, CompletedAt = Today.AddMonths(-1), Cost = 999m },
            new() { Number = 5, Title = "e", DueDate = Today.AddDays(3) },
            new() { Number = 6, Title = "f", DueDate = Today.AddDays(30) },
        };

        var s = Dashboard.Compute(orders, Today);
        Assert.Equal(new DashboardStats(4, 1, 1, 1, 1, 100m), s);
    }

    [Fact]
    public void Sort_puts_overdue_and_urgent_first()
    {
        var orders = new[]
        {
            new WorkOrder { Number = 1, Title = "done", Status = WorkOrderStatus.Done, Priority = Priority.Urgent },
            new WorkOrder { Number = 2, Title = "low" , Priority = Priority.Low },
            new WorkOrder { Number = 3, Title = "urgent", Priority = Priority.Urgent },
            new WorkOrder { Number = 4, Title = "late", Priority = Priority.Low, DueDate = Today.AddDays(-3) },
        };
        Assert.Equal(new[] { 4, 3, 2, 1 }, Dashboard.Sort(orders, Today).Select(o => o.Number));
    }

    [Fact]
    public void Element_priority_uses_highest_open_order()
    {
        var orders = new[]
        {
            new WorkOrder { Title = "x", Elements = { new() { Guid = "G1" } }, Priority = Priority.Low },
            new WorkOrder { Title = "y", Elements = { new() { Guid = "G1" }, new() { Guid = "G3" } }, Priority = Priority.High },
            new WorkOrder { Title = "z", Elements = { new() { Guid = "G2" } }, Priority = Priority.Urgent, Status = WorkOrderStatus.Done },
        };
        var map = Dashboard.OpenPriorityByElement(orders);
        Assert.Equal(Priority.High, map["G1"]);
        Assert.Equal(Priority.High, map["G3"]);
        Assert.False(map.ContainsKey("G2"));
    }

    [Fact]
    public void Search_matches_number_text_assignee_and_elements()
    {
        var o = new WorkOrder { Number = 17, Title = "Water leak", Location = "Building A", PersonName = "Ana", Elements = { new() { Guid = "g", FmCode = "PU-7" } } };
        Assert.True(Dashboard.Matches(o, "17"));
        Assert.True(Dashboard.Matches(o, "building"));
        Assert.True(Dashboard.Matches(o, "ana"));
        Assert.True(Dashboard.Matches(o, "pu-7"));
        Assert.False(Dashboard.Matches(o, "lift"));
    }

    [Fact]
    public void Upcoming_recurring_lists_open_recurring_orders_in_window()
    {
        var orders = new[]
        {
            new WorkOrder { Number = 1, Title = "soon", DueDate = Today.AddDays(5), Recurrence = Recurrence.Monthly },
            new WorkOrder { Number = 2, Title = "late", DueDate = Today.AddDays(-5), Recurrence = Recurrence.Weekly },
            new WorkOrder { Number = 3, Title = "far", DueDate = Today.AddDays(60), Recurrence = Recurrence.Yearly },
            new WorkOrder { Number = 4, Title = "one-off", DueDate = Today },
        };
        Assert.Equal(new[] { 2, 1 }, Dashboard.UpcomingRecurring(orders, Today, 30).Select(o => o.Number));
    }

    [Fact]
    public void Workload_counts_per_assignee()
    {
        var orders = new[]
        {
            new WorkOrder { Title = "a" },
            new WorkOrder { Title = "b", DueDate = Today.AddDays(-1) },
            new WorkOrder { Title = "c", Status = WorkOrderStatus.Done, CompletedAt = Today },
        };
        Assert.Equal(new WorkloadStats(2, 1, 1), Dashboard.Workload(orders, Today));
    }

    [Theory]
    [InlineData(RepeatUnit.None, 0, "Does not repeat")]
    [InlineData(RepeatUnit.Weeks, 1, "Weekly")]
    [InlineData(RepeatUnit.Months, 3, "Every 3 months")]
    [InlineData(RepeatUnit.Months, 12, "Yearly")]
    [InlineData(RepeatUnit.Months, 24, "Every 2 years")]
    [InlineData(RepeatUnit.Days, 1, "Every day")]
    [InlineData(RepeatUnit.Days, 45, "Every 45 days")]
    public void Recurrence_text(RepeatUnit unit, int every, string text) =>
        Assert.Equal(text, new Recurrence(unit, every).ToString());
}

public class ElementFilterTests
{
    private static Func<string, string?> Values(params (string K, string V)[] kv) =>
        p => kv.FirstOrDefault(x => x.K == p).V;

    [Theory]
    [InlineData(FilterOperator.Equals, "ei 60", "EI 60", true)]
    [InlineData(FilterOperator.NotEquals, "EI 60", "EI 90", true)]
    [InlineData(FilterOperator.Contains, "60", "EI 60", true)]
    [InlineData(FilterOperator.NotContains, "90", "EI 60", true)]
    [InlineData(FilterOperator.StartsWith, "EI", "EI 60", true)]
    [InlineData(FilterOperator.GreaterThan, "2", "2,40 m", true)]
    [InlineData(FilterOperator.LessThan, "2.5", "2.40", true)]
    [InlineData(FilterOperator.GreaterThan, "1000", "1,250.5", true)]
    [InlineData(FilterOperator.GreaterThan, "2", "abc", false)]
    [InlineData(FilterOperator.HasValue, "", "x", true)]
    [InlineData(FilterOperator.HasNoValue, "", null, true)]
    [InlineData(FilterOperator.Equals, "x", null, false)]
    public void Operators(FilterOperator op, string value, string? actual, bool expected) =>
        Assert.Equal(expected, new FilterCondition { Parameter = "p", Operator = op, Value = value }.Matches(actual));

    [Fact]
    public void All_and_any()
    {
        var f = new ElementFilter
        {
            Conditions =
            {
                new() { Parameter = "Category", Value = "Doors" },
                new() { Parameter = "Fire Rating", Operator = FilterOperator.Contains, Value = "60" },
            },
        };
        Assert.True(f.Matches(Values(("Category", "Doors"), ("Fire Rating", "EI 60"))));
        Assert.False(f.Matches(Values(("Category", "Doors"), ("Fire Rating", "EI 30"))));
        f.MatchAll = false;
        Assert.True(f.Matches(Values(("Category", "Doors"), ("Fire Rating", "EI 30"))));
        Assert.False(new ElementFilter().Matches(Values()));
    }

    [Fact]
    public void Saved_filters_round_trip_as_json()
    {
        var list = new[] { new ElementFilter { Name = "Fire doors", MatchAll = false, Conditions = { new() { Parameter = "a", Operator = FilterOperator.LessThan, Value = "3" } } } };
        var back = ElementFilter.Deserialize(ElementFilter.Serialize(list));
        var f = Assert.Single(back);
        Assert.Equal("Fire doors", f.Name);
        Assert.False(f.MatchAll);
        Assert.Equal(FilterOperator.LessThan, f.Conditions[0].Operator);
        Assert.Empty(ElementFilter.Deserialize("not json"));
    }
}
