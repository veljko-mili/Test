using Fm.Ifc;

/// <summary>
/// The tests use the public sample AC20-FZK-Haus.ifc (KIT). The file is not kept in the repo:
/// CI downloads it into tests/data; locally you can put it there by hand. Without the file the tests are skipped.
/// </summary>
public class IfcModelTests
{
    internal static string? SamplePath()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var p = Path.Combine(dir, "tests", "data", "AC20-FZK-Haus.ifc");
            if (File.Exists(p)) return p;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    [SkippableFact]
    public void Builds_storey_tree_with_categories_and_properties()
    {
        var path = SamplePath();
        Skip.If(path is null, "No sample tests/data/AC20-FZK-Haus.ifc");

        using var model = IfcModel.Open(path!);
        Assert.Equal(new[] { "Erdgeschoss", "Dachgeschoss" }, model.Tree.Where(s => s.Name != IfcModel.NoLevel).Select(s => s.Name));

        var ground = model.Tree[0];
        var walls = ground.Categories.Single(c => c.Name == "Walls");
        Assert.True(walls.Elements.Count > 0);
        Assert.All(walls.Elements, e => Assert.Equal("Erdgeschoss", e.Storey));
        Assert.DoesNotContain(model.Elements.Values, e => e.IfcType == "IFCOPENINGELEMENT");

        var wall = walls.Elements[0];
        Assert.Same(wall, model.ByGlobalId[wall.GlobalId]);
        var props = model.GetProperties(wall.Label);
        Assert.Contains(props, g => g.Name == "Pset_WallCommon");
        Assert.All(props, g => Assert.NotEmpty(g.Properties));
    }

    [SkippableFact]
    public void Select_similar_finds_elements_of_the_same_type()
    {
        var path = SamplePath();
        Skip.If(path is null, "No sample tests/data/AC20-FZK-Haus.ifc");
        using var model = IfcModel.Open(path!);
        var typed = model.Elements.Values.Where(e => model.RevitType(e.Label) is not null).ToList();
        Assert.NotEmpty(typed);
        var first = typed.GroupBy(e => model.RevitType(e.Label)!.Value.Key).OrderByDescending(g => g.Count()).First();
        var similar = model.SameType(new[] { first.First().Label });
        Assert.Equal(first.Select(e => e.Label).OrderBy(l => l), similar.OrderBy(l => l));
        Console.WriteLine($"Type {model.RevitType(first.First().Label)!.Value.Name}: {similar.Count} elements");
    }

    [Fact]
    public void A_file_that_is_not_a_model_cannot_be_opened()
    {
        var file = Path.Combine(Path.GetTempPath(), $"not-a-model-{Guid.NewGuid():N}.ifc");
        File.WriteAllText(file, "ISO-10303-21;\nthis is not a model\n");
        try { Assert.ThrowsAny<Exception>(() => IfcModel.Open(file).Dispose()); }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Category_names_fall_back_to_readable_ifc_name()
    {
        Assert.Equal("Walls", Categories.Of("IFCWALLSTANDARDCASE"));
        Assert.Equal("IfcTendon", Categories.Of("IFCTENDON"));
    }
}

public class GeometryTests
{
    [SkippableFact]
    public void Builds_meshes_on_windows()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "The xBIM geometry engine only runs on Windows");
        var path = IfcModelTests.SamplePath();
        Skip.If(path is null, "No sample tests/data/AC20-FZK-Haus.ifc");

        using var model = IfcModel.Open(path!);
        var geo = GeometryBuilder.Build(model);
        Assert.True(geo.Meshes.Count > 50, $"Too few meshes: {geo.Meshes.Count}");
        Assert.All(geo.Meshes, m =>
        {
            Assert.Equal(m.Positions.Length, m.Normals.Length);
            Assert.Equal(0, m.Indices.Length % 3);
            Assert.True(m.Indices.Max() < m.Positions.Length / 3);
        });
        // The house is ~12 x 10 m: all coordinates should be in metres, near zero
        var maxAbs = geo.Meshes.SelectMany(m => m.Positions).Max(Math.Abs);
        Assert.InRange(maxAbs, 5, 100);
        Assert.Contains(geo.Meshes, m => model.Elements.ContainsKey(m.Label));
        Console.WriteLine($"Geometry: {geo.Meshes.Count} meshes, strategy {geo.Strategy}, skipped {geo.SkippedShapes}");
    }

    [SkippableFact]
    public void Broken_shapes_are_skipped_instead_of_halting()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "The xBIM geometry engine only runs on Windows");
        var path = IfcModelTests.SamplePath();
        Skip.If(path is null, "Sample tests/data/AC20-FZK-Haus.ifc is missing");

        // Every third shape throws an exception xBIM does not handle itself; without the
        // wrapper this is exactly "Processing halted due to model error".
        int calls = 0;
        SafeGeometryEngine.FaultInjector = (m, _) =>
            m.Name == "Create" && Interlocked.Increment(ref calls) % 3 == 0 ? new NullReferenceException("injected") : null;
        try
        {
            using var model = IfcModel.Open(path!);
            var logPath = Path.Combine(Path.GetTempPath(), $"fm-3d-{Guid.NewGuid():N}.txt");
            var geo = GeometryBuilder.Build(model, logPath: logPath);
            Console.WriteLine($"With faults: {geo.Meshes.Count} meshes, strategy {geo.Strategy}, skipped {geo.SkippedShapes}");
            Assert.True(geo.SkippedShapes > 0);
            Assert.True(geo.Meshes.Count > 10, $"Too few meshes: {geo.Meshes.Count}");
            Assert.True(File.Exists(logPath));
            Assert.Contains("injected", File.ReadAllText(logPath));
            File.Delete(logPath);
        }
        finally
        {
            SafeGeometryEngine.FaultInjector = null;
        }
    }
}

public class ParameterIndexTests
{
    [SkippableFact]
    public void Selects_elements_by_parameters()
    {
        var path = IfcModelTests.SamplePath();
        Skip.If(path is null, "Sample tests/data/AC20-FZK-Haus.ifc is missing");
        using var model = IfcModel.Open(path!);
        var index = ParameterIndex.Build(model);

        Assert.Equal(ParameterIndex.NameParam, index.Parameters[0]);
        Assert.Contains("IsExternal", index.Parameters);
        Assert.Contains("No", index.ValuesOf("IsExternal"));
        Assert.Contains("Walls", index.ValuesOf(ParameterIndex.CategoryParam));

        var walls = model.Elements.Values.Count(e => e.Category == "Walls");
        var filter = new Fm.Core.ElementFilter
        {
            Conditions = { new() { Parameter = ParameterIndex.CategoryParam, Value = "walls" } },
        };
        Assert.Equal(walls, index.Select(filter).Count);

        var firstWall = model.Elements.Values.First(e => e.Category == "Walls");
        filter.Conditions.Add(new() { Parameter = ParameterIndex.GlobalIdParam, Value = firstWall.GlobalId });
        Assert.Equal(new[] { firstWall.Label }, index.Select(filter));

        filter.MatchAll = false;
        Assert.True(index.Select(filter).Count >= walls);
    }
}
