namespace Fm.Ifc;

/// <summary>An element whose parameters differ between two versions of a model.</summary>
public sealed record ElementChange(ElementInfo Element, IReadOnlyList<ParameterChange> Parameters)
{
    public string Summary => string.Join(", ", Parameters.Take(4).Select(p => p.Name)) + (Parameters.Count > 4 ? $" +{Parameters.Count - 4}" : "");
}

public sealed record ParameterChange(string Name, string? Old, string? New);

/// <summary>What changed between two versions of a model (elements are matched by GlobalId).</summary>
public sealed class ModelChanges
{
    public List<ElementInfo> Added { get; } = new();
    /// <summary>Elements of the old version that are not in the new one.</summary>
    public List<ElementInfo> Removed { get; } = new();
    public List<ElementChange> Changed { get; } = new();
    public int Unchanged { get; set; }
    public bool IsEmpty => Added.Count == 0 && Removed.Count == 0 && Changed.Count == 0;

    /// <summary>Compares the parameters of every element (both indexes must be built from their models).</summary>
    public static ModelChanges Compare(IfcModel oldModel, ParameterIndex oldIndex, IfcModel newModel, ParameterIndex newIndex, CancellationToken ct = default)
    {
        var result = new ModelChanges();
        foreach (var (guid, oldEl) in oldModel.ByGlobalId)
        {
            ct.ThrowIfCancellationRequested();
            if (!newModel.ByGlobalId.TryGetValue(guid, out var newEl))
            {
                result.Removed.Add(oldEl);
                continue;
            }
            var a = oldIndex.ValuesFor(oldEl.Label);
            var b = newIndex.ValuesFor(newEl.Label);
            var diffs = new List<ParameterChange>();
            foreach (var name in a.Keys.Union(b.Keys, StringComparer.OrdinalIgnoreCase))
            {
                a.TryGetValue(name, out var va);
                b.TryGetValue(name, out var vb);
                if (!string.Equals(va ?? "", vb ?? "", StringComparison.Ordinal)) diffs.Add(new ParameterChange(name, va, vb));
            }
            if (diffs.Count > 0)
                result.Changed.Add(new ElementChange(newEl, diffs.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList()));
            else result.Unchanged++;
        }
        foreach (var (guid, newEl) in newModel.ByGlobalId)
            if (!oldModel.ByGlobalId.ContainsKey(guid)) result.Added.Add(newEl);
        return result;
    }

    /// <summary>"12 walls, 3 doors" – counts by category.</summary>
    public static string ByCategory(IEnumerable<ElementInfo> elements, int max = 4)
    {
        var groups = elements.GroupBy(e => e.Category).OrderByDescending(g => g.Count()).ToList();
        var text = string.Join(", ", groups.Take(max).Select(g => $"{g.Count()} {g.Key.ToLowerInvariant()}"));
        return groups.Count > max ? text + ", …" : text;
    }
}

/// <summary>Facts about a loaded model shown in the Models panel.</summary>
public sealed record ModelSummary(string Schema, string Application, int Elements, int Levels, bool HasRevitParameters)
{
    private static readonly string[] StandardSetPrefixes = { "Pset_", "Qto_", "BaseQuantities", "Ifc", "Common" };

    public static ModelSummary Of(IfcModel model)
    {
        var header = model.Store.Header;
        var app = header?.FileName?.OriginatingSystem;
        if (string.IsNullOrWhiteSpace(app)) app = header?.FileName?.PreprocessorVersion;
        // Revit exports its own parameter groups ("Constraints", "Dimensions", "Identity Data", …) only when
        // "Export Revit property sets" is on; standard IFC sets start with Pset_ / Qto_.
        bool revit = false;
        foreach (var el in model.Elements.Values.Take(300))
        {
            IReadOnlyList<PropertyGroup> groups;
            try { groups = model.GetProperties(el.Label); }
            catch (Exception) { continue; }
            if (groups.Any(g => !StandardSetPrefixes.Any(p => g.Name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) && g.Properties.Count > 0))
            {
                revit = true;
                break;
            }
        }
        return new ModelSummary(model.Store.SchemaVersion.ToString(), app?.Trim() ?? "", model.Elements.Count, model.Tree.Count, revit);
    }
}
