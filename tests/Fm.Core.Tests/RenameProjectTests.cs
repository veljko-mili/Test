using Fm.Core;
using Microsoft.Data.Sqlite;

public sealed class RenameProjectTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"fm-rename-{Guid.NewGuid():N}");
    private string Old => Path.Combine(_dir, "Novi projekat.fmdb");

    public RenameProjectTests()
    {
        Directory.CreateDirectory(_dir);
        using var db = ProjectDatabase.Open(Old);
        db.SaveWorkOrder(new WorkOrder { Title = "Lamp" });
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void The_file_its_picture_and_the_list_get_the_new_name()
    {
        File.WriteAllText(Path.Combine(_dir, "Novi projekat.picture.png"), "x");
        var list = new RecentProjectList(Path.Combine(_dir, "recent.json"));
        list.Touch(Old, new DateTime(2026, 12, 1));
        list.SetPinned(Old, true);

        var path = ProjectFiles.Rename(Old, " BioSense ", new[] { ".picture.png", ".picture.jpg" });
        list.Rename(Old, path);

        Assert.Equal("BioSense.fmdb", Path.GetFileName(path));
        Assert.False(File.Exists(Old));
        Assert.True(File.Exists(Path.Combine(_dir, "BioSense.picture.png")));
        using (var db = ProjectDatabase.Open(path)) Assert.Equal("Lamp", db.GetWorkOrders().Single().Title);
        var item = Assert.Single(new RecentProjectList(Path.Combine(_dir, "recent.json")).Items);
        Assert.Equal((path, true, new DateTime(2026, 12, 1)), (item.Path, item.Pinned, item.LastOpened));
    }

    [Fact]
    public void A_wrong_or_taken_name_changes_nothing()
    {
        File.WriteAllText(Path.Combine(_dir, "Other.fmdb"), "");
        foreach (var name in new[] { "", "a/b", "what?", "dot.", "Other" })
            Assert.ThrowsAny<Exception>(() => ProjectFiles.Rename(Old, name));
        Assert.True(File.Exists(Old));
        Assert.Equal(Old, ProjectFiles.Rename(Old, "Novi projekat"));
    }

    [Fact]
    public void An_open_project_is_not_renamed()
    {
        using (var db = ProjectDatabase.Open(Old))
        {
            db.SaveWorkOrder(new WorkOrder { Title = "Now" });
            Assert.Throws<IOException>(() => ProjectFiles.Rename(Old, "New name"));
        }
        Assert.True(File.Exists(Old));
        Assert.EndsWith("New name.fmdb", ProjectFiles.Rename(Old, "New name"));
    }

    [Fact]
    public void Parameters_of_elements_are_kept()
    {
        using var db = ProjectDatabase.Open(Old);
        db.SetElementParams(new[] { ("A", "Mark", (string?)"308"), ("A", "Power", null), ("B", "Mark", "309") });
        db.SetElementParams(new[] { ("A", "mark", (string?)"310") });
        var all = db.GetElementParams();
        Assert.Equal(3, all.Count);
        Assert.Equal("310", all.Single(p => p.Guid == "A" && p.Name == "Mark").Value);
    }
}
