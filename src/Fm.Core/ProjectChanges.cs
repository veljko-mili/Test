using Dapper;
using Microsoft.Data.Sqlite;

namespace Fm.Core;

/// <summary>What came of undoing a step.</summary>
/// <param name="Conflict">Someone else changed the same data in the meantime; nothing was done.</param>
/// <param name="Reverse">The step that does it again (redo).</param>
/// <param name="Tables">Which tables were changed.</param>
public sealed record UndoOutcome(bool Done, bool Conflict, long Reverse, IReadOnlySet<string> Tables);

/// <summary>
/// Remembers what this program changes in the project, so it can be undone. The database itself writes down every row
/// before and after a change (temporary triggers, only for this connection), so no change can be forgotten; files are
/// moved instead of deleted. The steps are kept until the project is closed.
/// </summary>
public sealed class ProjectChanges : IDisposable
{
    private static readonly string[] Tables =
    {
        "work_orders", "order_elements", "order_documents", "companies", "people", "documents", "document_elements",
        "document_folders", "drawings", "room_names", "selection_sets", "selection_set_elements", "settings",
    };

    private readonly SqliteConnection _conn;
    private readonly string _trash;
    private readonly Dictionary<string, List<string>> _columns = new();
    private readonly Dictionary<long, List<(string From, string To)>> _files = new();
    private long _lastStep, _current;
    private int _trashNumber;

    internal ProjectChanges(SqliteConnection conn, string projectFolder)
    {
        _conn = conn;
        var trashRoot = Path.Combine(projectFolder, DocumentLibrary.RootFolder, ".undo");
        _trash = Path.Combine(trashRoot, Guid.NewGuid().ToString("N"));
        CleanOld(trashRoot);
        _conn.Execute("CREATE TEMP TABLE undo_state (step INTEGER NOT NULL); INSERT INTO undo_state VALUES (0);" +
                      "CREATE TEMP TABLE undo_log (seq INTEGER PRIMARY KEY, step INTEGER NOT NULL, tbl TEXT NOT NULL, op TEXT NOT NULL, row INTEGER NOT NULL);" +
                      "CREATE INDEX temp.ix_undo_log ON undo_log(step);");
        foreach (var t in Tables)
        {
            var cols = _conn.Query<(long Cid, string Name)>($"SELECT cid, name FROM pragma_table_info('{t}')").Select(c => c.Name).ToList();
            _columns[t] = cols;
            string List(string prefix) => string.Join(", ", cols.Select(c => $"{prefix}\"{c}\""));
            string Image(string phase, string row) => $"INSERT INTO undo_{t} SELECT max(seq), '{phase}', {row}.rowid, {List(row + ".")} FROM undo_log;";
            string Trigger(string op, string when, string images, string row) => $"""
                CREATE TEMP TRIGGER undo_{t}_{op} AFTER {when} ON main.{t} WHEN (SELECT step FROM undo_state) > 0 BEGIN
                    INSERT INTO undo_log (step, tbl, op, row) VALUES ((SELECT step FROM undo_state), '{t}', '{op}', {row}.rowid);
                    {images}
                END;
                """;
            _conn.Execute($"CREATE TEMP TABLE undo_{t} (_seq INTEGER, _phase TEXT, _row INTEGER, {List("")}); CREATE INDEX temp.ix_undo_{t} ON undo_{t}(_seq);"
                + Trigger("I", "INSERT", Image("a", "NEW"), "NEW")
                + Trigger("U", "UPDATE", Image("b", "OLD") + Image("a", "NEW"), "NEW")
                + Trigger("D", "DELETE", Image("b", "OLD"), "OLD"));
        }
    }

    // ---------- Steps ----------

    /// <summary>Starts a step: what is changed from now on belongs to it.</summary>
    public long Begin()
    {
        _current = ++_lastStep;
        SetState(_current);
        return _current;
    }

    /// <summary>More changes for a step that has ended (e.g. a slider that is still being dragged).</summary>
    public void Resume(long step)
    {
        _current = step;
        SetState(step);
    }

    /// <summary>
    /// Ends the step. Returns false when nothing was changed. Small changes the program makes by itself afterwards are
    /// written down with this step.
    /// </summary>
    public bool End(long step)
    {
        _current = 0;
        if (HasChanges(step)) return true;
        SetState(0);
        return false;
    }

    private bool HasChanges(long step) => _files.ContainsKey(step)
        || _conn.ExecuteScalar<long>("SELECT EXISTS (SELECT 1 FROM temp.undo_log WHERE step = @step)", new { step }) == 1;

    private void SetState(long step, SqliteTransaction? tx = null) => _conn.Execute("UPDATE temp.undo_state SET step = @step", new { step }, tx);

