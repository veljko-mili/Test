using Fm.Core;
using Microsoft.Data.Sqlite;

public sealed class RecentProjectsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"fm-recent-{Guid.NewGuid():N}");
    private string ListFile => Path.Combine(_dir, "recent.json");

    public RecentProjectsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void Pinned_first_then_most_recent_and_saved()
    {
        var list = new RecentProjectList(ListFile);
        var a = Path.Combine(_dir, "A.fmdb");
        var b = Path.Combine(_dir, "B.fmdb");
        var c = Path.Combine(_dir, "C.fmdb");
        list.Touch(a, new DateTime(2026, 1, 1));
        list.Touch(b, new DateTime(2026, 1, 2));
        list.Touch(c, new DateTime(2026, 1, 3));
        list.Touch(a, new DateTime(2026, 1, 4)); // opened again: no duplicate
        list.SetPinned(b, true);

        var again = new RecentProjectList(ListFile);
        Assert.Equal(new[] { b, a, c }, again.Items.Select(p => p.Path));
        again.Remove(c);
        Assert.Equal(2, new RecentProjectList(ListFile).Items.Count);
    }

    [Fact]
    public void Damaged_list_is_empty()
    {
        File.WriteAllText(ListFile, "{ not json");
        Assert.Empty(new RecentProjectList(ListFile).Items);
    }

    [Fact]
    public void Peek_counts_orders_without_opening_the_project()
    {
        var today = new DateTime(2026, 12, 9);
        var path = Path.Combine(_dir, "P.fmdb");
        using (var db = ProjectDatabase.Open(path))
        {
            db.SaveWorkOrder(new WorkOrder { Title = "Leak", Priority = Priority.Urgent, DueDate = today.AddDays(-1) }, today);
            db.SaveWorkOrder(new WorkOrder { Title = "Bulb", DueDate = today.AddDays(3) }, today);
            db.SaveWorkOrder(new WorkOrder { Title = "Done", Priority = Priority.Urgent, Status = WorkOrderStatus.Done }, today);
            db.SaveModel(new ModelInfo { Name = "house", Path = Path.Combine("Models", "house.ifc") });
        }
        SqliteConnection.ClearAllPools();

        var peek = ProjectPeek.Read(path, today)!;
        Assert.Equal(2, peek.OpenOrders);
        Assert.Equal(1, peek.UrgentOrders);
        Assert.Equal(1, peek.OverdueOrders);
        Assert.Equal(Path.Combine(_dir, "Models", "house.ifc"), peek.ModelPath);
        Assert.Null(ProjectPeek.Read(Path.Combine(_dir, "missing.fmdb"), today));
    }
}
