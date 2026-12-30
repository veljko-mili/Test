using Fm.Core;

namespace Fm.Ifc;

/// <summary>
/// All parameter values of all elements in the model, for selecting elements by parameters
/// (like a Revit filter). Property names from instance and type property sets are merged;
/// an instance value wins over a type value with the same name.
/// </summary>
public sealed class ParameterIndex
{
    public const string NameParam = "Name";
    public const string CategoryParam = "Category";
    public const string LevelParam = "Level";
    public const string IfcTypeParam = "IFC type";
    public const string TagParam = "Tag (Revit element ID)";
    public const string GlobalIdParam = "GlobalId";

    private static readonly string[] BuiltIn = { NameParam, CategoryParam, LevelParam, IfcTypeParam, TagParam, GlobalIdParam };

    private readonly Dictionary<int, Dictionary<string, string>> _values;

    private ParameterIndex(Dictionary<int, Dictionary<string, string>> values, List<string> parameters)
    {
        _values = values;
        Parameters = parameters;
    }

    /// <summary>Parameter names: the built-in ones first, then the model's parameters alphabetically.</summary>
    public IReadOnlyList<string> Parameters { get; }
    public int ElementCount => _values.Count;
    public IEnumerable<int> Labels => _values.Keys;

    public static ParameterIndex Build(IfcModel model, CancellationToken ct = default) =>
        Build(model.Elements.Values, model.GetProperties, model.Elements.Count, ct);

    /// <summary>The parameters of all models shown together.</summary>
    public static ParameterIndex Build(ModelSet models, CancellationToken ct = default) =>
        Build(models.Elements.Values, models.GetProperties, models.Elements.Count, ct);

    private static ParameterIndex Build(IEnumerable<ElementInfo> elements, Func<int, IReadOnlyList<PropertyGroup>> properties, int count, CancellationToken ct)
    {
        var values = new Dictionary<int, Dictionary<string, string>>(count);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var el in elements)
        {
            ct.ThrowIfCancellationRequested();
            values[el.Label] = Read(el, properties, names);
        }

        var builtIn = new HashSet<string>(BuiltIn, StringComparer.OrdinalIgnoreCase);
        var parameters = BuiltIn.Concat(names.Where(n => !builtIn.Contains(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase))
            .ToList();
        return new ParameterIndex(values, parameters);
    }

    /// <summary>All parameter values of one element, without an index of the whole model.</summary>
    public static IReadOnlyDictionary<string, string> Read(ModelSet models, ElementInfo el) => Read(el, models.GetProperties, null);

    private static Dictionary<string, string> Read(ElementInfo el, Func<int, IReadOnlyList<PropertyGroup>> properties, HashSet<string>? names)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [NameParam] = el.DisplayName,
            [CategoryParam] = el.Category,
            [LevelParam] = el.Storey ?? IfcModel.NoLevel,
            [IfcTypeParam] = el.IfcType,
            [GlobalIdParam] = el.GlobalId,
        };
        if (!string.IsNullOrEmpty(el.Tag)) map[TagParam] = el.Tag;

        IReadOnlyList<PropertyGroup> groups;
        try { groups = properties(el.Label); }
        catch (Exception) { groups = Array.Empty<PropertyGroup>(); }
        // Instance sets come first in GetProperties, so TryAdd keeps the instance value.
        foreach (var g in groups)
            foreach (var p in g.Properties)
                if (map.TryAdd(p.Name, p.Value)) names?.Add(p.Name);
        return map;
    }

    /// <summary>All parameter values of an element (empty if unknown).</summary>
    public IReadOnlyDictionary<string, string> ValuesFor(int label) =>
        _values.TryGetValue(label, out var map) ? map : new Dictionary<string, string>();

    public string? ValueOf(int label, string parameter) =>
        _values.TryGetValue(label, out var map) && map.TryGetValue(parameter, out var v) ? v : null;

    /// <summary>The distinct values of a parameter in the model (for the value drop-down).</summary>
    public IReadOnlyList<string> ValuesOf(string parameter, int max = 1000) => _values.Values
        .Select(m => m.TryGetValue(parameter, out var v) ? v : null)
        .Where(v => !string.IsNullOrEmpty(v))
        .Select(v => v!)
        .Distinct(StringComparer.CurrentCultureIgnoreCase)
        .OrderBy(v => v, NaturalComparer.Instance)
        .Take(max)
        .ToList();

    /// <summary>Labels of the elements that match the filter.</summary>
    public List<int> Select(ElementFilter filter) => _values.Keys
        .Where(label => filter.Matches(p => ValueOf(label, p)))
        .ToList();
}
