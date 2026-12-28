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

    [Fact]
    public void Rooms_have_their_number_and_name()
    {
        static string G(int n) => n.ToString().PadLeft(22, '0');
        var data = $"""
            #1=IFCBUILDINGSTOREY('{G(1)}',$,'Suteren',$,$,$,$,$,.ELEMENT.,0.);
            #2=IFCSPACE('{G(2)}',$,'101',$,$,$,$,'Living room',.ELEMENT.,.INTERNAL.,$);
            #3=IFCSPACE('{G(3)}',$,'Rooms',$,$,$,$,'Rooms',.ELEMENT.,.INTERNAL.,$);
            #4=IFCSPACE('{G(4)}',$,'Rooms',$,$,$,$,$,.ELEMENT.,.INTERNAL.,$);
            #5=IFCSPACE('{G(5)}',$,'102',$,$,$,$,'Room',.ELEMENT.,.INTERNAL.,$);
            #6=IFCSPACE('{G(6)}',$,'Rooms',$,$,$,$,$,.ELEMENT.,.INTERNAL.,$);
            #10=IFCPROPERTYSINGLEVALUE('Number',$,IFCTEXT('L.S.01'),$);
            #11=IFCPROPERTYSET('{G(11)}',$,'Identity Data',$,(#10));
            #12=IFCRELDEFINESBYPROPERTIES('{G(12)}',$,$,$,(#3),#11);
            #13=IFCPROPERTYSINGLEVALUE('Number',$,IFCTEXT('L.S.02'),$);
            #14=IFCPROPERTYSINGLEVALUE('Name',$,IFCTEXT('Sanitarije'),$);
            #15=IFCPROPERTYSET('{G(15)}',$,'Identity Data',$,(#13,#14));
            #16=IFCRELDEFINESBYPROPERTIES('{G(16)}',$,$,$,(#4),#15);
            #17=IFCPROPERTYSINGLEVALUE('Number',$,IFCTEXT('102'),$);
            #18=IFCPROPERTYSET('{G(18)}',$,'Identity Data',$,(#17));
            #19=IFCRELDEFINESBYPROPERTIES('{G(19)}',$,$,$,(#5),#18);
            #20=IFCRELAGGREGATES('{G(20)}',$,$,$,#1,(#2,#3,#4,#5,#6));
            """;
        var file = Path.Combine(Path.GetTempPath(), $"rooms-{Guid.NewGuid():N}.ifc");
        File.WriteAllText(file, "ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION((''),'2;1');\nFILE_NAME('t','2026-01-01T00:00:00',(''),(''),'','','');\n"
            + "FILE_SCHEMA(('IFC2X3'));\nENDSEC;\nDATA;\n" + data + "\nENDSEC;\nEND-ISO-10303-21;\n");
        try
        {
            using var model = IfcModel.Open(file);
            ElementInfo Room(int n) => model.ByGlobalId[G(n)];
            Assert.Equal(("101", "Living room", "Living room 101"), (Room(2).RoomNumber, Room(2).RoomName, Room(2).DisplayName));
            Assert.Equal(("L.S.01", null, "L.S.01"), (Room(3).RoomNumber, Room(3).RoomName, Room(3).DisplayName));
            Assert.Equal(("L.S.02", "Sanitarije", "Sanitarije L.S.02"), (Room(4).RoomNumber, Room(4).RoomName, Room(4).DisplayName));
            Assert.Equal(("102", null, "102"), (Room(5).RoomNumber, Room(5).RoomName, Room(5).DisplayName));
            Assert.Equal("Rooms", Room(6).DisplayName); // nothing better in the file
            Room(3).GivenName = "Hodnik";
            Assert.Equal("Hodnik L.S.01", Room(3).DisplayName);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Pipes_and_ducts_of_an_ifc2x3_file_are_told_apart_by_their_type()
    {
        static string Guid22(int n) => n.ToString().PadLeft(22, '0');
        var lines = new List<string>();
        int id = 0;
        int Add(string text) { lines.Add($"#{++id}={text};"); return id; }
        int storey = Add($"IFCBUILDINGSTOREY('{Guid22(1)}',$,'Ground floor',$,$,$,$,$,.ELEMENT.,0.)");
        var parts = new List<int>();
        void Element(string entity, string? type, string predefined)
        {
            int e = Add($"{entity}('{Guid22(100 + id)}',$,'{type ?? "none"}',$,$,$,$,$)");
            parts.Add(e);
            if (type is null) return;
            int t = Add($"{type}('{Guid22(100 + id)}',$,'Type',$,$,$,$,$,$,.{predefined}.)");
            Add($"IFCRELDEFINESBYTYPE('{Guid22(100 + id)}',$,$,$,(#{e}),#{t})");
        }
        Element("IFCFLOWSEGMENT", "IFCPIPESEGMENTTYPE", "RIGIDSEGMENT");
        Element("IFCFLOWSEGMENT", "IFCDUCTSEGMENTTYPE", "RIGIDSEGMENT");
        Element("IFCFLOWSEGMENT", null, "");
        Element("IFCFLOWFITTING", "IFCPIPEFITTINGTYPE", "BEND");
        Element("IFCFLOWFITTING", "IFCDUCTFITTINGTYPE", "BEND");
        Add($"IFCRELCONTAINEDINSPATIALSTRUCTURE('{Guid22(2)}',$,$,$,({string.Join(",", parts.Select(p => "#" + p))}),#{storey})");
        var file = Path.Combine(Path.GetTempPath(), $"flow-{Guid.NewGuid():N}.ifc");
        File.WriteAllText(file, "ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION((''),'2;1');\nFILE_NAME('t','2026-01-01T00:00:00',(''),(''),'','','');\n"
            + "FILE_SCHEMA(('IFC2X3'));\nENDSEC;\nDATA;\n" + string.Join("\n", lines) + "\nENDSEC;\nEND-ISO-10303-21;\n");
        try
        {
            using var model = IfcModel.Open(file);
            var level = Assert.Single(model.Tree);
            Assert.Equal(new[] { "Duct fittings", "Ducts", "MEP segments", "Pipe fittings", "Pipes" },
                level.Categories.Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal));
        }
        finally { File.Delete(file); }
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
