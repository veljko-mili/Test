using Xbim.Common;
using Xbim.Common.Configuration;
using Xbim.Ifc;
using Xbim.Ifc4.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace Fm.Ifc;

/// <summary>Basic data of a model element.</summary>
public sealed class ElementInfo
{
    public required int Label { get; init; }
    public required string GlobalId { get; init; }
    public required string Name { get; init; }
    public required string IfcType { get; init; }
    public required string Category { get; init; }
    public string? Storey { get; set; }
    public string? Tag { get; init; }

    // Rooms (see RoomTexts)
    public bool IsRoom => IfcType == "IFCSPACE";
    /// <summary>The number of a room, e.g. "L.S.01"; null when the file has none.</summary>
    public string? RoomNumber { get; init; }
    /// <summary>The name of a room in the file; null when the file has none (or only a general word such as "Rooms").</summary>
    public string? RoomName { get; init; }
    /// <summary>The name given to a room in the project; it goes before the one in the file.</summary>
    public string? GivenName { get; set; }
    /// <summary>The name of a room, or else its number.</summary>
    public string RoomTitle => GivenName ?? RoomName ?? RoomNumber ?? (string.IsNullOrWhiteSpace(Name) ? "Room" : Name);
    /// <summary>"Kitchen 101"</summary>
    public string RoomLabel => RoomNumber is { } n && n != RoomTitle ? $"{RoomTitle} {n}" : RoomTitle;

    public string DisplayName => IsRoom ? RoomLabel : string.IsNullOrWhiteSpace(Name) ? IfcType : Name;
    public string LongName => $"{DisplayName} ({Category})";
}

public sealed class CategoryNode
{
    public required string Name { get; init; }
    public List<ElementInfo> Elements { get; } = new();
}

public sealed class StoreyNode
{
    public required string Name { get; init; }
    public double Elevation { get; init; }
    public List<CategoryNode> Categories { get; } = new();
    public int Count => Categories.Sum(c => c.Elements.Count);
}

public sealed record PropertyValue(string Name, string Value);
public sealed record PropertyGroup(string Name, IReadOnlyList<PropertyValue> Properties);

/// <summary>
/// A loaded IFC model: the element tree (level → category → element) and properties.
/// Works on every platform; the 3D geometry is made by <see cref="GeometryBuilder"/>.
/// </summary>
public sealed class IfcModel : IDisposable
{
    /// <summary>Tree group for elements that are not on any level.</summary>
    public const string NoLevel = "No level";
    /// <summary>Added to the name of property sets that come from the element's type.</summary>
    public const string TypeSuffix = " (type)";

    private static readonly object InitLock = new();
    private static bool _initialized;

    public IfcStore Store { get; }
    public string FilePath { get; }
    public IReadOnlyList<StoreyNode> Tree { get; }
    public IReadOnlyDictionary<int, ElementInfo> Elements { get; }
    public IReadOnlyDictionary<string, ElementInfo> ByGlobalId { get; }
    /// <summary>
    /// Added to every entity label of this file, so the elements of several models loaded together have different
    /// labels (see <see cref="ModelSet"/>). Element labels are offset; labels of shapes (representation items) are not.
    /// </summary>
    public int LabelOffset { get; }

    private IfcModel(IfcStore store, string path, List<StoreyNode> tree, Dictionary<int, ElementInfo> elements, int labelOffset)
    {
        Store = store;
        LabelOffset = labelOffset;
        FilePath = path;
        Tree = tree;
        Elements = elements;
        ByGlobalId = elements.Values
            .Where(e => !string.IsNullOrEmpty(e.GlobalId))
            .GroupBy(e => e.GlobalId)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
    }

    /// <summary>Configures xBIM once per process (in-memory model + geometry).</summary>
    public static void EnsureInitialized()
    {
        lock (InitLock)
        {
            if (_initialized) return;
            if (!XbimServices.Current.IsConfigured)
                XbimServices.Current.ConfigureServices(s => s.AddXbimToolkit(c =>
                {
                    c.AddMemoryModel();
                    // The geometry engine is a native Windows library; reading the tree and properties works everywhere.
                    if (OperatingSystem.IsWindows()) c.AddGeometryServices();
                }));
            _initialized = true;
        }
    }

