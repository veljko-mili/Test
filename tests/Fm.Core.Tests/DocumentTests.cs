using Fm.Core;
using Microsoft.Data.Sqlite;

public sealed class DocumentTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"fm-docs-{Guid.NewGuid():N}");
    private readonly ProjectDatabase _db;
    private readonly DocumentLibrary _lib;
    private static readonly DateTime Today = new(2026, 12, 9);

    public DocumentTests()
    {
        Directory.CreateDirectory(_dir);
        _db = ProjectDatabase.Open(Path.Combine(_dir, "P.fmdb"));
        _lib = new DocumentLibrary(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Source(string name, string text = "x")
    {
        var folder = Path.Combine(_dir, "incoming");
        Directory.CreateDirectory(folder);
        var p = Path.Combine(folder, name);
        File.WriteAllText(p, text);
        return p;
    }

    private DocumentFolder F(string name) => _db.GetDocumentFolders().Single(f => f.Name == name);

    [Fact]
    public void New_project_has_the_default_folders()
    {
        Assert.Equal(DocumentFolder.Defaults, _db.GetDocumentFolders().Select(f => f.Name));
    }

    [Fact]
    public void Adding_copies_into_the_folder_and_a_duplicate_asks_to_replace()
    {
        var (r, doc) = _lib.Add(Source("Boiler manual.pdf", "v1"), F("Manuals"), _ => true, today: Today);
        Assert.Equal(AddDocumentResult.Added, r);
        Assert.Equal(Path.Combine("Documents", "Manuals", "Boiler manual.pdf"), doc!.Path);
        Assert.Equal("v1", File.ReadAllText(_lib.FullPath(doc)));

        doc.ExpiresAt = Today.AddDays(10);
        doc.Elements.Add(new OrderElement { Guid = "G1", Name = "Boiler", FmCode = "B-01" });
        _db.SaveDocument(doc);

        // Same name again: "No" adds nothing, "Yes" replaces the file and keeps links and expiry
        var asked = 0;
        Assert.Equal(AddDocumentResult.Skipped, _lib.Add(Source("Boiler manual.pdf", "v2"), F("Manuals"), _ => { asked++; return false; }).Result);
        Assert.Equal("v1", File.ReadAllText(_lib.FullPath(doc)));
        var (r2, doc2) = _lib.Add(Source("Boiler manual.pdf", "v2"), F("Manuals"), _ => { asked++; return true; }, today: Today);
        Assert.Equal(AddDocumentResult.Replaced, r2);
        Assert.Equal(2, asked);
        Assert.Equal(doc.Id, doc2!.Id);
        Assert.Equal("v2", File.ReadAllText(_lib.FullPath(doc2)));
        var stored = _db.GetDocuments().Single();
        Assert.Equal(Today.AddDays(10), stored.ExpiresAt);
        Assert.Equal("G1", stored.Elements.Single().Guid);

        // The same name in another folder is another document
        Assert.Equal(AddDocumentResult.Added, _lib.Add(Source("Boiler manual.pdf"), F("Warranties"), _ => true).Result);
        Assert.Equal(2, _db.GetDocuments().Count);
    }

    [Fact]
    public void Expiry_warns_30_days_before()
    {
        var d = new DocumentInfo { ExpiresAt = Today.AddDays(30) };
        Assert.True(d.ExpiresSoon(Today));
        Assert.False(d.IsExpired(Today));
        d.ExpiresAt = Today.AddDays(31);
        Assert.False(d.ExpiresSoon(Today));
        d.ExpiresAt = Today.AddDays(-1);
        Assert.True(d.IsExpired(Today));
        Assert.False(d.ExpiresSoon(Today));
    }

    [Fact]
    public void Renaming_and_deleting_folders_move_the_files()
    {
        var photo = _lib.Add(Source("Roof.jpg"), F("Photos"), _ => true).Document!;
        _lib.Add(Source("Roof.jpg", "other"), F("Other"), _ => true);
        var photos = F("Photos");
        _lib.RenameFolder(photos, "Site photos");
        photo = _db.GetDocuments().Single(d => d.Id == photo.Id);
        Assert.True(File.Exists(_lib.FullPath(photo)));
        Assert.Contains("Site photos", photo.Path);

        // Deleting the folder moves the document to Other; the name clash there gets " (2)"
        _lib.DeleteFolder(F("Site photos"));
        photo = _db.GetDocuments().Single(d => d.Id == photo.Id);
        Assert.Equal(F("Other").Id, photo.FolderId);
        Assert.Equal("Roof (2).jpg", photo.Name);
        Assert.True(File.Exists(_lib.FullPath(photo)));
        Assert.DoesNotContain(_db.GetDocumentFolders(), f => f.Name == "Site photos");
        Assert.Throws<InvalidOperationException>(() => _lib.DeleteFolder(F("Other")));
    }

    [Fact]
    public void Deleting_a_document_can_keep_the_file()
    {
        var a = _lib.Add(Source("a.pdf"), F("Contracts"), _ => true).Document!;
        var b = _lib.Add(Source("b.pdf"), F("Contracts"), _ => true).Document!;
        _lib.Delete(a, deleteFile: false);
        _lib.Delete(b, deleteFile: true);
        Assert.Empty(_db.GetDocuments());
        Assert.True(File.Exists(_lib.FullPath(a)));
        Assert.False(File.Exists(_lib.FullPath(b)));
    }

    [Fact]
    public void Orders_have_attachments_and_links_follow_the_fm_code()
    {
        var order = _db.SaveWorkOrder(new WorkOrder { Title = "Boiler service" }, Today);
        var invoice = _lib.Add(Source("Invoice.pdf"), _lib.WorkOrdersFolder(), _ => true, $"#{order.Number} ").Document!;
        Assert.Equal($"#{order.Number} Invoice.pdf", invoice.Name);
        _db.SetOrderDocuments(order.Id, new[] { invoice.Id });
        Assert.Equal(new[] { invoice.Id }, _db.GetOrderDocumentIds(order.Id));
        Assert.Equal(new[] { order.Id }, _db.GetDocumentOrderIds(invoice.Id));

        invoice.Elements.Add(new OrderElement { Guid = "OLD", Name = "Boiler", FmCode = "B-01" });
        _db.SaveDocument(invoice);
        var n = _db.RelinkByFmCode(new HashSet<string> { "NEW" }, new Dictionary<string, string> { ["B-01"] = "NEW" });
        Assert.Equal(1, n);
        Assert.Equal("NEW", _db.GetDocuments().Single().Elements.Single().Guid);

        // Deleting the order removes only the attachment, not the document
        _db.DeleteWorkOrder(order.Id);
        Assert.Single(_db.GetDocuments());
        Assert.Empty(_db.GetDocumentOrderIds(invoice.Id));
    }
}
