using Dapper;
using Fm.Core;
using Microsoft.Data.Sqlite;

public sealed class ProjectDatabaseTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"fm-test-{Guid.NewGuid():N}.fmdb");
    private static readonly DateTime Today = new(2026, 12, 9);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _path, _path + "-wal", _path + "-shm" })
            if (File.Exists(f)) File.Delete(f);
    }

    [Fact]
    public void The_place_of_an_order_is_kept_also_without_an_element()
    {
        using (var db = ProjectDatabase.Open(_path))
        {
            db.SaveWorkOrder(new WorkOrder { Title = "Stain on the ceiling", Place = new OrderPlace(1.5, -2.25, 3, "Ground floor", "Entrance") }, Today);
            db.SaveWorkOrder(new WorkOrder { Title = "No place" }, Today);
            var d = db.SaveDrawing(new DrawingInfo { Path = "Drawings/plan.pdf", Page = 2 });
            Assert.Equal(2, db.GetDrawings().Single(x => x.Id == d.Id).Page);
        }
        using (var db = ProjectDatabase.Open(_path))
        {
            var o = db.GetWorkOrders().Single(x => x.Number == 1);
            Assert.Equal(new OrderPlace(1.5, -2.25, 3, "Ground floor", "Entrance"), o.Place);
            Assert.Equal("Entrance · Ground floor", o.Place!.Text);
            Assert.Null(db.GetWorkOrders().Single(x => x.Number == 2).Place);
            Assert.True(Dashboard.Matches(o, "entrance"));
            o.Place = null;
            db.SaveWorkOrder(o, Today);
            Assert.Null(db.GetWorkOrder(o.Id)!.Place);
        }
    }

    [Fact]
    public void Rooms_get_names_and_go_back_to_the_model()
    {
        using var db = ProjectDatabase.Open(_path);
        db.SetRoomName(new RoomName { Guid = "R1", Number = "L.S.01", Level = "Suteren", Name = " Sanitarije " });
        Assert.Equal("Sanitarije", Assert.Single(db.GetRoomNames()).Name);
        db.SetRoomName(new RoomName { Guid = "R1", Number = "L.S.01", Level = "Suteren", Name = "WC" });
        Assert.Equal("WC", Assert.Single(db.GetRoomNames()).Name);
        // The room has another GlobalId after a new export: the name is taken away by its number
        db.SetRoomName(new RoomName { Guid = "R1-new", Number = "L.S.01", Level = "Suteren", Name = "" });
        Assert.Empty(db.GetRoomNames());
    }

    [Fact]
    public void Selection_sets_keep_their_elements()
    {
        using var db = ProjectDatabase.Open(_path);
        var s = db.SaveSelectionSet(new SelectionSet { Name = "Floor boxes" });
        Assert.Equal(2, db.AddToSelectionSet(s.Id, new OrderElement[] { new() { Guid = "A", FmCode = "1244" }, new() { Guid = "B" } }));
        Assert.Equal(1, db.AddToSelectionSet(s.Id, new OrderElement[] { new() { Guid = "A" }, new() { Guid = "C" } }));
        Assert.Throws<ArgumentException>(() => db.SaveSelectionSet(new SelectionSet { Name = "floor BOXES" }));
        db.RemoveFromSelectionSet(s.Id, new[] { "B" });
        Assert.Equal(new[] { "A", "C" }, db.GetSelectionSets().Single().Elements.Select(e => e.Guid));
        // A new GlobalId after an export: found again by the FM code
        db.RelinkByFmCode(new HashSet<string> { "A2", "C" }, new Dictionary<string, string> { ["1244"] = "A2" });
        Assert.Contains(db.GetSelectionSets().Single().Elements, e => e.Guid == "A2");
        s.Name = "Boxes";
        db.SaveSelectionSet(s);
        Assert.Equal("Boxes", db.GetSelectionSets().Single().Name);
        db.DeleteSelectionSet(s.Id);
        Assert.Empty(db.GetSelectionSets());
    }

    [Fact]
    public void New_orders_get_sequential_numbers_and_round_trip()
    {
        using (var db = ProjectDatabase.Open(_path))
        {
            var a = db.SaveWorkOrder(new WorkOrder
            {
                Title = "  Water leak  ", Priority = Priority.Urgent, DueDate = Today.AddDays(-2),
                Cost = 1234.56m, Location = "Building A",
                Elements = { new() { Guid = "3tCgZT92j6fw8fXgwCL3Jm", Name = "Wall", FmCode = "W-01" }, new() { Guid = "G2", Name = "Slab" } },
            }, Today);
            var b = db.SaveWorkOrder(new WorkOrder { Title = "Light bulb" }, Today);
            Assert.Equal(1, a.Number);
            Assert.Equal(2, b.Number);
            Assert.Equal("Water leak", a.Title);
        }

        using (var db = ProjectDatabase.Open(_path))
        {
            var all = db.GetWorkOrders();
            Assert.Equal(2, all.Count);
            var a = all[0];
            Assert.Equal(Priority.Urgent, a.Priority);
            Assert.Equal(Today.AddDays(-2), a.DueDate);
            Assert.Equal(1234.56m, a.Cost);
            Assert.Equal(Today, a.CreatedAt);
            Assert.Equal(new[] { "3tCgZT92j6fw8fXgwCL3Jm", "G2" }, a.Elements.Select(e => e.Guid));
            Assert.Equal("W-01", a.Elements[0].FmCode);
            Assert.Null(all[1].DueDate);
            Assert.Null(all[1].Cost);
            Assert.Empty(all[1].Elements);
            Assert.Equal(2, db.GetWorkOrder(a.Id)!.Elements.Count);
        }
    }

    [Fact]
    public void Completion_date_follows_status()
    {
        using var db = ProjectDatabase.Open(_path);
        var o = db.SaveWorkOrder(new WorkOrder { Title = "Air conditioning" }, Today);
        Assert.Null(o.CompletedAt);

        o.Status = WorkOrderStatus.Done;
        db.SaveWorkOrder(o, Today);
        Assert.Equal(Today, db.GetWorkOrder(o.Id)!.CompletedAt);

        o.Status = WorkOrderStatus.InProgress;
        db.SaveWorkOrder(o, Today);
        Assert.Null(db.GetWorkOrder(o.Id)!.CompletedAt);
    }

    [Fact]
    public void Empty_title_is_rejected()
    {
        using var db = ProjectDatabase.Open(_path);
        Assert.Throws<ArgumentException>(() => db.SaveWorkOrder(new WorkOrder { Title = "   " }));
    }

    [Fact]
    public void Settings_round_trip()
    {
        using var db = ProjectDatabase.Open(_path);
        db.SetSetting("model", "house.ifc");
        Assert.Equal("house.ifc", db.GetSetting("model"));
        db.SetSetting("model", null);
        Assert.Null(db.GetSetting("model"));
    }

    [Fact]
    public void Completing_a_recurring_order_creates_the_next_one_once()
    {
        using var db = ProjectDatabase.Open(_path);
        var o = db.SaveWorkOrder(new WorkOrder
        {
            Title = "Filter change", Type = WorkOrderType.Preventive, DueDate = new DateTime(2026, 11, 30),
            Recurrence = Recurrence.Quarterly, Elements = { new() { Guid = "AHU-1" } }, Cost = 50m,
        }, Today);

        o.Status = WorkOrderStatus.Done;
        db.SaveWorkOrder(o, Today);
        Assert.NotNull(o.NextOrderId);

        var next = db.GetWorkOrder(o.NextOrderId!.Value)!;
        Assert.Equal(new DateTime(2027, 2, 28), next.DueDate); // calendar months: 30 Nov + 3 months
        Assert.Equal(WorkOrderStatus.Reported, next.Status);
        Assert.Equal(Recurrence.Quarterly, next.Recurrence);
        Assert.Null(next.Cost);
        Assert.Equal("AHU-1", Assert.Single(next.Elements).Guid);
        Assert.Equal(2, next.Number);

        // Saving the done order again (or reopening and closing it) must not create a second copy.
        o.Note = "edited";
        db.SaveWorkOrder(o, Today);
        o.Status = WorkOrderStatus.InProgress;
        db.SaveWorkOrder(o, Today);
        o.Status = WorkOrderStatus.Done;
        db.SaveWorkOrder(o, Today);
        Assert.Equal(2, db.GetWorkOrders().Count);
    }

    [Fact]
    public void Next_due_date_keeps_schedule_unless_finished_very_late()
    {
        var onTime = new WorkOrder { Title = "x", DueDate = new DateTime(2026, 1, 31), CompletedAt = new DateTime(2026, 2, 2), Recurrence = Recurrence.Monthly };
        Assert.Equal(new DateTime(2026, 2, 28), ProjectDatabase.NextInSeries(onTime, Today).DueDate);

        var late = new WorkOrder { Title = "x", DueDate = new DateTime(2026, 1, 1), CompletedAt = new DateTime(2026, 3, 10), Recurrence = Recurrence.Monthly };
        Assert.Equal(new DateTime(2026, 4, 10), ProjectDatabase.NextInSeries(late, Today).DueDate);

        var weekly = new WorkOrder { Title = "x", CompletedAt = Today, Recurrence = new(RepeatUnit.Days, 10) };
        Assert.Equal(Today.AddDays(10), ProjectDatabase.NextInSeries(weekly, Today).DueDate);
    }

    [Fact]
    public void Companies_and_people_are_assigned_to_orders()
    {
        using var db = ProjectDatabase.Open(_path);
        var acme = db.SaveCompany(new Company { Name = "Acme HVAC", Phone = "011 123" });
        var other = db.SaveCompany(new Company { Name = "Other" });
        var ana = db.SavePerson(new Person { CompanyId = acme.Id, Name = "Ana", Role = "Technician" });

        // Choosing a person sets the company automatically.
        var o = db.SaveWorkOrder(new WorkOrder { Title = "Chiller", PersonId = ana.Id }, Today);
        var loaded = db.GetWorkOrder(o.Id)!;
        Assert.Equal(acme.Id, loaded.CompanyId);
        Assert.Equal("Ana (Acme HVAC)", loaded.AssigneeText);

        // The person moves to another company: the order follows.
        ana.CompanyId = other.Id;
        db.SavePerson(ana);
        Assert.Equal("Ana (Other)", db.GetWorkOrder(o.Id)!.AssigneeText);

        // Deleting the person keeps the company; deleting the company unassigns the order.
        db.DeletePerson(ana.Id);
        Assert.Equal("Other", db.GetWorkOrder(o.Id)!.AssigneeText);
        db.DeleteCompany(other.Id);
        Assert.Null(db.GetWorkOrder(o.Id)!.AssigneeText);
        Assert.Equal(new[] { "Acme HVAC" }, db.GetCompanies().Select(c => c.Name));
    }

    [Fact]
    public void Deleting_a_company_deletes_its_people()
    {
        using var db = ProjectDatabase.Open(_path);
        var c = db.SaveCompany(new Company { Name = "Temp" });
        db.SavePerson(new Person { CompanyId = c.Id, Name = "Marko" });
        db.DeleteCompany(c.Id);
        Assert.Empty(db.GetPeople());
    }

    [Fact]
    public void Link_elements_adds_only_new_ones_and_relink_by_fm_code()
    {
        using var db = ProjectDatabase.Open(_path);
        var o = db.SaveWorkOrder(new WorkOrder { Title = "Doors", Elements = { new() { Guid = "D1", FmCode = "DR-1" } } }, Today);
        Assert.Equal(1, db.LinkElements(o.Id, new[] { new OrderElement { Guid = "D1" }, new OrderElement { Guid = "D2", FmCode = "DR-2" } }));
        Assert.Equal(2, db.GetWorkOrder(o.Id)!.Elements.Count);

        // Re-exported model: D1 got a new GlobalId, D2 is unchanged.
        var guids = new HashSet<string> { "D1-new", "D2" };
        var byCode = new Dictionary<string, string> { ["DR-1"] = "D1-new", ["DR-2"] = "D2" };
        Assert.Equal(1, db.RelinkByFmCode(guids, byCode));
        Assert.Equal(new[] { "D1-new", "D2" }, db.GetWorkOrder(o.Id)!.Elements.Select(e => e.Guid).OrderBy(g => g));
    }

    [Fact]
    public void Version_1_project_is_migrated()
    {
        // A project as saved by v0.1.0.
        using (var c = new SqliteConnection($"Data Source={_path};Pooling=False"))
        {
            c.Open();
            c.Execute("""
                CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT);
                CREATE TABLE work_orders (Id INTEGER PRIMARY KEY AUTOINCREMENT, Number INTEGER NOT NULL UNIQUE, Title TEXT NOT NULL,
                    Type INTEGER NOT NULL, Priority INTEGER NOT NULL, Status INTEGER NOT NULL, Location TEXT, Equipment TEXT,
                    Description TEXT, Assignee TEXT, Note TEXT, DueDate TEXT, Cost TEXT, CreatedAt TEXT NOT NULL, CompletedAt TEXT,
                    ElementGuid TEXT, ElementName TEXT);
                CREATE INDEX ix_work_orders_element ON work_orders(ElementGuid);
                CREATE TABLE maintenance_plans (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Location TEXT,
                    Equipment TEXT, IntervalDays INTEGER NOT NULL, LastDone TEXT, Note TEXT, ElementGuid TEXT, ElementName TEXT);
                INSERT INTO settings VALUES ('model_path', 'Modeli\house.ifc');
                INSERT INTO work_orders (Number, Title, Type, Priority, Status, Assignee, CreatedAt, ElementGuid, ElementName)
                    VALUES (1, 'Leak', 0, 3, 0, 'Marko ', '2026-11-01', 'G1', 'Wall');
                INSERT INTO work_orders (Number, Title, Type, Priority, Status, Assignee, CreatedAt)
                    VALUES (2, 'Lamp', 0, 1, 3, 'marko', '2026-11-02');
                INSERT INTO work_orders (Number, Title, Type, Priority, Status, CreatedAt) VALUES (3, 'Nobody', 0, 1, 0, '2026-11-03');
                INSERT INTO maintenance_plans (Name, IntervalDays, LastDone, ElementGuid, ElementName, Note)
                    VALUES ('Filter AHU', 90, '2026-10-01', 'AHU', 'Air handler', 'Use F7 filters');
                INSERT INTO maintenance_plans (Name, IntervalDays) VALUES ('Fire extinguishers', 365);
                INSERT INTO maintenance_plans (Name, IntervalDays) VALUES ('Odd', 45);
                PRAGMA user_version = 1;
                """);
        }

        using var db = ProjectDatabase.Open(_path, Today);
        Assert.Null(db.GetSetting("model_path")); // moved to the models table (v3)
        var model = Assert.Single(db.GetModels());
        Assert.Equal("Modeli\\house.ifc", model.Path);
        Assert.Equal("house", model.Name);
        var orders = db.GetWorkOrders();
        Assert.Equal(6, orders.Count);

        var leak = orders[0];
        Assert.Equal("G1", Assert.Single(leak.Elements).Guid);
        Assert.Equal("Marko (Internal team)", leak.AssigneeText);
        Assert.Equal(leak.PersonId, orders[1].PersonId); // same name, different case/spaces → one person
        Assert.Null(orders[2].AssigneeText);
        Assert.Equal("Marko", Assert.Single(db.GetPeople()).Name);

        var filter = orders.Single(o => o.Title == "Filter AHU");
        Assert.Equal(Recurrence.Quarterly, filter.Recurrence);
        Assert.Equal(new DateTime(2026, 12, 30), filter.DueDate);
        Assert.Equal(WorkOrderType.Preventive, filter.Type);
        Assert.Equal("Use F7 filters", filter.Description);
        Assert.Equal("AHU", Assert.Single(filter.Elements).Guid);
        Assert.Equal(Recurrence.Yearly, orders.Single(o => o.Title == "Fire extinguishers").Recurrence);
        Assert.Equal(Today, orders.Single(o => o.Title == "Fire extinguishers").DueDate); // never done → due now
        Assert.Equal(new Recurrence(RepeatUnit.Days, 45), orders.Single(o => o.Title == "Odd").Recurrence);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, orders.Select(o => o.Number));
    }

    [Fact]
    public void Newer_project_is_refused()
    {
        using (var c = new SqliteConnection($"Data Source={_path};Pooling=False"))
        {
            c.Open();
            c.Execute("PRAGMA user_version = 99");
        }
        Assert.Throws<InvalidOperationException>(() => ProjectDatabase.Open(_path));
    }
}