    public static IfcModel Open(string path, Action<int>? progress = null, int labelOffset = 0)
    {
        EnsureInitialized();
        var store = IfcStore.Open(path, null, -1, (p, _) => progress?.Invoke(p));
        try
        {
            if (store.Instances.Count == 0)
                throw new InvalidDataException("The file is not an IFC model that can be read (no data in it).");
            if (labelOffset != 0 && store.Instances.Count >= ModelSet.MaxLabel)
                throw new InvalidOperationException("The model is too large to be loaded together with other models.");
            var (tree, elements) = BuildTree(store, labelOffset);
            return new IfcModel(store, Path.GetFullPath(path), tree, elements, labelOffset);
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }

    /// <summary>Element by entity label; elements outside the tree are created on demand.</summary>
    public ElementInfo? Find(int label)
    {
        if (Elements.TryGetValue(label, out var e)) return e;
        return Entity(label) is IIfcProduct p ? Info(p, LabelOffset, null, null) : null;
    }

    /// <summary>The entity of an (offset) element label, or null when the label is not of this file.</summary>
    private IPersistEntity? Entity(int label)
    {
        int local = label - LabelOffset;
        return local > 0 && local < ModelSet.MaxLabel ? Store.Instances[local] : null;
    }

    // ---------- Tree ----------
    private static readonly HashSet<string> SkipTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "IFCOPENINGELEMENT", "IFCANNOTATION", "IFCGRID", "IFCVIRTUALELEMENT",
    };

    private static ElementInfo Info(IIfcProduct p, int offset, Dictionary<int, string>? flowTypes, Dictionary<int, (string? Number, string? Name)>? rooms) => new()
    {
        Label = offset + p.EntityLabel,
        GlobalId = p.GlobalId.ToString() ?? "",
        Name = p.Name?.ToString() ?? "",
        IfcType = p.ExpressType.ExpressNameUpper,
        Category = Categories.Of(p.ExpressType.ExpressNameUpper, flowTypes is null ? TypeOf(p) : flowTypes.GetValueOrDefault(p.EntityLabel)),
        Tag = (p as IIfcElement)?.Tag?.ToString(),
        RoomNumber = rooms?.GetValueOrDefault(p.EntityLabel).Number,
        RoomName = rooms?.GetValueOrDefault(p.EntityLabel).Name,
    };

    /// <summary>
    /// IFC2x3 has one type for pipes, ducts and cable trays (IfcFlowSegment); only their type object tells them apart.
    /// The type names of those elements by label, read once (asking each element for its type is slow in a large file).
    /// </summary>
    private static Dictionary<int, string> FlowTypes(IfcStore store)
    {
        var map = new Dictionary<int, string>();
        foreach (var r in store.Instances.OfType<IIfcRelDefinesByType>())
        {
            if (r.RelatingType is not { } type) continue;
            var name = type.ExpressType.ExpressNameUpper;
            foreach (var o in r.RelatedObjects)
                if (Categories.IsGenericFlow(o.ExpressType.ExpressNameUpper)) map[o.EntityLabel] = name;
        }
        return map;
    }

