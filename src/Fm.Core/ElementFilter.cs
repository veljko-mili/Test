using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fm.Core;

public enum FilterOperator
{
    Equals, NotEquals, Contains, NotContains, StartsWith, GreaterThan, LessThan, HasValue, HasNoValue,
}

/// <summary>One condition: "parameter operator value", e.g. "Fire Rating equals EI 60".</summary>
public sealed class FilterCondition
{
    public string Parameter { get; set; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FilterOperator Operator { get; set; } = FilterOperator.Equals;
    public string Value { get; set; } = "";

    public static string Text(FilterOperator op) => op switch
    {
        FilterOperator.Equals => "equals",
        FilterOperator.NotEquals => "does not equal",
        FilterOperator.Contains => "contains",
        FilterOperator.NotContains => "does not contain",
        FilterOperator.StartsWith => "starts with",
        FilterOperator.GreaterThan => "greater than",
        FilterOperator.LessThan => "less than",
        FilterOperator.HasValue => "has a value",
        _ => "has no value",
    };

    public static bool NeedsValue(FilterOperator op) => op is not (FilterOperator.HasValue or FilterOperator.HasNoValue);

    public bool Matches(string? actual)
    {
        var a = actual?.Trim() ?? "";
        var v = Value.Trim();
        const StringComparison ic = StringComparison.CurrentCultureIgnoreCase;
        return Operator switch
        {
            FilterOperator.Equals => string.Equals(a, v, ic),
            FilterOperator.NotEquals => !string.Equals(a, v, ic),
            FilterOperator.Contains => a.Contains(v, ic),
            FilterOperator.NotContains => !a.Contains(v, ic),
            FilterOperator.StartsWith => a.StartsWith(v, ic),
            FilterOperator.GreaterThan => Number(a) is { } x && Number(v) is { } y && x > y,
            FilterOperator.LessThan => Number(a) is { } x && Number(v) is { } y && x < y,
            FilterOperator.HasValue => a.Length > 0,
            _ => a.Length == 0,
        };
    }

    /// <summary>Reads the number at the start of a value like "2.40 m", "1,5" or "60 min".</summary>
    public static double? Number(string s)
    {
        s = s.Trim();
        int end = 0;
        while (end < s.Length && (char.IsDigit(s[end]) || s[end] is '.' or ',' or '-' or '+' || (end > 0 && s[end] is 'e' or 'E'))) end++;
        var n = s[..end];
        if (n.Length == 0) return null;
        // Treat a single comma as a decimal separator ("1,5"); otherwise use invariant formatting.
        if (n.Count(c => c == ',') == 1 && !n.Contains('.')) n = n.Replace(',', '.');
        else n = n.Replace(",", "");
        return double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    public override string ToString() =>
        NeedsValue(Operator) ? $"{Parameter} {Text(Operator)} \"{Value}\"" : $"{Parameter} {Text(Operator)}";
}

/// <summary>A named set of conditions for selecting model elements by their (Revit) parameters.</summary>
public sealed class ElementFilter
{
    public string Name { get; set; } = "";
    /// <summary>True: all conditions must match (AND). False: any condition (OR).</summary>
    public bool MatchAll { get; set; } = true;
    public List<FilterCondition> Conditions { get; set; } = new();

    public bool IsEmpty => Conditions.All(c => string.IsNullOrWhiteSpace(c.Parameter));

    /// <param name="valueOf">Returns the element's value of a parameter, or null if it does not have it.</param>
    public bool Matches(Func<string, string?> valueOf)
    {
        var active = Conditions.Where(c => !string.IsNullOrWhiteSpace(c.Parameter)).ToList();
        if (active.Count == 0) return false;
        return MatchAll
            ? active.All(c => c.Matches(valueOf(c.Parameter)))
            : active.Any(c => c.Matches(valueOf(c.Parameter)));
    }

    public ElementFilter Clone() => new()
    {
        Name = Name,
        MatchAll = MatchAll,
        Conditions = Conditions.Select(c => new FilterCondition { Parameter = c.Parameter, Operator = c.Operator, Value = c.Value }).ToList(),
    };

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static string Serialize(IEnumerable<ElementFilter> filters) => JsonSerializer.Serialize(filters.ToList(), Json);

    public static List<ElementFilter> Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<List<ElementFilter>>(json, Json) ?? new(); }
        catch (JsonException) { return new(); }
    }
}

/// <summary>Project setting keys shared by the app.</summary>
public static class SettingKeys
{
    public const string ModelPath = "model_path";
    public const string SavedFilters = "saved_filters";
    /// <summary>Parameter used as the FM code (e.g. "Mark") to find elements again after re-export.</summary>
    public const string FmCodeParameter = "fm_code_parameter";
    public const string DefaultFmCodeParameter = "Mark";
    /// <summary>Height of the plan view's cut above the level, in metres (default 1).</summary>
    public const string PlanCutHeight = "plan_cut_height";
    /// <summary>The project's main currency (ISO code, default EUR).</summary>
    public const string MainCurrency = "currency";
    /// <summary>The second currency; not set when the project uses only one.</summary>
    public const string SecondCurrency = "currency_second";
}
