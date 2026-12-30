using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Fm.Core;

/// <summary>
/// A project is one SQLite file (.fmdb) holding work orders, companies, people and settings.
/// Several people can work on the same file on a shared drive.
/// </summary>
public sealed class ProjectDatabase : IDisposable
{
    public const string FileExtension = ".fmdb";
    private const int SchemaVersion = 10;

    /// <summary>Name of the company that old free-text assignees are moved into.</summary>
    public const string MigratedCompanyName = "Internal team";

    private readonly SqliteConnection _conn;
    private readonly DateTime _today;
    public string FilePath { get; }
    /// <summary>What was changed since the project was opened, to undo it.</summary>
    public ProjectChanges Changes { get; }

    static ProjectDatabase()
    {
        SqlMapper.AddTypeHandler(new DateTimeHandler());
        SqlMapper.AddTypeHandler(new NullableDateTimeHandler());
        SqlMapper.AddTypeHandler(new DecimalHandler());
    }

    private ProjectDatabase(string path, DateTime? today)
    {
        _today = (today ?? DateTime.Today).Date;
        FilePath = Path.GetFullPath(path);
        _conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = FilePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = 10,
        }.ToString());
        try
        {
            _conn.Open();
            _conn.Execute("PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 10000;");
            Migrate();
            Changes = new ProjectChanges(_conn, ProjectFolder);
        }
        catch
        {
            // Do not keep the file locked when it cannot be opened.
            _conn.Dispose();
            throw;
        }
    }

    /// <summary>Opens an existing project or creates a new one.</summary>
    /// <param name="today">Only for tests: the date used when old preventive plans are migrated.</param>
    public static ProjectDatabase Open(string path, DateTime? today = null) => new(path, today);

    public string ProjectName => Path.GetFileNameWithoutExtension(FilePath);
    public string ProjectFolder => Path.GetDirectoryName(FilePath)!;

    private void Migrate()
    {
        var version = _conn.ExecuteScalar<long>("PRAGMA user_version");
        if (version > SchemaVersion)
            throw new InvalidOperationException("This project was saved by a newer version of the program. Please update the program.");
        if (version == SchemaVersion) return;

        // Rebuilding a table that others reference needs foreign keys off (SQLite: they cannot change inside a transaction)
        _conn.Execute("PRAGMA foreign_keys = OFF");
        try { MigrateSteps(version); }
        finally { _conn.Execute("PRAGMA foreign_keys = ON"); }
        if (_conn.Query("PRAGMA foreign_key_check").Any())
            throw new InvalidOperationException("The project file is damaged (broken links between tables).");
    }

    private void MigrateSteps(long version)
    {
        using var tx = _conn.BeginTransaction();
        if (version < 1) CreateV1(tx);
        if (version < 2) MigrateToV2(tx);
        if (version < 3) MigrateToV3(tx);
        if (version < 4) MigrateToV4(tx);
        if (version < 5) MigrateToV5(tx);
        if (version < 6) MigrateToV6(tx);
        if (version < 7) MigrateToV7(tx);
        if (version < 8) MigrateToV8(tx);
        if (version < 9) MigrateToV9(tx);
        if (version < 10) MigrateToV10(tx);
        _conn.Execute($"PRAGMA user_version = {SchemaVersion}", transaction: tx);
        tx.Commit();
    }

    private void CreateV1(SqliteTransaction tx) => _conn.Execute("""
        CREATE TABLE IF NOT EXISTS settings (
            key   TEXT PRIMARY KEY,
            value TEXT
        );
        CREATE TABLE IF NOT EXISTS work_orders (
            Id           INTEGER PRIMARY KEY AUTOINCREMENT,
            Number       INTEGER NOT NULL UNIQUE,
            Title        TEXT NOT NULL,
            Type         INTEGER NOT NULL,
            Priority     INTEGER NOT NULL,
            Status       INTEGER NOT NULL,
            Location     TEXT,
            Equipment    TEXT,
            Description  TEXT,
            Assignee     TEXT,
            Note         TEXT,
            DueDate      TEXT,
            Cost         TEXT,
            CreatedAt    TEXT NOT NULL,
            CompletedAt  TEXT,
            ElementGuid  TEXT,
            ElementName  TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_work_orders_element ON work_orders(ElementGuid);
        CREATE TABLE IF NOT EXISTS maintenance_plans (
            Id           INTEGER PRIMARY KEY AUTOINCREMENT,
            Name         TEXT NOT NULL,
            Location     TEXT,
            Equipment    TEXT,
            IntervalDays INTEGER NOT NULL,
            LastDone     TEXT,
            Note         TEXT,
            ElementGuid  TEXT,
            ElementName  TEXT
        );
        """, transaction: tx);

    /// <summary>
    /// v2: recurring orders replace preventive plans, companies and people replace the free-text assignee,
    /// and an order can be linked to many model elements.
    /// </summary>
    /// <summary>v3: models (ready for several) with their earlier versions; the model path moves out of settings.</summary>
    private void MigrateToV3(SqliteTransaction tx)
    {
        _conn.Execute("""
            CREATE TABLE models (
                Id        INTEGER PRIMARY KEY AUTOINCREMENT,
                Name      TEXT NOT NULL,
                Path      TEXT NOT NULL,
                AddedAt   TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                Visible   INTEGER NOT NULL DEFAULT 1
            );
            CREATE TABLE model_versions (
                Id         INTEGER PRIMARY KEY AUTOINCREMENT,
                ModelId    INTEGER NOT NULL REFERENCES models(Id) ON DELETE CASCADE,
                Path       TEXT NOT NULL,
                LoadedAt   TEXT NOT NULL,
                ReplacedAt TEXT NOT NULL
            );
            CREATE INDEX ix_model_versions ON model_versions(ModelId);
            """, transaction: tx);
        var path = _conn.ExecuteScalar<string?>("SELECT value FROM settings WHERE key = 'model_path'", transaction: tx);
        if (!string.IsNullOrWhiteSpace(path))
        {
            var now = DateTime.Now;
            _conn.Execute("INSERT INTO models (Name, Path, AddedAt, UpdatedAt, Visible) VALUES (@name, @path, @now, @now, 1)",
                new { name = ModelName(path), path, now }, tx);
        }
        _conn.Execute("DELETE FROM settings WHERE key = 'model_path'", transaction: tx);
    }

    /// <summary>v4: the Documentation tab – folders, documents, their elements and work orders.</summary>
    private void MigrateToV4(SqliteTransaction tx)
    {
        _conn.Execute("""
            CREATE TABLE document_folders (
                Id        INTEGER PRIMARY KEY AUTOINCREMENT,
                Name      TEXT NOT NULL UNIQUE COLLATE NOCASE,
                SortOrder INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE documents (
                Id        INTEGER PRIMARY KEY AUTOINCREMENT,
                FolderId  INTEGER NOT NULL REFERENCES document_folders(Id),
                Name      TEXT NOT NULL,
                Path      TEXT NOT NULL,
                AddedAt   TEXT NOT NULL,
                ExpiresAt TEXT,
                Note      TEXT
            );
            CREATE INDEX ix_documents_folder ON documents(FolderId);
            CREATE TABLE document_elements (
                DocumentId INTEGER NOT NULL REFERENCES documents(Id) ON DELETE CASCADE,
                Guid       TEXT NOT NULL,
                Name       TEXT,
                FmCode     TEXT,
                PRIMARY KEY (DocumentId, Guid)
            );
            CREATE INDEX ix_document_elements_guid ON document_elements(Guid);
            CREATE TABLE order_documents (
                OrderId    INTEGER NOT NULL REFERENCES work_orders(Id) ON DELETE CASCADE,
                DocumentId INTEGER NOT NULL REFERENCES documents(Id) ON DELETE CASCADE,
                PRIMARY KEY (OrderId, DocumentId)
            );
            """, transaction: tx);
        int i = 0;
        foreach (var name in DocumentFolder.Defaults)
            _conn.Execute("INSERT INTO document_folders (Name, SortOrder) VALUES (@name, @i)", new { name, i = i++ }, tx);
    }

    /// <summary>v5: document folders can have sub-folders; a name must be unique only within its parent folder.</summary>
    private void MigrateToV5(SqliteTransaction tx) => _conn.Execute("""
        CREATE TABLE document_folders_v5 (
            Id        INTEGER PRIMARY KEY AUTOINCREMENT,
            ParentId  INTEGER REFERENCES document_folders(Id),
            Name      TEXT NOT NULL COLLATE NOCASE,
            SortOrder INTEGER NOT NULL DEFAULT 0
        );
        INSERT INTO document_folders_v5 (Id, ParentId, Name, SortOrder) SELECT Id, NULL, Name, SortOrder FROM document_folders;
        DROP TABLE document_folders;
        ALTER TABLE document_folders_v5 RENAME TO document_folders;
        CREATE UNIQUE INDEX ux_document_folders_name ON document_folders(IFNULL(ParentId, 0), Name COLLATE NOCASE);
        CREATE INDEX ix_document_folders_parent ON document_folders(ParentId);
        """, transaction: tx);

    /// <summary>v6: an order's cost can be in the project's second currency (null = the main one).</summary>
    private void MigrateToV6(SqliteTransaction tx) =>
        _conn.Execute("""
            ALTER TABLE work_orders ADD COLUMN Currency TEXT;
            ALTER TABLE models ADD COLUMN Version INTEGER NOT NULL DEFAULT 1;
            ALTER TABLE model_versions ADD COLUMN Number INTEGER NOT NULL DEFAULT 1;
            UPDATE model_versions SET Number = (SELECT COUNT(*) FROM model_versions v WHERE v.ModelId = model_versions.ModelId
                AND (v.ReplacedAt < model_versions.ReplacedAt OR (v.ReplacedAt = model_versions.ReplacedAt AND v.Id <= model_versions.Id)));
            UPDATE models SET Version = 1 + (SELECT COUNT(*) FROM model_versions v WHERE v.ModelId = models.Id);
            """, transaction: tx);

    /// <summary>v7: the place of an order in the model, and the page of a PDF plan.</summary>
    private void MigrateToV7(SqliteTransaction tx) =>
        _conn.Execute("""
            ALTER TABLE work_orders ADD COLUMN PlaceX REAL;
            ALTER TABLE work_orders ADD COLUMN PlaceY REAL;
            ALTER TABLE work_orders ADD COLUMN PlaceZ REAL;
            ALTER TABLE work_orders ADD COLUMN PlaceLevel TEXT;
            ALTER TABLE work_orders ADD COLUMN PlaceRoom TEXT;
            ALTER TABLE drawings ADD COLUMN Page INTEGER NOT NULL DEFAULT 0;
            """, transaction: tx);

    /// <summary>v8: names given to rooms, and selection sets.</summary>
    private void MigrateToV8(SqliteTransaction tx) =>
        _conn.Execute("""
            CREATE TABLE room_names (
                Guid   TEXT PRIMARY KEY,
                Number TEXT,
                Level  TEXT,
                Name   TEXT NOT NULL
            );
            CREATE TABLE selection_sets (
                Id   INTEGER PRIMARY KEY AUTOINCREMENT,
                Name TEXT NOT NULL UNIQUE COLLATE NOCASE
            );
            CREATE TABLE selection_set_elements (
                SetId  INTEGER NOT NULL REFERENCES selection_sets(Id) ON DELETE CASCADE,
                Guid   TEXT NOT NULL,
                Name   TEXT,
                FmCode TEXT,
                PRIMARY KEY (SetId, Guid)
            );
            """, transaction: tx);

    /// <summary>v9: each element of an order can be done on its own; its level and room, to find it in the list.</summary>
    private void MigrateToV9(SqliteTransaction tx) =>
        _conn.Execute("""
            ALTER TABLE order_elements ADD COLUMN DoneAt TEXT;
            ALTER TABLE order_elements ADD COLUMN Level TEXT;
            ALTER TABLE order_elements ADD COLUMN Room TEXT;
            """, transaction: tx);

    /// <summary>v10: values of the parameters that the lists of elements show, so they are there without the model too.</summary>
    private void MigrateToV10(SqliteTransaction tx) =>
        _conn.Execute("""
            CREATE TABLE element_params (
                Guid  TEXT NOT NULL,
                Name  TEXT NOT NULL COLLATE NOCASE,
                Value TEXT,
                PRIMARY KEY (Guid, Name)
            );
            """, transaction: tx);

    private static string ModelName(string path) => Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));

    private void MigrateToV2(SqliteTransaction tx)
    {
        _conn.Execute("""
            CREATE TABLE companies (
                Id       INTEGER PRIMARY KEY AUTOINCREMENT,
                Name     TEXT NOT NULL,
                Phone    TEXT,
                Email    TEXT,
                Address  TEXT,
                Note     TEXT
            );
            CREATE TABLE people (
                Id         INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId  INTEGER NOT NULL REFERENCES companies(Id) ON DELETE CASCADE,
                Name       TEXT NOT NULL,
                Role       TEXT,
                Phone      TEXT,
                Email      TEXT,
                Note       TEXT,
                Active     INTEGER NOT NULL DEFAULT 1
            );
            CREATE INDEX ix_people_company ON people(CompanyId);
            CREATE TABLE order_elements (
                OrderId  INTEGER NOT NULL REFERENCES work_orders(Id) ON DELETE CASCADE,
                Guid     TEXT NOT NULL,
                Name     TEXT,
                FmCode   TEXT,
                PRIMARY KEY (OrderId, Guid)
            );
            CREATE INDEX ix_order_elements_guid ON order_elements(Guid);
            CREATE TABLE drawings (
                Id            INTEGER PRIMARY KEY AUTOINCREMENT,
                Name          TEXT NOT NULL,
                Path          TEXT NOT NULL,
                Level         TEXT,
                Elevation     REAL NOT NULL DEFAULT 0,
                Scale         REAL NOT NULL DEFAULT 1,
                Rotation      REAL NOT NULL DEFAULT 0,
                Tx            REAL NOT NULL DEFAULT 0,
                Ty            REAL NOT NULL DEFAULT 0,
                Opacity       REAL NOT NULL DEFAULT 0.85,
                Visible       INTEGER NOT NULL DEFAULT 1,
                Aligned       INTEGER NOT NULL DEFAULT 0,
                HiddenLayers  TEXT
            );
            ALTER TABLE work_orders ADD COLUMN RepeatUnit INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE work_orders ADD COLUMN RepeatEvery INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE work_orders ADD COLUMN NextOrderId INTEGER;
            ALTER TABLE work_orders ADD COLUMN CompanyId INTEGER REFERENCES companies(Id) ON DELETE SET NULL;
            ALTER TABLE work_orders ADD COLUMN PersonId INTEGER REFERENCES people(Id) ON DELETE SET NULL;

            INSERT INTO order_elements (OrderId, Guid, Name)
                SELECT Id, ElementGuid, ElementName FROM work_orders WHERE IFNULL(ElementGuid, '') <> '';
            """, transaction: tx);

        // Free-text assignees become people of one company, so nothing is lost.
        var names = _conn.Query<string>(
            "SELECT DISTINCT TRIM(Assignee) FROM work_orders WHERE TRIM(IFNULL(Assignee, '')) <> ''", transaction: tx).ToList();
        if (names.Count > 0)
        {
            var companyId = _conn.ExecuteScalar<long>(
                "INSERT INTO companies (Name) VALUES (@MigratedCompanyName); SELECT last_insert_rowid();",
                new { MigratedCompanyName }, tx);
            foreach (var name in names.Distinct(StringComparer.CurrentCultureIgnoreCase))
            {
                var personId = _conn.ExecuteScalar<long>(
                    "INSERT INTO people (CompanyId, Name) VALUES (@companyId, @name); SELECT last_insert_rowid();",
                    new { companyId, name }, tx);
                _conn.Execute("UPDATE work_orders SET CompanyId = @companyId, PersonId = @personId WHERE TRIM(Assignee) = @name COLLATE NOCASE",
                    new { companyId, personId, name }, tx);
            }
        }

        // Each preventive plan becomes an open recurring order due on the plan's next date.
        var plans = _conn.Query<V1Plan>("SELECT * FROM maintenance_plans ORDER BY Name", transaction: tx).ToList();
        int number = _conn.ExecuteScalar<int>("SELECT IFNULL(MAX(Number), 0) FROM work_orders", transaction: tx);
        foreach (var p in plans)
        {
            var r = Recurrence.FromDays(p.IntervalDays);
            var due = p.LastDone is { } last ? last.Date.AddDays(p.IntervalDays) : _today;
            var id = _conn.ExecuteScalar<long>("""
                INSERT INTO work_orders (Number, Title, Type, Priority, Status, Location, Equipment, Description,
                    DueDate, CreatedAt, RepeatUnit, RepeatEvery)
                VALUES (@Number, @Title, @Type, @Priority, @Status, @Location, @Equipment, @Description,
                    @DueDate, @CreatedAt, @RepeatUnit, @RepeatEvery);
                SELECT last_insert_rowid();
                """, new
            {
                Number = ++number, Title = p.Name, Type = (int)WorkOrderType.Preventive, Priority = (int)Priority.Medium,
                Status = (int)WorkOrderStatus.Reported, p.Location, p.Equipment, Description = p.Note,
                DueDate = due, CreatedAt = _today, RepeatUnit = (int)r.Unit, RepeatEvery = r.Every,
            }, tx);
            if (!string.IsNullOrEmpty(p.ElementGuid))
                _conn.Execute("INSERT INTO order_elements (OrderId, Guid, Name) VALUES (@id, @ElementGuid, @ElementName)",
                    new { id, p.ElementGuid, p.ElementName }, tx);
        }

        _conn.Execute("""
            DROP INDEX IF EXISTS ix_work_orders_element;
            ALTER TABLE work_orders DROP COLUMN ElementGuid;
            ALTER TABLE work_orders DROP COLUMN ElementName;
            ALTER TABLE work_orders DROP COLUMN Assignee;
            DROP TABLE maintenance_plans;
            """, transaction: tx);
    }

    private sealed class V1Plan
    {
        public string Name { get; set; } = "";
        public string? Location { get; set; }
        public string? Equipment { get; set; }
        public int IntervalDays { get; set; }
        public DateTime? LastDone { get; set; }
        public string? Note { get; set; }
        public string? ElementGuid { get; set; }
        public string? ElementName { get; set; }
    }

    // ---------- Settings ----------
    public string? GetSetting(string key) =>
        _conn.ExecuteScalar<string?>("SELECT value FROM settings WHERE key = @key", new { key });

    public void SetSetting(string key, string? value)
    {
        if (value is null)
            _conn.Execute("DELETE FROM settings WHERE key = @key", new { key });
        else
            _conn.Execute("INSERT INTO settings(key, value) VALUES(@key, @value) ON CONFLICT(key) DO UPDATE SET value = excluded.value", new { key, value });
    }

    // ---------- Currencies ----------
    public ProjectCurrencies GetCurrencies()
    {
        var main = GetSetting(SettingKeys.MainCurrency) is { Length: > 0 } m ? m : Currencies.Default;
        var second = GetSetting(SettingKeys.SecondCurrency);
        return new ProjectCurrencies(main, string.IsNullOrEmpty(second) || second == main ? null : second);
    }

    /// <summary>How many orders have a cost in the main currency, or in the second one.</summary>
    public int CountCosts(bool second) => _conn.ExecuteScalar<int>(
        $"SELECT COUNT(*) FROM work_orders WHERE Cost IS NOT NULL AND Currency IS {(second ? "NOT NULL" : "NULL")}");

    /// <summary>
    /// Changes the project's currencies. Amounts are never converted: when the two currencies change places every
    /// order keeps its own one, otherwise the orders of a replaced currency get the new one. The second currency
    /// cannot be removed while orders use it.
    /// </summary>
    public void SetCurrencies(string main, string? second)
    {
        var old = GetCurrencies();
        // The old second currency becomes the main one: the old main one stays as the second while orders use it
        bool swap = old.Second is not null && main == old.Second;
        if (swap && (second is null || second == main) && CountCosts(second: false) > 0) second = old.Main;
        if (second == main) second = null;
        if (!swap && second is null && CountCosts(second: true) is var used and > 0)
            throw new InvalidOperationException($"{used} orders have a cost in {old.Second}.");

        using var tx = _conn.BeginTransaction();
        if (swap)
            _conn.Execute("UPDATE work_orders SET Currency = CASE WHEN Currency IS NULL THEN @second ELSE NULL END WHERE Cost IS NOT NULL",
                new { second }, tx);
        else if (second is not null)
            _conn.Execute("UPDATE work_orders SET Currency = @second WHERE Currency IS NOT NULL", new { second }, tx);
        Write(SettingKeys.MainCurrency, main);
        Write(SettingKeys.SecondCurrency, second);
        tx.Commit();

        void Write(string key, string? value) =>
            _conn.Execute("INSERT INTO settings(key, value) VALUES(@key, @value) ON CONFLICT(key) DO UPDATE SET value = excluded.value", new { key, value }, tx);
    }

    // ---------- Work orders ----------
    private const string OrderSelect = """
        SELECT w.*, c.Name AS CompanyName, p.Name AS PersonName
        FROM work_orders w
        LEFT JOIN companies c ON c.Id = w.CompanyId
        LEFT JOIN people p ON p.Id = w.PersonId
        """;

    public List<WorkOrder> GetWorkOrders()
    {
        var orders = _conn.Query<WorkOrder>(OrderSelect + " ORDER BY w.Number").ToList();
        var byId = orders.ToDictionary(o => o.Id);
        foreach (var e in _conn.Query<OrderElementRow>("SELECT OrderId, Guid, Name, FmCode, DoneAt, Level, Room FROM order_elements ORDER BY OrderId, rowid"))
            if (byId.TryGetValue(e.OrderId, out var o)) o.Elements.Add(e.ToElement());
        return orders;
    }

    public WorkOrder? GetWorkOrder(long id)
    {
        var o = _conn.QuerySingleOrDefault<WorkOrder>(OrderSelect + " WHERE w.Id = @id", new { id });
        if (o is not null)
            o.Elements = _conn.Query<OrderElement>("SELECT Guid, Name, FmCode, DoneAt, Level, Room FROM order_elements WHERE OrderId = @id ORDER BY rowid", new { id }).ToList();
        return o;
    }

    /// <summary>
    /// Saves an order. A new order gets the next number; the completion date follows the status.
    /// When a recurring order is completed for the first time, the next order of the series is created
    /// and its id is stored in <see cref="WorkOrder.NextOrderId"/>.
    /// </summary>
    public WorkOrder SaveWorkOrder(WorkOrder order, DateTime? today = null)
    {
        var day = (today ?? DateTime.Today).Date;
        order.Title = order.Title.Trim();
        if (order.Title.Length == 0) throw new ArgumentException("The order title is required.");
        if (order.RepeatUnit != RepeatUnit.None && order.RepeatEvery < 1)
            throw new ArgumentException("The repeat interval must be at least 1.");
        if (order.Cost is null || string.IsNullOrEmpty(order.Currency) || order.Currency == GetCurrencies().Main) order.Currency = null;
        if (order.PersonId is { } pid)
        {
            var personCompany = _conn.ExecuteScalar<long?>("SELECT CompanyId FROM people WHERE Id = @pid", new { pid });
            if (personCompany is null) order.PersonId = null;
            else order.CompanyId = personCompany;
        }

        if (order.Status == WorkOrderStatus.Done) order.CompletedAt ??= day;
        else order.CompletedAt = null;

        using var tx = _conn.BeginTransaction();
        if (order.Id == 0)
            Insert(order, day, tx);
        else
        {
            _conn.Execute("""
                UPDATE work_orders SET Title=@Title, Type=@Type, Priority=@Priority, Status=@Status,
                    Location=@Location, Equipment=@Equipment, Description=@Description,
                    Note=@Note, DueDate=@DueDate, Cost=@Cost, Currency=@Currency, CompletedAt=@CompletedAt,
                    RepeatUnit=@RepeatUnit, RepeatEvery=@RepeatEvery, NextOrderId=@NextOrderId,
                    CompanyId=@CompanyId, PersonId=@PersonId,
                    PlaceX=@PlaceX, PlaceY=@PlaceY, PlaceZ=@PlaceZ, PlaceLevel=@PlaceLevel, PlaceRoom=@PlaceRoom
                WHERE Id=@Id
                """, order, tx);
            WriteElements(order, tx);
        }

        if (order.Status == WorkOrderStatus.Done && order.Recurrence.IsSet && order.NextOrderId is null)
        {
            var next = NextInSeries(order, day);
            Insert(next, day, tx);
            order.NextOrderId = next.Id;
            _conn.Execute("UPDATE work_orders SET NextOrderId = @NextOrderId WHERE Id = @Id", order, tx);
        }
        tx.Commit();
        return order;
    }

    private void Insert(WorkOrder order, DateTime day, SqliteTransaction tx)
    {
        order.Number = _conn.ExecuteScalar<int>("SELECT IFNULL(MAX(Number), 0) + 1 FROM work_orders", transaction: tx);
        order.CreatedAt = order.CreatedAt == default ? day : order.CreatedAt.Date;
        order.Id = _conn.ExecuteScalar<long>("""
            INSERT INTO work_orders (Number, Title, Type, Priority, Status, Location, Equipment, Description,
                Note, DueDate, Cost, Currency, CreatedAt, CompletedAt, RepeatUnit, RepeatEvery, NextOrderId, CompanyId, PersonId,
                PlaceX, PlaceY, PlaceZ, PlaceLevel, PlaceRoom)
            VALUES (@Number, @Title, @Type, @Priority, @Status, @Location, @Equipment, @Description,
                @Note, @DueDate, @Cost, @Currency, @CreatedAt, @CompletedAt, @RepeatUnit, @RepeatEvery, @NextOrderId, @CompanyId, @PersonId,
                @PlaceX, @PlaceY, @PlaceZ, @PlaceLevel, @PlaceRoom);
            SELECT last_insert_rowid();
            """, order, tx);
        WriteElements(order, tx);
    }

    /// <summary>
    /// The next order of a recurring series. It keeps the schedule (due date + one period); if the work
    /// was finished so late that this date has already passed, it counts from the completion date instead.
    /// </summary>
    public static WorkOrder NextInSeries(WorkOrder done, DateTime today)
    {
        var r = done.Recurrence;
        var completed = done.CompletedAt ?? today;
        var due = r.After(done.DueDate ?? completed);
        if (due <= completed.Date) due = r.After(completed);

        var next = done.Clone();
        next.Id = 0;
        next.Number = 0;
        next.Status = WorkOrderStatus.Reported;
        next.CreatedAt = default;
        next.CompletedAt = null;
        next.Cost = null;
        next.Currency = null;
        next.Note = null;
        next.NextOrderId = null;
        next.DueDate = due;
        foreach (var e in next.Elements) e.DoneAt = null;
        return next;
    }

    private void WriteElements(WorkOrder order, SqliteTransaction tx)
    {
        _conn.Execute("DELETE FROM order_elements WHERE OrderId = @Id", order, tx);
        foreach (var e in order.Elements.Where(e => !string.IsNullOrEmpty(e.Guid)).DistinctBy(e => e.Guid))
            _conn.Execute("INSERT INTO order_elements (OrderId, Guid, Name, FmCode, DoneAt, Level, Room) VALUES (@OrderId, @Guid, @Name, @FmCode, @DoneAt, @Level, @Room)",
                new { OrderId = order.Id, e.Guid, e.Name, e.FmCode, e.DoneAt, e.Level, e.Room }, tx);
    }

    private sealed class OrderElementRow
    {
        public long OrderId { get; set; }
        public string Guid { get; set; } = "";
        public string? Name { get; set; }
        public string? FmCode { get; set; }
        public DateTime? DoneAt { get; set; }
        public string? Level { get; set; }
        public string? Room { get; set; }
        public OrderElement ToElement() => new() { Guid = Guid, Name = Name, FmCode = FmCode, DoneAt = DoneAt, Level = Level, Room = Room };
    }

    /// <summary>Marks elements of an order as done on a day, or as not done (null).</summary>
    public void SetElementsDone(long orderId, IEnumerable<string> guids, DateTime? day)
    {
        using var tx = _conn.BeginTransaction();
        foreach (var guid in guids)
            _conn.Execute("UPDATE order_elements SET DoneAt = @day WHERE OrderId = @orderId AND Guid = @guid", new { orderId, guid, day = day?.Date }, tx);
        tx.Commit();
    }

    /// <summary>Where the elements of orders are (from the model).</summary>
    public void SetElementPlaces(IEnumerable<(string Guid, string? Level, string? Room)> places)
    {
        using var tx = _conn.BeginTransaction();
        foreach (var (guid, level, room) in places)
            _conn.Execute("UPDATE order_elements SET Level = @level, Room = @room WHERE Guid = @guid AND (Level IS NOT @level OR Room IS NOT @room)", new { guid, level, room }, tx);
        tx.Commit();
    }

    /// <summary>Adds elements to an existing order (already linked ones are kept). Returns how many were new.</summary>
    public int LinkElements(long orderId, IEnumerable<OrderElement> elements)
    {
        using var tx = _conn.BeginTransaction();
        int added = 0;
        foreach (var e in elements.Where(e => !string.IsNullOrEmpty(e.Guid)))
            added += _conn.Execute("INSERT OR IGNORE INTO order_elements (OrderId, Guid, Name, FmCode, Level, Room) VALUES (@orderId, @Guid, @Name, @FmCode, @Level, @Room)",
                new { orderId, e.Guid, e.Name, e.FmCode, e.Level, e.Room }, tx);
        tx.Commit();
        return added;
    }

    /// <summary>
    /// After a model is re-exported, an element may get a new GlobalId. Links whose GlobalId is no longer
    /// in the model are moved to the element with the same FM code. Returns how many links were updated.
    /// </summary>
    public int RelinkByFmCode(IReadOnlySet<string> modelGuids, IReadOnlyDictionary<string, string> guidByFmCode)
    {
        var stale = _conn.Query<(long OrderId, string Guid, string FmCode)>(
            "SELECT OrderId, Guid, FmCode FROM order_elements WHERE IFNULL(FmCode, '') <> ''").ToList();
        using var tx = _conn.BeginTransaction();
        int n = 0;
        foreach (var (orderId, guid, code) in stale)
        {
            if (modelGuids.Contains(guid) || !guidByFmCode.TryGetValue(code, out var newGuid) || newGuid == guid) continue;
            n += _conn.Execute("UPDATE OR IGNORE order_elements SET Guid = @newGuid WHERE OrderId = @orderId AND Guid = @guid",
                new { newGuid, orderId, guid }, tx);
        }
        var staleDocs = _conn.Query<(long DocumentId, string Guid, string FmCode)>(
            "SELECT DocumentId, Guid, FmCode FROM document_elements WHERE IFNULL(FmCode, '') <> ''", transaction: tx).ToList();
        foreach (var (docId, guid, code) in staleDocs)
        {
            if (modelGuids.Contains(guid) || !guidByFmCode.TryGetValue(code, out var newGuid) || newGuid == guid) continue;
            n += _conn.Execute("UPDATE OR IGNORE document_elements SET Guid = @newGuid WHERE DocumentId = @docId AND Guid = @guid",
                new { newGuid, docId, guid }, tx);
        }
        var staleSets = _conn.Query<(long SetId, string Guid, string FmCode)>(
            "SELECT SetId, Guid, FmCode FROM selection_set_elements WHERE IFNULL(FmCode, '') <> ''", transaction: tx).ToList();
        foreach (var (setId, guid, code) in staleSets)
        {
            if (modelGuids.Contains(guid) || !guidByFmCode.TryGetValue(code, out var newGuid) || newGuid == guid) continue;
            n += _conn.Execute("UPDATE OR IGNORE selection_set_elements SET Guid = @newGuid WHERE SetId = @setId AND Guid = @guid",
                new { newGuid, setId, guid }, tx);
        }
        tx.Commit();
        return n;
    }

    // ---------- Documents ----------
    public List<DocumentFolder> GetDocumentFolders() =>
        _conn.Query<DocumentFolder>("SELECT * FROM document_folders ORDER BY SortOrder, Name").ToList();

    public DocumentFolder SaveDocumentFolder(DocumentFolder f)
    {
        f.Name = f.Name.Trim();
        if (f.Name.Length == 0) throw new ArgumentException("The folder name is required.");
        if (f.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || f.Name is "." or "..")
            throw new ArgumentException("The folder name cannot contain \\ / : * ? \" < > |");
        if (f.ParentId is { } parent && f.Id != 0 && SubtreeIds(f.Id).Contains(parent))
            throw new ArgumentException("A folder cannot be moved into itself or one of its own sub-folders.");
        var clash = _conn.ExecuteScalar<long?>(
            "SELECT Id FROM document_folders WHERE IFNULL(ParentId, 0) = IFNULL(@ParentId, 0) AND Name = @Name COLLATE NOCASE AND Id <> @Id", f);
        if (clash is not null) throw new ArgumentException($"A folder \"{f.Name}\" already exists there.");
        if (f.Id == 0)
        {
            f.SortOrder = f.SortOrder != 0 ? f.SortOrder : _conn.ExecuteScalar<int>("SELECT IFNULL(MAX(SortOrder), 0) + 1 FROM document_folders");
            f.Id = _conn.ExecuteScalar<long>(
                "INSERT INTO document_folders (ParentId, Name, SortOrder) VALUES (@ParentId, @Name, @SortOrder); SELECT last_insert_rowid();", f);
        }
        else _conn.Execute("UPDATE document_folders SET ParentId=@ParentId, Name=@Name, SortOrder=@SortOrder WHERE Id=@Id", f);
        return f;
    }

    /// <summary>The folder and all folders inside it (at any depth).</summary>
    public List<long> SubtreeIds(long id) => _conn.Query<long>("""
        WITH RECURSIVE t(Id) AS (SELECT @id UNION ALL SELECT f.Id FROM document_folders f JOIN t ON f.ParentId = t.Id)
        SELECT Id FROM t
        """, new { id }).ToList();

    /// <summary>Deletes a folder with its sub-folders; their documents move to <paramref name="moveToId"/>.</summary>
    public void DeleteDocumentFolder(long id, long moveToId)
    {
        var ids = SubtreeIds(id);
        if (ids.Contains(moveToId)) throw new ArgumentException("The documents must move to another folder.");
        using var tx = _conn.BeginTransaction();
        _conn.Execute("UPDATE documents SET FolderId = @moveToId WHERE FolderId IN @ids", new { ids, moveToId }, tx);
        foreach (var f in ids.AsEnumerable().Reverse()) // the deepest first
            _conn.Execute("DELETE FROM document_folders WHERE Id = @f", new { f }, tx);
        tx.Commit();
    }

    public List<DocumentInfo> GetDocuments()
    {
        var docs = _conn.Query<DocumentInfo>("SELECT * FROM documents ORDER BY Name COLLATE NOCASE").ToList();
        var byId = docs.ToDictionary(d => d.Id);
        foreach (var e in _conn.Query<(long DocumentId, string Guid, string? Name, string? FmCode)>(
                     "SELECT DocumentId, Guid, Name, FmCode FROM document_elements ORDER BY DocumentId, rowid"))
            if (byId.TryGetValue(e.DocumentId, out var d))
                d.Elements.Add(new OrderElement { Guid = e.Guid, Name = e.Name, FmCode = e.FmCode });
        return docs;
    }

    public DocumentInfo SaveDocument(DocumentInfo d)
    {
        if (string.IsNullOrWhiteSpace(d.Path)) throw new ArgumentException("The document file is required.");
        d.Name = string.IsNullOrWhiteSpace(d.Name) ? Path.GetFileName(d.Path.Replace('\\', '/')) : d.Name.Trim();
        if (d.AddedAt == default) d.AddedAt = DateTime.Today;
        using var tx = _conn.BeginTransaction();
        if (d.Id == 0)
            d.Id = _conn.ExecuteScalar<long>("""
                INSERT INTO documents (FolderId, Name, Path, AddedAt, ExpiresAt, Note) VALUES (@FolderId, @Name, @Path, @AddedAt, @ExpiresAt, @Note);
                SELECT last_insert_rowid();
                """, d, tx);
        else
            _conn.Execute("UPDATE documents SET FolderId=@FolderId, Name=@Name, Path=@Path, AddedAt=@AddedAt, ExpiresAt=@ExpiresAt, Note=@Note WHERE Id=@Id", d, tx);
        _conn.Execute("DELETE FROM document_elements WHERE DocumentId = @Id", d, tx);
        foreach (var e in d.Elements.Where(e => !string.IsNullOrEmpty(e.Guid)).DistinctBy(e => e.Guid))
            _conn.Execute("INSERT INTO document_elements (DocumentId, Guid, Name, FmCode) VALUES (@DocumentId, @Guid, @Name, @FmCode)",
                new { DocumentId = d.Id, e.Guid, e.Name, e.FmCode }, tx);
        tx.Commit();
        return d;
    }

    public void DeleteDocument(long id) => _conn.Execute("DELETE FROM documents WHERE Id = @id", new { id });

    /// <summary>Documents attached to a work order.</summary>
    public List<long> GetOrderDocumentIds(long orderId) =>
        _conn.Query<long>("SELECT DocumentId FROM order_documents WHERE OrderId = @orderId ORDER BY rowid", new { orderId }).ToList();

    /// <summary>Work orders a document is attached to.</summary>
    public List<long> GetDocumentOrderIds(long documentId) =>
        _conn.Query<long>("SELECT OrderId FROM order_documents WHERE DocumentId = @documentId", new { documentId }).ToList();

    /// <summary>All attachments as (order, document) pairs.</summary>
    public List<(long OrderId, long DocumentId)> GetOrderDocuments() =>
        _conn.Query<(long, long)>("SELECT OrderId, DocumentId FROM order_documents ORDER BY rowid").ToList();

    public void SetOrderDocuments(long orderId, IEnumerable<long> documentIds)
    {
        using var tx = _conn.BeginTransaction();
        _conn.Execute("DELETE FROM order_documents WHERE OrderId = @orderId", new { orderId }, tx);
        foreach (var id in documentIds.Distinct())
            _conn.Execute("INSERT OR IGNORE INTO order_documents (OrderId, DocumentId) VALUES (@orderId, @id)", new { orderId, id }, tx);
        tx.Commit();
    }

    public void DeleteWorkOrder(long id)
    {
        _conn.Execute("UPDATE work_orders SET NextOrderId = NULL WHERE NextOrderId = @id", new { id });
        _conn.Execute("DELETE FROM work_orders WHERE Id = @id", new { id });
    }

    // ---------- Models ----------
    public List<ModelInfo> GetModels() => _conn.Query<ModelInfo>("SELECT * FROM models ORDER BY Id").ToList();

    public ModelInfo SaveModel(ModelInfo m)
    {
        if (string.IsNullOrWhiteSpace(m.Path)) throw new ArgumentException("The model file is required.");
        m.Name = string.IsNullOrWhiteSpace(m.Name) ? ModelName(m.Path) : m.Name.Trim();
        if (m.AddedAt == default) m.AddedAt = DateTime.Now;
        if (m.UpdatedAt == default) m.UpdatedAt = m.AddedAt;
        if (m.Id == 0)
            m.Id = _conn.ExecuteScalar<long>("""
                INSERT INTO models (Name, Path, AddedAt, UpdatedAt, Visible, Version) VALUES (@Name, @Path, @AddedAt, @UpdatedAt, @Visible, @Version);
                SELECT last_insert_rowid();
                """, m);
        else
            _conn.Execute("UPDATE models SET Name=@Name, Path=@Path, AddedAt=@AddedAt, UpdatedAt=@UpdatedAt, Visible=@Visible, Version=@Version WHERE Id=@Id", m);
        return m;
    }

    public void DeleteModel(long id) => _conn.Execute("DELETE FROM models WHERE Id = @id", new { id });

    /// <summary>Earlier files of a model, newest first.</summary>
    public List<ModelVersion> GetModelVersions(long modelId) =>
        _conn.Query<ModelVersion>("SELECT * FROM model_versions WHERE ModelId = @modelId ORDER BY ReplacedAt DESC, Id DESC", new { modelId }).ToList();

    public ModelVersion AddModelVersion(ModelVersion v)
    {
        v.Id = _conn.ExecuteScalar<long>("""
            INSERT INTO model_versions (ModelId, Path, LoadedAt, ReplacedAt, Number) VALUES (@ModelId, @Path, @LoadedAt, @ReplacedAt, @Number);
            SELECT last_insert_rowid();
            """, v);
        return v;
    }

    public void DeleteModelVersion(long id) => _conn.Execute("DELETE FROM model_versions WHERE Id = @id", new { id });

    /// <summary>Removes all but the newest <paramref name="keep"/> versions and returns the removed ones (to delete their files).</summary>
    public List<ModelVersion> PruneModelVersions(long modelId, int keep)
    {
        var old = GetModelVersions(modelId).Skip(keep).ToList();
        foreach (var v in old) DeleteModelVersion(v.Id);
        return old;
    }

    // ---------- Rooms ----------
    public List<RoomName> GetRoomNames() => _conn.Query<RoomName>("SELECT * FROM room_names").ToList();

    /// <summary>Gives a room a name; an empty name goes back to the one from the model.</summary>
    public void SetRoomName(RoomName room)
    {
        if (string.IsNullOrEmpty(room.Guid)) throw new ArgumentException("The room has no GlobalId.");
        room.Name = room.Name.Trim();
        if (room.Name.Length == 0) _conn.Execute("DELETE FROM room_names WHERE Guid = @Guid OR (Number IS NOT NULL AND Number = @Number AND Level IS @Level)", room);
        else
            _conn.Execute("""
                INSERT INTO room_names (Guid, Number, Level, Name) VALUES (@Guid, @Number, @Level, @Name)
                ON CONFLICT(Guid) DO UPDATE SET Number = excluded.Number, Level = excluded.Level, Name = excluded.Name
                """, room);
    }

    /// <summary>A room got another name: the elements of orders in it too.</summary>
    public void RenameElementRoom(string level, string old, string now) =>
        _conn.Execute("UPDATE order_elements SET Room = @now WHERE Room = @old AND Level = @level", new { level, old, now });

    /// <summary>The room of an order's place got another name (only the texts change).</summary>
    public void SetOrderRoom(long orderId, string? room, string? location) =>
        _conn.Execute("UPDATE work_orders SET PlaceRoom = @room, Location = @location WHERE Id = @orderId", new { orderId, room, location });

    // ---------- Parameters of elements ----------
    public List<(string Guid, string Name, string? Value)> GetElementParams() =>
        _conn.Query<(string, string, string?)>("SELECT Guid, Name, Value FROM element_params").ToList();

    /// <summary>Keeps values from the model (not a step for undo: they only repeat what the model says).</summary>
    public void SetElementParams(IEnumerable<(string Guid, string Name, string? Value)> values)
    {
        using var tx = _conn.BeginTransaction();
        foreach (var (guid, name, value) in values)
            _conn.Execute("INSERT INTO element_params (Guid, Name, Value) VALUES (@guid, @name, @value) ON CONFLICT(Guid, Name) DO UPDATE SET Value = excluded.Value",
                new { guid, name, value }, tx);
        tx.Commit();
    }

    // ---------- Selection sets ----------
    public List<SelectionSet> GetSelectionSets()
    {
        var sets = _conn.Query<SelectionSet>("SELECT * FROM selection_sets ORDER BY Name COLLATE NOCASE").ToList();
        var byId = sets.ToDictionary(s => s.Id);
        foreach (var e in _conn.Query<(long SetId, string Guid, string? Name, string? FmCode)>("SELECT SetId, Guid, Name, FmCode FROM selection_set_elements ORDER BY rowid"))
            if (byId.TryGetValue(e.SetId, out var s)) s.Elements.Add(new OrderElement { Guid = e.Guid, Name = e.Name, FmCode = e.FmCode });
        return sets;
    }

    /// <summary>Adds or renames a set (its elements are changed with the two methods below).</summary>
    public SelectionSet SaveSelectionSet(SelectionSet s)
    {
        s.Name = s.Name.Trim();
        if (s.Name.Length == 0) throw new ArgumentException("The selection set needs a name.");
        if (_conn.ExecuteScalar<long?>("SELECT Id FROM selection_sets WHERE Name = @Name COLLATE NOCASE AND Id <> @Id", s) is not null)
            throw new ArgumentException($"A selection set \"{s.Name}\" already exists.");
        if (s.Id == 0) s.Id = _conn.ExecuteScalar<long>("INSERT INTO selection_sets (Name) VALUES (@Name); SELECT last_insert_rowid();", s);
        else _conn.Execute("UPDATE selection_sets SET Name = @Name WHERE Id = @Id", s);
        return s;
    }

    public void DeleteSelectionSet(long id) => _conn.Execute("DELETE FROM selection_sets WHERE Id = @id", new { id });

    /// <summary>Returns how many elements were not in the set yet.</summary>
    public int AddToSelectionSet(long setId, IEnumerable<OrderElement> elements)
    {
        using var tx = _conn.BeginTransaction();
        int added = 0;
        foreach (var e in elements.Where(e => !string.IsNullOrEmpty(e.Guid)))
            added += _conn.Execute("INSERT OR IGNORE INTO selection_set_elements (SetId, Guid, Name, FmCode) VALUES (@setId, @Guid, @Name, @FmCode)",
                new { setId, e.Guid, e.Name, e.FmCode }, tx);
        tx.Commit();
        return added;
    }

    public void RemoveFromSelectionSet(long setId, IEnumerable<string> guids) =>
        _conn.Execute("DELETE FROM selection_set_elements WHERE SetId = @setId AND Guid IN @guids", new { setId, guids = guids.ToList() });

    // ---------- Drawings ----------
    public List<DrawingInfo> GetDrawings() =>
        _conn.Query<DrawingInfo>("SELECT * FROM drawings ORDER BY Level, Name").ToList();

    public DrawingInfo SaveDrawing(DrawingInfo d)
    {
        if (string.IsNullOrWhiteSpace(d.Path)) throw new ArgumentException("The drawing file is required.");
        if (!(d.Scale > 0) || double.IsInfinity(d.Scale)) throw new ArgumentException("The drawing scale must be positive.");
        d.Name = string.IsNullOrWhiteSpace(d.Name) ? Path.GetFileNameWithoutExtension(d.Path.Replace('\\', '/')) : d.Name.Trim();
        d.Opacity = Math.Clamp(d.Opacity, 0.05, 1);
        if (d.Id == 0)
            d.Id = _conn.ExecuteScalar<long>("""
                INSERT INTO drawings (Name, Path, Level, Elevation, Scale, Rotation, Tx, Ty, Opacity, Visible, Aligned, HiddenLayers, Page)
                VALUES (@Name, @Path, @Level, @Elevation, @Scale, @Rotation, @Tx, @Ty, @Opacity, @Visible, @Aligned, @HiddenLayers, @Page);
                SELECT last_insert_rowid();
                """, d);
        else
            _conn.Execute("""
                UPDATE drawings SET Name=@Name, Path=@Path, Level=@Level, Elevation=@Elevation, Scale=@Scale, Rotation=@Rotation,
                    Tx=@Tx, Ty=@Ty, Opacity=@Opacity, Visible=@Visible, Aligned=@Aligned, HiddenLayers=@HiddenLayers, Page=@Page
                WHERE Id=@Id
                """, d);
        return d;
    }

    public void DeleteDrawing(long id) => _conn.Execute("DELETE FROM drawings WHERE Id = @id", new { id });

    // ---------- Companies and people ----------
    public List<Company> GetCompanies() =>
        _conn.Query<Company>("SELECT * FROM companies ORDER BY Name COLLATE NOCASE").ToList();

    public List<Person> GetPeople() =>
        _conn.Query<Person>("SELECT * FROM people ORDER BY Name COLLATE NOCASE").ToList();

    public Company SaveCompany(Company c)
    {
        c.Name = c.Name.Trim();
        if (c.Name.Length == 0) throw new ArgumentException("The company name is required.");
        if (c.Id == 0)
            c.Id = _conn.ExecuteScalar<long>("""
                INSERT INTO companies (Name, Phone, Email, Address, Note) VALUES (@Name, @Phone, @Email, @Address, @Note);
                SELECT last_insert_rowid();
                """, c);
        else
            _conn.Execute("UPDATE companies SET Name=@Name, Phone=@Phone, Email=@Email, Address=@Address, Note=@Note WHERE Id=@Id", c);
        return c;
    }

    /// <summary>Deletes a company and its people; their orders stay, but become unassigned.</summary>
    public void DeleteCompany(long id) => _conn.Execute("DELETE FROM companies WHERE Id = @id", new { id });

    public Person SavePerson(Person p)
    {
        p.Name = p.Name.Trim();
        if (p.Name.Length == 0) throw new ArgumentException("The person's name is required.");
        if (p.CompanyId == 0) throw new ArgumentException("A person must belong to a company.");
        if (p.Id == 0)
            p.Id = _conn.ExecuteScalar<long>("""
                INSERT INTO people (CompanyId, Name, Role, Phone, Email, Note, Active)
                VALUES (@CompanyId, @Name, @Role, @Phone, @Email, @Note, @Active);
                SELECT last_insert_rowid();
                """, p);
        else
        {
            using var tx = _conn.BeginTransaction();
            _conn.Execute("UPDATE people SET CompanyId=@CompanyId, Name=@Name, Role=@Role, Phone=@Phone, Email=@Email, Note=@Note, Active=@Active WHERE Id=@Id", p, tx);
            // Orders follow the person if they move to another company.
            _conn.Execute("UPDATE work_orders SET CompanyId = @CompanyId WHERE PersonId = @Id", p, tx);
            tx.Commit();
        }
        return p;
    }

    /// <summary>Deletes a person; their orders stay assigned to the company.</summary>
    public void DeletePerson(long id) => _conn.Execute("DELETE FROM people WHERE Id = @id", new { id });

    public void Dispose()
    {
        Changes.Dispose();
        _conn.Dispose();
        SqliteConnection.ClearAllPools();
    }

    // ---------- Conversions (dates as ISO text, amounts as invariant text) ----------
    private sealed class DateTimeHandler : SqlMapper.TypeHandler<DateTime>
    {
        public override void SetValue(System.Data.IDbDataParameter p, DateTime v) => p.Value = v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        public override DateTime Parse(object v) => DateTime.Parse((string)v, CultureInfo.InvariantCulture);
    }

    private sealed class NullableDateTimeHandler : SqlMapper.TypeHandler<DateTime?>
    {
        public override void SetValue(System.Data.IDbDataParameter p, DateTime? v) =>
            p.Value = v is { } d ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : DBNull.Value;
        public override DateTime? Parse(object v) =>
            v is null or DBNull ? null : DateTime.Parse((string)v, CultureInfo.InvariantCulture);
    }

    private sealed class DecimalHandler : SqlMapper.TypeHandler<decimal>
    {
        public override void SetValue(System.Data.IDbDataParameter p, decimal v) => p.Value = v.ToString(CultureInfo.InvariantCulture);
        public override decimal Parse(object v) => v switch
        {
            string s => decimal.Parse(s, CultureInfo.InvariantCulture),
            _ => Convert.ToDecimal(v, CultureInfo.InvariantCulture),
        };
    }
}