    /// <summary>
    /// Numbers and names of the rooms. Revit writes the number in Name and the name in LongName. Other exporters write a
    /// general word there ("Rooms") and keep the number, and perhaps the name, in the properties.
    /// </summary>
    private static Dictionary<int, (string? Number, string? Name)> RoomTexts(IfcStore store)
    {
        static string? Text(object? v) => v?.ToString()?.Trim() is { Length: > 0 } t && !IsGeneralRoomWord(t) ? t : null;
        var result = new Dictionary<int, (string? Number, string? Name)>();
        var unclear = new HashSet<int>();
        foreach (var s in store.Instances.OfType<IIfcSpace>())
        {
            string? name = Text(s.Name), longName = Text(s.LongName);
            result[s.EntityLabel] = longName is null ? (null, name) : name == longName ? (null, name) : (name, longName);
            if (longName is null || name is null) unclear.Add(s.EntityLabel);
        }
        if (unclear.Count == 0) return result;

        // Read once for all rooms (asking each room for its properties is slow in a large file)
        var found = new Dictionary<int, (string? Number, string? Name)>();
        foreach (var r in store.Instances.OfType<IIfcRelDefinesByProperties>())
        {
            if (r.RelatingPropertyDefinition is not IIfcPropertySet set) continue;
            var rooms = r.RelatedObjects.Where(o => unclear.Contains(o.EntityLabel)).ToList();
            if (rooms.Count == 0) continue;
            string? number = null, name = null;
            foreach (var p in set.HasProperties.OfType<IIfcPropertySingleValue>())
                switch (p.Name.ToString().ToUpperInvariant())
                {
                    case "NUMBER" or "ROOM NUMBER": number ??= Text(p.NominalValue?.Value); break;
                    case "NAME" or "ROOM NAME": name ??= Text(p.NominalValue?.Value); break;
                }
            if (number is null && name is null) continue;
            foreach (var o in rooms)
            {
                var (n, m) = found.GetValueOrDefault(o.EntityLabel);
                found[o.EntityLabel] = (n ?? number, m ?? name);
            }
        }
        foreach (var (label, (number, name)) in found)
        {
            var (n, m) = result[label];
            if (m == number) m = null; // only the number was written, in Name
            result[label] = (n ?? number, m ?? name);
        }
        return result;
    }

    /// <summary>What programs write when a room has no name of its own.</summary>
    private static bool IsGeneralRoomWord(string t) => t.ToUpperInvariant() is "ROOM" or "ROOMS" or "SPACE" or "SPACES" or "RAUM" or "RÄUME"
        or "PROSTORIJA" or "PROSTORIJE" or "SOBA" or "SOBE" or "<UNNAMED>" or "UNNAMED";

    private static string? TypeOf(IIfcProduct p) => Categories.IsGenericFlow(p.ExpressType.ExpressNameUpper)
        ? p.IsTypedBy.Select(r => r.RelatingType).FirstOrDefault()?.ExpressType.ExpressNameUpper : null;

    private static (List<StoreyNode>, Dictionary<int, ElementInfo>) BuildTree(IfcStore store, int offset)
    {
        var flowTypes = FlowTypes(store);
        var rooms = RoomTexts(store);
        var elements = new Dictionary<int, ElementInfo>();
        var placed = new HashSet<int>();
        var storeys = new List<(string Name, double Elevation, List<ElementInfo> Items)>();

        foreach (var s in store.Instances.OfType<IIfcBuildingStorey>())
        {
            var items = new List<ElementInfo>();
            CollectContained(s, items, placed, elements, offset, flowTypes, rooms);
            var name = s.Name?.ToString();
            if (string.IsNullOrWhiteSpace(name)) name = s.LongName?.ToString();
            if (string.IsNullOrWhiteSpace(name)) name = $"Level #{s.EntityLabel}";
            foreach (var e in items) e.Storey = name;
            storeys.Add((name, s.Elevation ?? 0, items));
        }

        // Elements without a level (e.g. the site, or a model without a spatial structure)
        var rest = new List<ElementInfo>();
        foreach (var p in store.Instances.OfType<IIfcProduct>())
        {
            if (placed.Contains(p.EntityLabel) || p is IIfcSpatialStructureElement and not IIfcSpace and not IIfcSite) continue;
            if (p.Representation is null || SkipTypes.Contains(p.ExpressType.ExpressNameUpper)) continue;
            var info = Info(p, offset, flowTypes, rooms);
            elements[info.Label] = info;
            rest.Add(info);
        }

        var tree = storeys
            .OrderBy(s => s.Elevation)
            .Select(s => MakeNode(s.Name, s.Elevation, s.Items))
            .Where(n => n.Count > 0)
            .ToList();
        if (rest.Count > 0) tree.Add(MakeNode(NoLevel, double.MaxValue, rest));
        return (tree, elements);
    }