    /// <summary>
    /// Takes a step back. When someone else changed one of its rows in the meantime nothing is done and Conflict is
    /// reported, unless <paramref name="force"/>.
    /// </summary>
    public UndoOutcome Undo(long step, bool force = false)
    {
        var reverse = ++_lastStep;
        var touched = _conn.Query<string>("SELECT DISTINCT tbl FROM temp.undo_log WHERE step = @step", new { step }).ToHashSet();
        var files = _files.GetValueOrDefault(step) ?? new();
        var moved = new List<(string From, string To)>();
        using var tx = _conn.BeginTransaction();
        try
        {
            _conn.Execute("PRAGMA defer_foreign_keys = ON", transaction: tx); // the order of parents and children does not matter
            SetState(reverse, tx);
            foreach (var (seq, tbl, op, row) in _conn.Query<(long, string, string, long)>(
                         "SELECT seq, tbl, op, row FROM temp.undo_log WHERE step = @step ORDER BY seq DESC", new { step }, tx).ToList())
                if (!Reverse(seq, tbl, op, row, tx) && !force)
                {
                    tx.Rollback();
                    SetState(0);
                    return new UndoOutcome(false, true, 0, touched);
                }
            foreach (var (from, to) in files.AsEnumerable().Reverse())
            {
                MoveOnDisk(to, from);
                moved.Add((to, from));
            }
            tx.Commit();
        }
        catch
        {
            foreach (var (from, to) in moved.AsEnumerable().Reverse())
                try { MoveOnDisk(to, from); } catch (IOException) { /* nothing more can be done */ }
            try { tx.Rollback(); } catch (InvalidOperationException) { /* already rolled back */ }
            SetState(0);
            throw;
        }
        if (moved.Count > 0) _files[reverse] = moved;
        SetState(0);
        return new UndoOutcome(true, false, reverse, touched);
    }

    /// <summary>One row back. False when the row is not as this program left it.</summary>
    private bool Reverse(long seq, string t, string op, long row, SqliteTransaction tx)
    {
        var cols = _columns[t];
        bool AsLeft() => _conn.ExecuteScalar<long>(
            $"SELECT EXISTS (SELECT 1 FROM main.{t} x JOIN temp.undo_{t} u ON u._seq = @seq AND u._phase = 'a' WHERE x.rowid = @row AND " +
            string.Join(" AND ", cols.Select(c => $"x.\"{c}\" IS u.\"{c}\"")) + ")", new { seq, row }, tx) == 1;
        var names = string.Join(", ", cols.Select(c => $"\"{c}\""));
        bool ok;
        switch (op)
        {
            case "I":
                ok = AsLeft();
                _conn.Execute($"DELETE FROM main.{t} WHERE rowid = @row", new { row }, tx);
                return ok;
            case "U":
                ok = AsLeft();
                _conn.Execute($"UPDATE main.{t} SET ({names}) = (SELECT {names} FROM temp.undo_{t} WHERE _seq = @seq AND _phase = 'b') WHERE rowid = @row", new { seq, row }, tx);
                return ok;
            default:
                ok = _conn.ExecuteScalar<long>($"SELECT EXISTS (SELECT 1 FROM main.{t} WHERE rowid = @row)", new { row }, tx) == 0;
                if (ok) _conn.Execute($"INSERT INTO main.{t} (rowid, {names}) SELECT _row, {names} FROM temp.undo_{t} WHERE _seq = @seq AND _phase = 'b'", new { seq }, tx);
                return ok;
        }
    }

    // ---------- Files ----------

    /// <summary>Moves a file or a folder.</summary>
    public void Move(string from, string to)
    {
        MoveOnDisk(from, to);
        Remember(from, to);
    }

    /// <summary>Copies a new file into the project; a file that is there already is replaced.</summary>
    public void CopyIn(string source, string target)
    {
        if (File.Exists(target)) Move(target, TrashSlot(target));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target);
        Remember(TrashSlot(target), target); // undone: it goes to the trash
    }

    /// <summary>Takes a file away. It is really deleted when the project is closed.</summary>
    public void Delete(string file) => Move(file, TrashSlot(file));

    private void Remember(string from, string to)
    {
        if (_current == 0) return;
        if (!_files.TryGetValue(_current, out var list)) _files[_current] = list = new();
        list.Add((from, to));
    }

    private string TrashSlot(string file) => Path.Combine(_trash, (++_trashNumber).ToString(), Path.GetFileName(file));

    private static void MoveOnDisk(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to);
        // The trash is out of sight in Explorer
        if (to.Contains($"{Path.DirectorySeparatorChar}.undo{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && OperatingSystem.IsWindows())
            try { new DirectoryInfo(to[..(to.IndexOf(".undo", StringComparison.Ordinal) + 5)]).Attributes |= FileAttributes.Hidden; }
            catch (IOException) { /* only looks */ }
    }

    /// <summary>What a program that crashed left behind (older than a week, so not of a colleague who works now).</summary>
    private static void CleanOld(string trashRoot)
    {
        try
        {
            if (!Directory.Exists(trashRoot)) return;
            foreach (var d in Directory.GetDirectories(trashRoot))
                if (Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddDays(-7)) Directory.Delete(d, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_trash)) Directory.Delete(_trash, recursive: true);
            var root = Path.GetDirectoryName(_trash)!;
            if (Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
        }
        catch (IOException) { /* a file is open: it goes the next time */ }
        catch (UnauthorizedAccessException) { }
    }
}
