using Fm.Ifc;
using Xbim.Ifc;
using Xbim.Ifc4.Interfaces;

public sealed class ModelChangesTests : IDisposable
{
    private readonly string _edited = Path.Combine(Path.GetTempPath(), $"fm-edited-{Guid.NewGuid():N}.ifc");

    public void Dispose()
    {
        if (File.Exists(_edited)) File.Delete(_edited);
    }

    [SkippableFact]
    public void Same_model_has_no_changes()
    {
        var path = IfcModelTests.SamplePath();
        Skip.If(path is null, "No sample tests/data/AC20-FZK-Haus.ifc");
        using var a = IfcModel.Open(path!);
        using var b = IfcModel.Open(path!);
        var changes = ModelChanges.Compare(a, ParameterIndex.Build(a), b, ParameterIndex.Build(b));
        Assert.True(changes.IsEmpty);
        Assert.Equal(a.ByGlobalId.Count, changes.Unchanged);
    }

    [SkippableFact]
    public void Finds_renamed_and_removed_elements()
    {
        var path = IfcModelTests.SamplePath();
        Skip.If(path is null, "No sample tests/data/AC20-FZK-Haus.ifc");

        IfcModel.EnsureInitialized();
        string wallId, doorId;
        using (var store = IfcStore.Open(path!, new XbimEditorCredentials { ApplicationIdentifier = "test" }, -1))
        {
            using (var txn = store.BeginTransaction("edit"))
            {
                var wall = store.Instances.OfType<IIfcWall>().First();
                wall.Name = new Xbim.Ifc4.MeasureResource.IfcLabel("Renamed wall");
                wallId = wall.GlobalId.ToString()!;
                var door = store.Instances.OfType<IIfcDoor>().First();
                doorId = door.GlobalId.ToString()!;
                store.Delete(door);
                txn.Commit();
            }
            store.SaveAs(_edited);
        }

        using var oldModel = IfcModel.Open(path!);
        using var newModel = IfcModel.Open(_edited);
        var changes = ModelChanges.Compare(oldModel, ParameterIndex.Build(oldModel), newModel, ParameterIndex.Build(newModel));

        Assert.Contains(changes.Removed, e => e.GlobalId == doorId);
        var wallChange = Assert.Single(changes.Changed, c => c.Element.GlobalId == wallId);
        var name = Assert.Single(wallChange.Parameters, p => p.Name == ParameterIndex.NameParam);
        Assert.Equal("Renamed wall", name.New);
        Assert.Empty(changes.Added);
        Assert.Contains("door", ModelChanges.ByCategory(changes.Removed));
    }

    [SkippableFact]
    public void Summary_reads_schema_and_application()
    {
        var path = IfcModelTests.SamplePath();
        Skip.If(path is null, "No sample tests/data/AC20-FZK-Haus.ifc");
        using var model = IfcModel.Open(path!);
        var s = ModelSummary.Of(model);
        Assert.Equal("Ifc4", s.Schema);
        Assert.False(string.IsNullOrEmpty(s.Application));
        Assert.Equal(model.Elements.Count, s.Elements);
        Console.WriteLine($"{s.Application}; Revit parameters: {s.HasRevitParameters}");
    }

    [SkippableFact]
    public void Finds_the_element_of_a_shape()
    {
        var path = IfcModelTests.SamplePath();
        Skip.If(path is null, "No sample tests/data/AC20-FZK-Haus.ifc");
        using var model = IfcModel.Open(path!);
        var wall = model.Store.Instances.OfType<IIfcWall>().First(w => w.Representation != null);
        var item = wall.Representation.Representations.SelectMany(r => r.Items).First();
        var found = model.ElementsUsingShape(item.EntityLabel);
        Assert.Contains(found, e => e.Label == wall.EntityLabel);
        Assert.Empty(model.ElementsUsingShape(wall.EntityLabel)); // not a shape
    }
}