    private static void CollectContained(IIfcSpatialElement spatial, List<ElementInfo> items, HashSet<int> placed, Dictionary<int, ElementInfo> elements, int offset,
        Dictionary<int, string> flowTypes, Dictionary<int, (string? Number, string? Name)> rooms)
    {
        void Add(IIfcProduct p)
        {
            if (SkipTypes.Contains(p.ExpressType.ExpressNameUpper) || !placed.Add(p.EntityLabel)) return;
            var info = Info(p, offset, flowTypes, rooms);
            elements[info.Label] = info;
            items.Add(info);
            // Parts of assemblies (e.g. curtain walls, stairs)
            foreach (var part in p.IsDecomposedBy.SelectMany(r => r.RelatedObjects).OfType<IIfcProduct>()) Add(part);
        }

        foreach (var p in spatial.ContainsElements.SelectMany(r => r.RelatedElements)) Add(p);

        // Rooms and the elements in them
        foreach (var child in spatial.IsDecomposedBy.SelectMany(r => r.RelatedObjects).OfType<IIfcSpatialElement>())
        {
            if (child is IIfcSpace space) Add(space);
            CollectContained(child, items, placed, elements, offset, flowTypes, rooms);
        }
    }

    private static StoreyNode MakeNode(string name, double elevation, List<ElementInfo> items)
    {
        var node = new StoreyNode { Name = name, Elevation = elevation };
        foreach (var g in items.GroupBy(e => e.Category).OrderBy(g => g.Key, StringComparer.CurrentCulture))
        {
            var cat = new CategoryNode { Name = g.Key };
            cat.Elements.AddRange(g.OrderBy(e => e.DisplayName, NaturalComparer.Instance));
            node.Categories.Add(cat);
        }
        return node;
    }

    // ---------- Types ----------
    /// <summary>
    /// The Revit type ("Family and Type") of an element: its IFC type object, or else its ObjectType text
    /// (Revit writes "Family:Type" there). Null when the element has neither.
    /// </summary>
    public (string Key, string Name)? RevitType(int label)
    {
        if (Entity(label) is not IIfcObject obj) return null;
        var type = obj.IsTypedBy.Select(r => r.RelatingType).FirstOrDefault();
        if (type is not null)
        {
            var name = type.Name?.ToString();
            if (string.IsNullOrWhiteSpace(name)) name = obj.ObjectType?.ToString();
            return ($"type#{LabelOffset + type.EntityLabel}", string.IsNullOrWhiteSpace(name) ? type.ExpressType.Name : name!);
        }
        var objectType = obj.ObjectType?.ToString();
        if (string.IsNullOrWhiteSpace(objectType)) return null;
        return ($"{LabelOffset}|{obj.ExpressType.ExpressNameUpper}|{objectType}", objectType!);
    }

    /// <summary>Elements of the same Revit type as any of the given ones.</summary>
    public List<int> SameType(IEnumerable<int> labels)
    {
        var keys = labels.Select(RevitType).OfType<(string Key, string Name)>().Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        if (keys.Count == 0) return new();
        return Elements.Keys.Where(l => RevitType(l) is { } t && keys.Contains(t.Key)).ToList();
    }

    // ---------- Properties ----------
    public IReadOnlyList<PropertyGroup> GetProperties(int label)
    {
        var groups = new List<PropertyGroup>();
        if (Entity(label) is not IIfcObject obj) return groups;

        foreach (var def in obj.IsDefinedBy.Select(r => r.RelatingPropertyDefinition))
        {
            if (def is IIfcPropertySetDefinition set) AddSet(groups, set, null);
        }

        foreach (var type in obj.IsTypedBy.Select(r => r.RelatingType))
        {
            foreach (var set in type.HasPropertySets) AddSet(groups, set, TypeSuffix);
        }
        return groups;
    }

    private static void AddSet(List<PropertyGroup> groups, IIfcPropertySetDefinition set, string? suffix)
    {
        var props = new List<PropertyValue>();
        switch (set)
        {
            case IIfcPropertySet ps:
                foreach (var p in ps.HasProperties)
                {
                    var v = ValueOf(p);
                    if (!string.IsNullOrEmpty(v)) props.Add(new PropertyValue(p.Name.ToString(), v));
                }
                break;
            case IIfcElementQuantity qs:
                foreach (var q in qs.Quantities)
                {
                    var v = ValueOf(q);
                    if (!string.IsNullOrEmpty(v)) props.Add(new PropertyValue(q.Name.ToString(), v));
                }
                break;
        }
        if (props.Count > 0) groups.Add(new PropertyGroup((set.Name?.ToString() ?? "Properties") + suffix, props));
    }

