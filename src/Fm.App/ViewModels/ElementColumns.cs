using System.IO;
using System.Text;
using System.Text.Json;
using Fm.Core;

namespace Fm.App.ViewModels;

/// <summary>What the lists of elements can show besides the parameters of the model.</summary>
public static class ElementColumns
{
    public const string Name = "Name";
    public const string Level = "Level";
    public const string Room = "Room";
    public const string Done = "Done on";
    public static readonly string[] Own = { Name, Level, Room, Done };
    public static bool IsOwn(string column) => Own.Contains(column, StringComparer.OrdinalIgnoreCase);
}

public partial class MainViewModel
{
    private const string ColumnsSetting = "elements.columns";
    private IReadOnlyList<string>? _columns;
    private Dictionary<string, Dictionary<string, string>> _elementParams = new();

    /// <summary>The columns of all lists of elements in this project; only the name at first.</summary>
    public IReadOnlyList<string> ElementColumns
    {
        get
        {
            if (_columns is not null) return _columns;
            List<string>? saved = null;
            try { saved = Db?.GetSetting(ColumnsSetting) is { Length: > 0 } s ? JsonSerializer.Deserialize<List<string>>(s) : null; }
            catch (JsonException) { /* then as at first */ }
            return _columns = saved is { Count: > 0 } ? saved : new[] { ViewModels.ElementColumns.Name };
        }
        set
        {
            if (value.SequenceEqual(ElementColumns)) return;
            Change("Choose the columns", () => { Db!.SetSetting(ColumnsSetting, JsonSerializer.Serialize(value)); Refresh(); });
        }
    }

    /// <summary>Reads the columns and the kept values again (after any change in the project).</summary>
    private void RefreshColumns()
    {
        _columns = null;
        _elementParams = (Db?.GetElementParams() ?? new()).GroupBy(p => p.Guid)
            .ToDictionary(g => g.Key, g => g.ToDictionary(p => p.Name, p => p.Value ?? "", StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The value of an element in a column; what comes from the model was kept in the project.</summary>
    public string ColumnText(OrderElement e, string column)
    {
        if (column == ViewModels.ElementColumns.Name) return e.Name ?? e.Guid;
        if (column == ViewModels.ElementColumns.Level) return e.Level ?? "";
        if (column == ViewModels.ElementColumns.Room) return e.Room ?? "";
        if (column == ViewModels.ElementColumns.Done) return Look.Date(e.DoneAt);
        if (_elementParams.TryGetValue(e.Guid, out var values) && values.TryGetValue(column, out var v)) return v;
        return string.Equals(column, FmCodeParameter, StringComparison.OrdinalIgnoreCase) ? e.FmCode ?? "" : "";
    }

    internal bool HasElementParam(string guid, string name) => _elementParams.TryGetValue(guid, out var v) && v.ContainsKey(name);

    /// <summary>Keeps values from the model that are new or different. Returns true when there were any.</summary>
    public bool KeepElementParams(IEnumerable<(string Guid, string Name, string Value)> values)
    {
        var changed = values.Where(v => !_elementParams.TryGetValue(v.Guid, out var now) || !now.TryGetValue(v.Name, out var old) || old != v.Value).ToList();
        if (changed.Count == 0 || Db is null) return false;
        Db.SetElementParams(changed.Select(v => (v.Guid, v.Name, (string?)v.Value)));
        NotifyChanged();
        return true;
    }

    /// <summary>The names of the parameters that some elements have in the loaded model (set by the model view).</summary>
    public Func<IReadOnlyCollection<string>, Task<IReadOnlyList<string>>>? ParametersOf { get; set; }

    /// <summary>Exports the elements of the orders to CSV: a row for each element, with the chosen columns.</summary>
    public void ExportElementsCsv(string path)
    {
        var columns = ElementColumns.Where(c => c is not (ViewModels.ElementColumns.Level or ViewModels.ElementColumns.Room or ViewModels.ElementColumns.Done)).ToList();
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(";", new[] { "Number", "Title", "Status", "Level", "Room" }.Concat(columns).Concat(new[] { "Done", "GlobalId" }).Select(CsvText)));
        foreach (var o in _orders.OrderBy(o => o.Number))
            foreach (var e in Views.ElementItem.Sorted(o.Elements))
                sb.AppendLine(string.Join(";", new object?[] { o.Number, o.Title, Labels.Of(o.Status), e.Level, e.Room }
                    .Concat(columns.Select(c => (object?)ColumnText(e, c))).Concat(new object?[] { e.DoneAt, e.Guid }).Select(CsvText)));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string CsvText(object? v)
    {
        var s = v switch
        {
            null => "",
            DateTime d => d.ToString("d"),
            _ => v.ToString() ?? "",
        };
        return s.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}
