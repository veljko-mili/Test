using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Fm.Core;

/// <summary>A project on the start screen.</summary>
public sealed class RecentProject
{
    public string Path { get; set; } = "";
    public DateTime LastOpened { get; set; }
    public bool Pinned { get; set; }
}

/// <summary>The projects shown on the start screen (pinned first, then the most recently opened).</summary>
public sealed class RecentProjectList
{
    public const int MaxUnpinned = 20;
    private readonly string _file;
    private List<RecentProject> _items = new();

    public RecentProjectList(string file)
    {
        _file = file;
        try
        {
            if (File.Exists(file))
                _items = JsonSerializer.Deserialize<List<RecentProject>>(File.ReadAllText(file)) ?? new();
        }
        catch (Exception) { _items = new(); } // a damaged list only loses the history
        _items.RemoveAll(p => string.IsNullOrWhiteSpace(p.Path));
    }

    public IReadOnlyList<RecentProject> Items => _items
        .OrderByDescending(p => p.Pinned)
        .ThenByDescending(p => p.LastOpened)
        .ToList();

    private RecentProject? Find(string path) =>
        _items.FirstOrDefault(p => string.Equals(Full(p.Path), Full(path), StringComparison.OrdinalIgnoreCase));

    private static string Full(string path)
    {
        try { return System.IO.Path.GetFullPath(path); }
        catch (Exception) { return path; }
    }

    /// <summary>Records that a project was opened now.</summary>
    public void Touch(string path, DateTime? when = null)
    {
        var p = Find(path);
        if (p is null) _items.Add(p = new RecentProject { Path = Full(path) });
        p.LastOpened = when ?? DateTime.Now;
        var old = _items.Where(x => !x.Pinned).OrderByDescending(x => x.LastOpened).Skip(MaxUnpinned).ToList();
        foreach (var x in old) _items.Remove(x);
        Save();
    }

    public void SetPinned(string path, bool pinned)
    {
        if (Find(path) is not { } p) return;
        p.Pinned = pinned;
        Save();
    }

    public void Remove(string path)
    {
        if (Find(path) is { } p && _items.Remove(p)) Save();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(_items, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (IOException) { /* not important */ }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Numbers for a project card, read without opening (or upgrading) the project.</summary>
public sealed record ProjectPeek(int OpenOrders, int UrgentOrders, int OverdueOrders, string? ModelPath)
{
    /// <summary>Reads a project file read-only; null when it cannot be read.</summary>
    public static ProjectPeek? Read(string path, DateTime today)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = 2,
            }.ToString());
            conn.Open();
            int open = 0, urgent = 0, overdue = 0;
            var day = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (HasTable(conn, "work_orders"))
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    SELECT COUNT(*),
                           COALESCE(SUM(CASE WHEN Priority = {(int)Priority.Urgent} THEN 1 ELSE 0 END), 0),
                           COALESCE(SUM(CASE WHEN DueDate IS NOT NULL AND substr(DueDate, 1, 10) < $day THEN 1 ELSE 0 END), 0)
                    FROM work_orders WHERE Status <> {(int)WorkOrderStatus.Done}
                    """;
                cmd.Parameters.AddWithValue("$day", day);
                using var r = cmd.ExecuteReader();
                if (r.Read()) { open = r.GetInt32(0); urgent = r.GetInt32(1); overdue = r.GetInt32(2); }
            }
            string? model = null;
            if (HasTable(conn, "models")) model = Scalar(conn, "SELECT Path FROM models ORDER BY Id LIMIT 1");
            else if (HasTable(conn, "settings")) model = Scalar(conn, "SELECT value FROM settings WHERE key = 'model_path'");
            if (!string.IsNullOrEmpty(model) && !System.IO.Path.IsPathRooted(model))
                model = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!, model));
            return new ProjectPeek(open, urgent, overdue, string.IsNullOrEmpty(model) ? null : model);
        }
        catch (Exception) { return null; }
    }

    private static bool HasTable(SqliteConnection c, string name)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $n";
        cmd.Parameters.AddWithValue("$n", name);
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    private static string? Scalar(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar() as string;
    }
}