public sealed class DrawingTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"fm-dwg-{Guid.NewGuid():N}.fmdb");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _path, _path + "-wal", _path + "-shm" })
            if (File.Exists(f)) File.Delete(f);
    }

    [Fact]
    public void Two_point_alignment_maps_both_points()
    {
        // A plan drawn in millimetres, rotated by 90° and moved.
        var d1 = (1000.0, 0.0); var d2 = (1000.0, 5000.0);
        var m1 = (10.0, 20.0); var m2 = (5.0, 20.0);
        var t = Similarity2D.FromTwoPoints(d1, d2, m1, m2);
        Assert.Equal(0.001, t.Scale, 9);
        Assert.Equal(Math.PI / 2, t.Rotation, 9);
        AssertPoint(m1, t.Apply(d1.Item1, d1.Item2));
        AssertPoint(m2, t.Apply(d2.Item1, d2.Item2));
        AssertPoint(d2, t.Inverse(m2.Item1, m2.Item2));
    }

    [Fact]
    public void Fixed_scale_alignment_keeps_the_scale()
    {
        var t = Similarity2D.FromTwoPointsFixedScale(0.01, (0, 0), (100, 0), (3, 4), (3, 5.02));
        Assert.Equal(0.01, t.Scale, 12);
        Assert.Equal(Math.PI / 2, t.Rotation, 9);
        AssertPoint((3, 4.51), t.Apply(50, 0));
        Assert.Throws<ArgumentException>(() => Similarity2D.FromTwoPoints((1, 1), (1, 1), (0, 0), (1, 0)));
    }

    private static void AssertPoint((double X, double Y) expected, (double X, double Y) actual)
    {
        Assert.Equal(expected.X, actual.X, 6);
        Assert.Equal(expected.Y, actual.Y, 6);
    }

    [Fact]
    public void Drawings_round_trip()
    {
        using var db = ProjectDatabase.Open(_path);
        var d = db.SaveDrawing(new DrawingInfo
        {
            Path = "Drawings\\Ground floor.dwg", Level = "Ground floor", Elevation = 0.02,
            Transform = new Similarity2D(0.001, 0.5, 10, -4), HiddenLayerSet = new HashSet<string> { "Dims", "Text" }, Aligned = true,
        });
        Assert.Equal("Ground floor", d.Name);
        var loaded = Assert.Single(db.GetDrawings());
        Assert.Equal(new Similarity2D(0.001, 0.5, 10, -4), loaded.Transform);
        Assert.True(loaded.Aligned);
        Assert.True(loaded.HiddenLayerSet.SetEquals(new[] { "dims", "text" }));
        loaded.Visible = false;
        db.SaveDrawing(loaded);
        Assert.False(db.GetDrawings()[0].Visible);
        db.DeleteDrawing(d.Id);
        Assert.Empty(db.GetDrawings());
        Assert.Throws<ArgumentException>(() => db.SaveDrawing(new DrawingInfo { Path = "x.dwg", Scale = 0 }));
    }
}

