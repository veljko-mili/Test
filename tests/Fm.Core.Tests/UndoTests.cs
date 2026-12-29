using Fm.Core;
using Microsoft.Data.Sqlite;

public sealed class UndoTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"fm-undo-{Guid.NewGuid():N}");
    private string Db => Path.Combine(_dir, "p.fmdb");
    private static readonly DateTime Today = new(2026, 12, 29);

    public UndoTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static long Step(ProjectDatabase db, Action change)
    {
        var step = db.Changes.Begin();
        change();
        Assert.True(db.Changes.End(step));
        return step;
    }

    private static string Show(WorkOrder o) => $"{o.Id}|{o.Number}|{o.Title}|{o.Status}|{o.Cost}|{o.DueDate:d}|{o.Place}|{string.Join(",", o.Elements.Select(e => $"{e.Guid}/{e.FmCode}/{e.DoneAt:d}"))}";

    [Fact]
    public void A_deleted_order_comes_back_with_everything()
    {
        using var db = ProjectDatabase.Open(Db);
        var o = db.SaveWorkOrder(new WorkOrder
        {
            Title = "LED lamps", Cost = 1234.56m, DueDate = Today, Place = new OrderPlace(1.123456789012345, -2.5, 3, "Ground floor", "K.0.06b"),
            Elements = { new() { Guid = "A", FmCode = "1" }, new() { Guid = "B", FmCode = "2" } },
        }, Today);
        db.SetElementsDone(o.Id, new[] { "B" }, Today);
        var before = Show(db.GetWorkOrder(o.Id)!);
        var step = Step(db, () => db.DeleteWorkOrder(o.Id));
        Assert.Empty(db.GetWorkOrders());

        var undone = db.Changes.Undo(step);
        Assert.True(undone.Done);
        Assert.Contains("work_orders", undone.Tables);
        Assert.Equal(before, Show(db.GetWorkOrder(o.Id)!));
        var redone = db.Changes.Undo(undone.Reverse); // redo
        Assert.Empty(db.GetWorkOrders());
        db.Changes.Undo(redone.Reverse);
        Assert.Equal(before, Show(db.GetWorkOrder(o.Id)!));
    }

    [Fact]
    public void Several_changes_of_a_row_are_one_step_and_nothing_is_no_step()
    {
        using var db = ProjectDatabase.Open(Db);
        var o = db.SaveWorkOrder(new WorkOrder { Title = "One" }, Today);
        var step = Step(db, () =>
        {
            o.Title = "Two"; db.SaveWorkOrder(o, Today);
            o.Title = "Three"; o.Elements.Add(new() { Guid = "X" }); db.SaveWorkOrder(o, Today);
        });
        Assert.True(db.Changes.Undo(step).Done);
        var back = db.GetWorkOrder(o.Id)!;
        Assert.Equal("One", back.Title);
        Assert.Empty(back.Elements);
        var none = db.Changes.Begin();
        db.GetWorkOrders();
        Assert.False(db.Changes.End(none));
    }

    [Fact]
    public void A_new_recurring_order_and_a_deleted_company_are_taken_back()
    {
        using var db = ProjectDatabase.Open(Db);
        var c = db.SaveCompany(new Company { Name = "Cool" });
        var p = db.SavePerson(new Person { CompanyId = c.Id, Name = "Ann" });
        var o = db.SaveWorkOrder(new WorkOrder { Title = "Filters", PersonId = p.Id, DueDate = Today, Recurrence = Recurrence.Monthly, Elements = { new() { Guid = "A", DoneAt = Today } } }, Today);
        var done = Step(db, () => { o.Status = WorkOrderStatus.Done; db.SaveWorkOrder(o, Today); });
        Assert.Equal(2, db.GetWorkOrders().Count);
        Assert.Null(db.GetWorkOrders()[1].Elements.Single().DoneAt); // the next one starts from the beginning
        db.Changes.Undo(done);
        Assert.Equal(WorkOrderStatus.Reported, Assert.Single(db.GetWorkOrders()).Status);

        var gone = Step(db, () => db.DeleteCompany(c.Id));
        Assert.Null(db.GetWorkOrders()[0].CompanyId);
        db.Changes.Undo(gone);
        Assert.Equal("Ann (Cool)", db.GetWorkOrders()[0].AssigneeText);
    }

    [Fact]
    public void What_a_colleague_changed_is_not_overwritten_without_asking()
    {
        using var db = ProjectDatabase.Open(Db);
        var o = db.SaveWorkOrder(new WorkOrder { Title = "One" }, Today);
        var step = Step(db, () => { o.Title = "Mine"; db.SaveWorkOrder(o, Today); });
        using (var other = ProjectDatabase.Open(Db))
        {
            var theirs = other.GetWorkOrder(o.Id)!;
            theirs.Title = "Theirs";
            other.SaveWorkOrder(theirs, Today);
        }
        var outcome = db.Changes.Undo(step);
        Assert.False(outcome.Done);
        Assert.True(outcome.Conflict);
        Assert.Equal("Theirs", db.GetWorkOrder(o.Id)!.Title);
        Assert.True(db.Changes.Undo(step, force: true).Done);
        Assert.Equal("One", db.GetWorkOrder(o.Id)!.Title);
    }

    [Fact]
    public void Files_of_documents_come_back_too()
    {
        var source = Path.Combine(_dir, "manual.pdf");
        File.WriteAllText(source, "v1");
        string trash = Path.Combine(_dir, "Documents", ".undo");
        using (var db = ProjectDatabase.Open(Db))
        {
            var lib = new DocumentLibrary(db);
            var manuals = lib.Folder("Manuals");
            DocumentInfo? doc = null;
            var add = Step(db, () => doc = lib.Add(source, manuals, _ => true, today: Today).Document);
            var path = lib.FullPath(doc!);
            Assert.Equal("v1", File.ReadAllText(path));

            File.WriteAllText(source, "v2");
            var replace = Step(db, () => lib.Add(source, manuals, _ => true, today: Today));
            Assert.Equal("v2", File.ReadAllText(path));
            db.Changes.Undo(replace);
            Assert.Equal("v1", File.ReadAllText(path));

            var delete = Step(db, () => lib.Delete(db.GetDocuments().Single(), deleteFile: true));
            Assert.False(File.Exists(path));
            db.Changes.Undo(delete);
            Assert.Equal("v1", File.ReadAllText(path));

            var rename = Step(db, () => lib.RenameFolder(manuals, "Handbooks"));
            Assert.False(File.Exists(path));
            db.Changes.Undo(rename);
            Assert.True(File.Exists(path));
            Assert.Equal(path, lib.FullPath(db.GetDocuments().Single()));

            var redo = db.Changes.Undo(add);
            Assert.False(File.Exists(path));
            Assert.Empty(db.GetDocuments());
            db.Changes.Undo(redo.Reverse);
            Assert.True(File.Exists(path));
            Assert.True(Directory.Exists(trash));
        }
        Assert.False(Directory.Exists(trash)); // really gone when the project is closed
    }

    [Fact]
    public void Small_changes_after_a_step_belong_to_it_and_a_step_can_go_on()
    {
        using var db = ProjectDatabase.Open(Db);
        var d = db.SaveDrawing(new DrawingInfo { Path = "a.dwg", Opacity = 0.8 });
        var step = Step(db, () => { d.Opacity = 0.7; db.SaveDrawing(d); });
        db.Changes.Resume(step);
        d.Opacity = 0.5; db.SaveDrawing(d);
        db.Changes.End(step);
        d.Elevation = 1; db.SaveDrawing(d); // by the program itself
        Assert.True(db.Changes.Undo(step).Done);
        Assert.Equal((0.8, 0.0), (db.GetDrawings().Single().Opacity, db.GetDrawings().Single().Elevation));
    }
}
