using Fm.Ifc;

/// <summary>Several models shown together: labels per model, merged levels, properties and types from the right file.</summary>
public class ModelSetTests
{
    [SkippableFact]
    public void Two_models_have_separate_labels_and_share_levels()
    {
        var path = IfcModelTests.SamplePath();
        Skip.If(path is null, "No sample tests/data/AC20-FZK-Haus.ifc");

        using var set = new ModelSet(new[] { IfcModel.Open(path!), IfcModel.Open(path!, labelOffset: ModelSet.OffsetOf(1)) });
        var a = set.Models[0];
        var b = set.Models[1];
        Assert.Equal(a.Elements.Count * 2, set.Elements.Count);
        Assert.Equal(a.Tree.Select(s => s.Name), set.Tree.Select(s => s.Name)); // same level names: merged
        Assert.Equal(set.Elements.Count, set.Tree.Sum(s => s.Count));

        var wallA = a.Elements.Values.First(e => e.IfcType.StartsWith("IFCWALL") && a.RevitType(e.Label) is not null);
        var wallB = b.ByGlobalId[wallA.GlobalId];
        Assert.Equal(wallA.Label + ModelSet.OffsetOf(1), wallB.Label);
        Assert.Equal(1, ModelSet.IndexOf(wallB.Label));
        Assert.Same(b, set.ModelOf(wallB.Label));
        Assert.Same(wallB, set.Find(wallB.Label));
        Assert.Equal(wallA.Storey, wallB.Storey);

        // Properties and types come from the element's own file
        Assert.Equal(set.GetProperties(wallA.Label).Select(g => g.Name), set.GetProperties(wallB.Label).Select(g => g.Name));
        Assert.Equal(set.RevitType(wallA.Label)!.Value.Name, set.RevitType(wallB.Label)!.Value.Name);
        Assert.NotEqual(set.RevitType(wallA.Label)!.Value.Key, set.RevitType(wallB.Label)!.Value.Key);
        var similar = set.SameType(new[] { wallB.Label });
        Assert.Contains(wallB.Label, similar);
        Assert.All(similar, l => Assert.Equal(1, ModelSet.IndexOf(l)));
        Assert.Equal(a.SameType(new[] { wallA.Label }).Count, similar.Count);

        Assert.Equal(set.LevelElevation(wallA.Storey!), set.LevelElevation(wallB.Storey!));
        var index = ParameterIndex.Build(set);
        Assert.Equal(set.Elements.Count, index.ElementCount);
        Assert.Equal(wallA.GlobalId, index.ValueOf(wallB.Label, ParameterIndex.GlobalIdParam));
    }

    [SkippableFact]
    public void Two_different_buildings_are_shown_together()
    {
        var path = IfcModelTests.SamplePath();
        var second = path is null ? null : Path.Combine(Path.GetDirectoryName(path)!, "second.ifc");
        Skip.If(second is null || !File.Exists(second), "No second sample tests/data/second.ifc");

        using var set = new ModelSet(new[] { IfcModel.Open(path!), IfcModel.Open(second!, labelOffset: ModelSet.OffsetOf(1)) });
        var (a, b) = (set.Models[0], set.Models[1]);
        Assert.Equal(a.Elements.Count + b.Elements.Count, set.Elements.Count);
        Assert.All(b.Elements.Keys, l => Assert.Equal(1, ModelSet.IndexOf(l)));
        Assert.All(a.Elements.Keys, l => Assert.Equal(0, ModelSet.IndexOf(l)));
        Assert.Equal(set.Elements.Count, set.Tree.Sum(s => s.Count));
        var levels = a.Tree.Select(s => s.Name).Union(b.Tree.Select(s => s.Name)).ToHashSet();
        Assert.Equal(levels, set.Tree.Select(s => s.Name).ToHashSet());
        var door = b.Elements.Values.First(e => e.IfcType == "IFCDOOR");
        Assert.Same(door, set.ByGlobalId[door.GlobalId]);
        Assert.NotEmpty(set.GetProperties(door.Label));
        Assert.Empty(a.GetProperties(door.Label)); // a label of the other file
        Console.WriteLine($"{a.Elements.Count} + {b.Elements.Count} elements, levels: {string.Join(", ", set.Tree.Select(s => s.Name))}");
    }

    [Fact]
    public void Levels_with_the_same_name_are_merged()
    {
        ElementInfo El(int label, string cat) => new() { Label = label, GlobalId = $"g{label}", Name = $"E{label}", IfcType = "IFCWALL", Category = cat };
        StoreyNode Level(string name, double elevation, params ElementInfo[] items)
        {
            var n = new StoreyNode { Name = name, Elevation = elevation };
            foreach (var g in items.GroupBy(e => e.Category))
            {
                var c = new CategoryNode { Name = g.Key };
                c.Elements.AddRange(g);
                n.Categories.Add(c);
            }
            return n;
        }
        var arch = new[] { Level("L1", 0, El(1, "Walls")), Level("L2", 3, El(2, "Walls")), Level(IfcModel.NoLevel, double.MaxValue, El(3, "Site")) };
        var mep = new[] { Level("L0", -3, El(10, "Pipes")), Level("L1", 0.01, El(11, "Pipes"), El(12, "Walls")) };
        var merged = ModelSet.MergeLevels(new[] { arch, mep });
        Assert.Equal(new[] { "L0", "L1", "L2", IfcModel.NoLevel }, merged.Select(l => l.Name));
        var l1 = merged[1];
        Assert.Equal(0, l1.Elevation);
        Assert.Equal(new[] { "Pipes", "Walls" }, l1.Categories.Select(c => c.Name));
        Assert.Equal(new[] { 1, 12 }, l1.Categories[1].Elements.Select(e => e.Label));
    }
}