public sealed class ModelVersionTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"fm-models-{Guid.NewGuid():N}.fmdb");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_path)) File.Delete(_path);
    }

    [Fact]
    public void Models_and_versions_round_trip_and_prune_to_three()
    {
        using var db = ProjectDatabase.Open(_path);
        var m = db.SaveModel(new ModelInfo { Path = "Models/house.ifc" });
        Assert.Equal("house", m.Name);
        Assert.True(m.Id > 0);

        var t0 = new DateTime(2026, 1, 1);
        for (int i = 0; i < 5; i++)
            db.AddModelVersion(new ModelVersion { ModelId = m.Id, Path = $"Models/versions/v{i}.ifc", LoadedAt = t0.AddDays(i), ReplacedAt = t0.AddDays(i + 1) });
        Assert.Equal("Models/versions/v4.ifc", db.GetModelVersions(m.Id)[0].Path); // newest first

        var removed = db.PruneModelVersions(m.Id, 3);
        Assert.Equal(new[] { "Models/versions/v1.ifc", "Models/versions/v0.ifc" }, removed.Select(v => v.Path));
        Assert.Equal(new[] { "Models/versions/v4.ifc", "Models/versions/v3.ifc", "Models/versions/v2.ifc" }, db.GetModelVersions(m.Id).Select(v => v.Path));

        m.Path = "Models/house-2.ifc";
        m.Visible = false;
        db.SaveModel(m);
        var back = Assert.Single(db.GetModels());
        Assert.Equal("Models/house-2.ifc", back.Path);
        Assert.False(back.Visible);

        db.DeleteModel(m.Id);
        Assert.Empty(db.GetModels());
        Assert.Empty(db.GetModelVersions(m.Id)); // versions go with the model
    }
}
