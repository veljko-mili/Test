namespace Fm.Ifc;

/// <summary>
/// Several IFC models shown together (e.g. architecture, structure and building services).
/// Each model's element labels are offset by its position (<see cref="OffsetOf"/>), so a label tells
/// which model an element is in. Levels with the same name are merged into one level of the tree.
/// </summary>
public sealed class ModelSet : IDisposable
{
    /// <summary>Labels of a file must stay below 2^26; the model's position is in the bits above.</summary>
    public const int LabelShift = 26;
    public const int MaxLabel = 1 << LabelShift;
    /// <summary>At most 31 models fit in a positive label.</summary>
    public const int MaxModels = 31;

    public static int OffsetOf(int index) => index << LabelShift;
    public static int IndexOf(int label) => label >> LabelShift;

    public IReadOnlyList<IfcModel> Models { get; }
    /// <summary>Levels of all models (merged by name), ordered by elevation.</summary>
    public IReadOnlyList<StoreyNode> Tree { get; }
    public IReadOnlyDictionary<int, ElementInfo> Elements { get; }
    public IReadOnlyDictionary<string, ElementInfo> ByGlobalId { get; }

    public ModelSet(IReadOnlyList<IfcModel> models)
    {
        if (models.Count > MaxModels) throw new ArgumentException($"At most {MaxModels} models can be shown together.");
        for (int i = 0; i < models.Count; i++)
            if (models[i].LabelOffset != OffsetOf(i)) throw new ArgumentException("Each model must be opened with the label offset of its position.");
        Models = models;
        if (models.Count == 1)
        {
            Tree = models[0].Tree;
            Elements = models[0].Elements;
            ByGlobalId = models[0].ByGlobalId;
            return;
        }

        var elements = new Dictionary<int, ElementInfo>(models.Sum(m => m.Elements.Count));
        var byGuid = new Dictionary<string, ElementInfo>(StringComparer.Ordinal);
        foreach (var m in models)
        {
            foreach (var (label, el) in m.Elements) elements[label] = el;
            foreach (var (guid, el) in m.ByGlobalId) byGuid.TryAdd(guid, el);
        }
        Elements = elements;
        ByGlobalId = byGuid;
        Tree = MergeLevels(models.Select(m => m.Tree));
    }

    /// <summary>The model an element label belongs to.</summary>
    public IfcModel? ModelOf(int label)
    {
        int i = IndexOf(label);
        return i >= 0 && i < Models.Count ? Models[i] : null;
    }

    public ElementInfo? Find(int label) => Elements.TryGetValue(label, out var e) ? e : ModelOf(label)?.Find(label);

    public (string Key, string Name)? RevitType(int label) => ModelOf(label)?.RevitType(label);

    /// <summary>Elements of the same Revit type as any of the given ones (in the same model).</summary>
    public List<int> SameType(IEnumerable<int> labels) =>
        labels.GroupBy(IndexOf).SelectMany(g => ModelOf(g.First())?.SameType(g) ?? new List<int>()).Distinct().ToList();

    public IReadOnlyList<PropertyGroup> GetProperties(int label) =>
        ModelOf(label)?.GetProperties(label) ?? Array.Empty<PropertyGroup>();

    /// <summary>Elevation of a level in metres (from the first model that has it), or null.</summary>
    public double? LevelElevation(string level)
    {
        foreach (var m in Models)
            if (m.Tree.FirstOrDefault(s => s.Name == level) is { } node && node.Name != IfcModel.NoLevel)
                return node.Elevation / m.Store.ModelFactors.OneMeter;
        return null;
    }

    /// <summary>Merges the levels of several models: same name = same level (the lowest elevation is kept).</summary>
    public static List<StoreyNode> MergeLevels(IEnumerable<IReadOnlyList<StoreyNode>> trees)
    {
        var byName = new Dictionary<string, (double Elevation, Dictionary<string, List<ElementInfo>> Categories)>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var tree in trees)
            foreach (var s in tree)
            {
                if (!byName.TryGetValue(s.Name, out var level))
                {
                    level = (s.Elevation, new Dictionary<string, List<ElementInfo>>(StringComparer.Ordinal));
                    order.Add(s.Name);
                }
                else level.Elevation = Math.Min(level.Elevation, s.Elevation);
                foreach (var c in s.Categories)
                {
                    if (!level.Categories.TryGetValue(c.Name, out var list)) level.Categories[c.Name] = list = new();
                    list.AddRange(c.Elements);
                }
                byName[s.Name] = level;
            }

        return order
            .Select(name => (Name: name, Level: byName[name]))
            .OrderBy(l => l.Name == IfcModel.NoLevel ? double.MaxValue : l.Level.Elevation)
            .Select(l =>
            {
                var node = new StoreyNode { Name = l.Name, Elevation = l.Level.Elevation };
                foreach (var (cat, items) in l.Level.Categories.OrderBy(c => c.Key, StringComparer.CurrentCulture))
                {
                    var c = new CategoryNode { Name = cat };
                    c.Elements.AddRange(items.OrderBy(e => e.DisplayName, NaturalComparer.Instance));
                    node.Categories.Add(c);
                }
                return node;
            })
            .ToList();
    }

    public void Dispose()
    {
        foreach (var m in Models) m.Dispose();
    }
}
