using System.Globalization;
using Fm.Core;

public class CurrencyTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("fm-cur-").FullName;
    private static readonly DateTime Today = new(2026, 3, 10);
    public void Dispose() => Directory.Delete(_folder, true);
    private ProjectDatabase Open() => ProjectDatabase.Open(Path.Combine(_folder, "p.fmdb"));

    private static WorkOrder Done(string title, decimal? cost, string? currency = null) =>
        new() { Title = title, Status = WorkOrderStatus.Done, Cost = cost, Currency = currency };

    [Fact]
    public void Amounts_show_the_sign_or_the_code()
    {
        var c = CultureInfo.InvariantCulture;
        Assert.Equal("€1,240", Currencies.Of("EUR").Format(1240m, c));
        Assert.Equal("48,500 RSD", Currencies.Of("RSD").Format(48500m, c));
        Assert.Equal("$12.50", Currencies.Of("USD").Format(12.5m, c));
        Assert.Equal("5 XYZ", Currencies.Of("XYZ").Format(5m, c));
        Assert.Equal("EUR", Currencies.Of(null).Code);
        Assert.Equal(Currencies.All.Count, Currencies.All.Select(x => x.Code).Distinct().Count());
    }

    [Fact]
    public void A_new_project_has_euro_only_and_the_choice_is_saved()
    {
        using (var db = Open())
        {
            Assert.Equal(new ProjectCurrencies("EUR", null), db.GetCurrencies());
            db.SetCurrencies("RSD", "EUR");
        }
        using var again = Open();
        Assert.Equal(new ProjectCurrencies("RSD", "EUR"), again.GetCurrencies());
    }

    [Fact]
    public void Costs_are_added_per_currency()
    {
        using var db = Open();
        db.SetCurrencies("EUR", "RSD");
        db.SaveWorkOrder(Done("a", 100m), Today);
        db.SaveWorkOrder(Done("b", 20m, "EUR"), Today);
        db.SaveWorkOrder(Done("c", 48500m, "RSD"), Today);
        var orders = db.GetWorkOrders();
        Assert.Equal(new[] { null, null, "RSD" }, orders.Select(o => o.Currency));
        var s = Dashboard.Compute(orders, Today, "RSD");
        Assert.Equal((120m, 48500m), (s.CostThisMonth, s.SecondCostThisMonth));
    }

    [Fact]
    public void The_second_currency_stays_while_orders_use_it()
    {
        using var db = Open();
        db.SetCurrencies("EUR", "RSD");
        var o = db.SaveWorkOrder(Done("a", 500m, "RSD"), Today);
        Assert.Throws<InvalidOperationException>(() => db.SetCurrencies("EUR", null));
        Assert.Equal("RSD", db.GetCurrencies().Second);
        o.Currency = null;
        db.SaveWorkOrder(o, Today);
        db.SetCurrencies("EUR", null);
        Assert.Null(db.GetCurrencies().Second);
    }

    [Fact]
    public void When_the_currencies_change_places_every_order_keeps_its_own()
    {
        using var db = Open();
        db.SetCurrencies("EUR", "RSD");
        db.SaveWorkOrder(Done("euro", 100m), Today);
        db.SaveWorkOrder(Done("dinar", 5000m, "RSD"), Today);
        db.SetCurrencies("RSD", null); // the euro is still used, so it stays as the second one
        var cur = db.GetCurrencies();
        Assert.Equal(new ProjectCurrencies("RSD", "EUR"), cur);
        Assert.Equal(new[] { "EUR", "RSD" }, db.GetWorkOrders().Select(cur.Of));
    }

    [Fact]
    public void Another_main_or_second_currency_keeps_the_amounts()
    {
        using var db = Open();
        db.SetCurrencies("EUR", "RSD");
        db.SaveWorkOrder(Done("a", 100m), Today);
        db.SaveWorkOrder(Done("b", 200m, "RSD"), Today);
        db.SetCurrencies("USD", "GBP");
        var cur = db.GetCurrencies();
        Assert.Equal(new[] { ("USD", 100m), ("GBP", 200m) }, db.GetWorkOrders().Select(o => (cur.Of(o), o.Cost!.Value)));
        Assert.Equal((1, 1), (db.CountCosts(false), db.CountCosts(true)));
    }

    [Fact]
    public void An_order_without_a_cost_and_the_next_in_a_series_have_no_currency()
    {
        using var db = Open();
        db.SetCurrencies("EUR", "RSD");
        Assert.Null(db.SaveWorkOrder(Done("a", null, "RSD"), Today).Currency);
        var o = Done("b", 10m, "RSD");
        o.Recurrence = Recurrence.Monthly;
        o.DueDate = Today;
        db.SaveWorkOrder(o, Today);
        Assert.Null(db.GetWorkOrder(o.NextOrderId!.Value)!.Currency);
    }
}