    private static string ValueOf(IIfcProperty p) => p switch
    {
        IIfcPropertySingleValue sv => Format(sv.NominalValue?.Value),
        IIfcPropertyEnumeratedValue ev => string.Join(", ", ev.EnumerationValues.Select(v => Format(v.Value))),
        IIfcPropertyListValue lv => string.Join(", ", lv.ListValues.Select(v => Format(v.Value))),
        IIfcPropertyBoundedValue bv => $"{Format(bv.LowerBoundValue?.Value)} – {Format(bv.UpperBoundValue?.Value)}",
        _ => "",
    };

    private static string ValueOf(IIfcPhysicalQuantity q) => q switch
    {
        IIfcQuantityLength l => Format(l.LengthValue.Value),
        IIfcQuantityArea a => Format(a.AreaValue.Value),
        IIfcQuantityVolume v => Format(v.VolumeValue.Value),
        IIfcQuantityCount c => Format(c.CountValue.Value),
        IIfcQuantityWeight w => Format(w.WeightValue.Value),
        IIfcQuantityTime t => Format(t.TimeValue.Value),
        _ => "",
    };

    private static string Format(object? v) => v switch
    {
        null => "",
        bool b => b ? "Yes" : "No",
        double d => Math.Round(d, 3).ToString(System.Globalization.CultureInfo.CurrentCulture),
        float f => Math.Round(f, 3).ToString(System.Globalization.CultureInfo.CurrentCulture),
        _ => v.ToString() switch { "T" or ".T." => "Yes", "F" or ".F." => "No", var s => s ?? "" },
    };

    /// <summary>
    /// The elements whose 3D shape uses a representation item, e.g. to name the shapes the geometry engine skipped
    /// (the item can be inside a boolean cut, or in a type's shape used by many elements).
    /// </summary>
    public IReadOnlyList<ElementInfo> ElementsUsingShape(int itemLabel)
    {
        if (Store.Instances[itemLabel] is not IIfcRepresentationItem) return Array.Empty<ElementInfo>();
        var items = new HashSet<int> { itemLabel };
        // Boolean results that contain the item (a few levels up)
        for (int depth = 0; depth < 6; depth++)
        {
            var parents = Store.Instances.OfType<IIfcBooleanResult>()
                .Where(b => !items.Contains(b.EntityLabel)
                            && (items.Contains((b.FirstOperand as IPersistEntity)?.EntityLabel ?? -1)
                                || items.Contains((b.SecondOperand as IPersistEntity)?.EntityLabel ?? -1)))
                .Select(b => b.EntityLabel).ToList();
            if (parents.Count == 0) break;
            items.UnionWith(parents);
        }

        var products = new HashSet<int>();
        var reps = Store.Instances.OfType<IIfcRepresentation>().Where(r => r.Items.Any(i => items.Contains(i.EntityLabel))).ToList();
        for (int depth = 0; depth < 3 && reps.Count > 0; depth++)
        {
            var next = new List<IIfcRepresentation>();
            foreach (var rep in reps)
            {
                foreach (var pr in rep.OfProductRepresentation.OfType<IIfcProductDefinitionShape>())
                    foreach (var p in pr.ShapeOfProduct) products.Add(p.EntityLabel);
                // A type's shape: used through mapped items in other representations
                foreach (var map in rep.RepresentationMap)
                    foreach (var use in map.MapUsage)
                        next.AddRange(Store.Instances.OfType<IIfcRepresentation>().Where(r => r.Items.Any(i => i.EntityLabel == use.EntityLabel)));
            }
            reps = next;
        }
        return products.Select(p => Find(LabelOffset + p)).OfType<ElementInfo>().OrderBy(e => e.DisplayName, NaturalComparer.Instance).ToList();
    }

    public void Dispose() => Store.Dispose();
}

/// <summary>Comparison that puts "Wall 2" before "Wall 10".</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? a, string? b)
    {
        if (a is null || b is null) return string.Compare(a, b, StringComparison.CurrentCulture);
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                var na = a[si..i].TrimStart('0'); var nb = b[sj..j].TrimStart('0');
                if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                var c = string.CompareOrdinal(na, nb);
                if (c != 0) return c;
            }
            else
            {
                var c = string.Compare(a[i].ToString(), b[j].ToString(), StringComparison.CurrentCultureIgnoreCase);
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}
