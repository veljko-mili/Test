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

    [Fact]
    public void Folders_form_a_tree_on_disk_too()
    {
        var designs = F("Designs");
        var hvac = _lib.CreateFolder("HVAC", designs);
        var pumps = _lib.CreateFolder("Pumps", hvac);
        // The same name is allowed in another folder, not twice in the same one
        var manualsHvac = _lib.CreateFolder("HVAC", F("Manuals"));
        Assert.NotEqual(hvac.Id, manualsHvac.Id);
        Assert.Throws<ArgumentException>(() => _lib.CreateFolder("hvac", designs));
        Assert.Equal("Designs / HVAC / Pumps", DocumentFolder.PathOf(pumps, _db.GetDocumentFolders()));

        var doc = _lib.Add(Source("P-1 datasheet.pdf"), pumps, _ => true).Document!;
        Assert.True(File.Exists(Path.Combine(_dir, "Documents", "Designs", "HVAC", "Pumps", "P-1 datasheet.pdf")));

        var order = DocumentFolder.TreeOrder(_db.GetDocumentFolders());
        var i = order.FindIndex(x => x.Folder.Id == designs.Id);
        Assert.Equal(("HVAC", 1), (order[i + 1].Folder.Name, order[i + 1].Depth));
        Assert.Equal(("Pumps", 2), (order[i + 2].Folder.Name, order[i + 2].Depth));

        // Renaming a folder moves everything inside it
        _lib.RenameFolder(_db.GetDocumentFolders().Single(f => f.Id == hvac.Id), "Mechanical");
        doc = _db.GetDocuments().Single(d => d.Id == doc.Id);
        Assert.True(File.Exists(Path.Combine(_dir, "Documents", "Designs", "Mechanical", "Pumps", "P-1 datasheet.pdf")));
        Assert.True(File.Exists(_lib.FullPath(doc)));

        // Moving a folder into another one; not into itself or its own sub-folder
        var mech = _db.GetDocumentFolders().Single(f => f.Id == hvac.Id);
        Assert.Throws<ArgumentException>(() => _lib.MoveFolder(mech, _db.GetDocumentFolders().Single(f => f.Id == pumps.Id)));
        Assert.Throws<ArgumentException>(() => _lib.MoveFolder(mech, mech));
        _lib.MoveFolder(mech, F("Contracts"));
        doc = _db.GetDocuments().Single(d => d.Id == doc.Id);
        Assert.True(File.Exists(Path.Combine(_dir, "Documents", "Contracts", "Mechanical", "Pumps", "P-1 datasheet.pdf")));
        Assert.Equal(pumps.Id, doc.FolderId);
        _lib.MoveFolder(_db.GetDocumentFolders().Single(f => f.Id == hvac.Id), null); // to the top
        Assert.Null(_db.GetDocumentFolders().Single(f => f.Id == hvac.Id).ParentId);
        Assert.True(File.Exists(_lib.FullPath(_db.GetDocuments().Single(d => d.Id == doc.Id))));
        Assert.Throws<InvalidOperationException>(() => _lib.MoveFolder(F("Other"), designs));

        // Deleting a folder deletes its sub-folders; all their documents go to Other
        _lib.DeleteFolder(_db.GetDocumentFolders().Single(f => f.Id == hvac.Id));
        Assert.DoesNotContain(_db.GetDocumentFolders(), f => f.Id == hvac.Id || f.Id == pumps.Id);
        doc = _db.GetDocuments().Single(d => d.Id == doc.Id);
        Assert.Equal(F("Other").Id, doc.FolderId);
        Assert.True(File.Exists(_lib.FullPath(doc)));
        Assert.False(Directory.Exists(Path.Combine(_dir, "Documents", "Mechanical")));
    }

    [Fact]
    public void Moving_a_document_onto_the_same_name_asks_to_replace()
    {
        var a = _lib.Add(Source("Plan.pdf", "new"), F("Designs"), _ => true).Document!;
        var b = _lib.Add(Source("Plan.pdf", "old"), F("Contracts"), _ => true).Document!;
        Assert.False(_lib.MoveDocument(a, F("Contracts"), _ => false)); // No: nothing changes
        Assert.Equal(2, _db.GetDocuments().Count);
        Assert.Equal(F("Designs").Id, _db.GetDocuments().Single(d => d.Id == a.Id).FolderId);

        Assert.True(_lib.MoveDocument(a, F("Contracts"), _ => true)); // Yes: the old one is replaced
        var docs = _db.GetDocuments();
        Assert.Single(docs);
        Assert.Equal(a.Id, docs[0].Id);
        Assert.Equal("Plan.pdf", docs[0].Name);
        Assert.Equal("new", File.ReadAllText(_lib.FullPath(docs[0])));
    }

    [Fact]
    public void Work_order_attachments_follow_their_folder_when_it_is_renamed()
    {
        var wo = _lib.WorkOrdersFolder();
        _lib.RenameFolder(wo, "Service reports");
        _lib.MoveFolder(_db.GetDocumentFolders().Single(f => f.Id == wo.Id), F("Contracts"));
        Assert.Equal(wo.Id, _lib.WorkOrdersFolder().Id);
        Assert.DoesNotContain(_db.GetDocumentFolders(), f => f.Name == DocumentFolder.WorkOrders);
    }

    [Fact]
    public void A_v4_project_is_upgraded_keeping_its_folders_and_documents()
    {
        var doc = _lib.Add(Source("Old.pdf"), F("Manuals"), _ => true).Document!;
        var manualsId = F("Manuals").Id;
        var path = _db.FilePath;
        _db.Dispose();
        SqliteConnection.ClearAllPools();
        // Turn the file back into v4: folders without ParentId and with globally unique names
        using (var c = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                PRAGMA foreign_keys = OFF;
                CREATE TABLE f4 (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL UNIQUE COLLATE NOCASE, SortOrder INTEGER NOT NULL DEFAULT 0);
                INSERT INTO f4 SELECT Id, Name, SortOrder FROM document_folders;
                DROP TABLE document_folders;
                ALTER TABLE f4 RENAME TO document_folders;
                ALTER TABLE work_orders DROP COLUMN Currency;
                ALTER TABLE models DROP COLUMN Version;
                ALTER TABLE work_orders DROP COLUMN PlaceX;
                ALTER TABLE work_orders DROP COLUMN PlaceY;
                ALTER TABLE work_orders DROP COLUMN PlaceZ;
                ALTER TABLE work_orders DROP COLUMN PlaceLevel;
                ALTER TABLE work_orders DROP COLUMN PlaceRoom;
                ALTER TABLE drawings DROP COLUMN Page;
                DROP TABLE room_names;
                DROP TABLE element_params;
                ALTER TABLE order_elements DROP COLUMN DoneAt;
                ALTER TABLE order_elements DROP COLUMN Level;
                ALTER TABLE order_elements DROP COLUMN Room;
                DROP TABLE selection_set_elements;
                DROP TABLE selection_sets;
                ALTER TABLE model_versions DROP COLUMN Number;
                PRAGMA user_version = 4;
                """;
            cmd.ExecuteNonQuery();
        }
        using var db = ProjectDatabase.Open(path);
        var lib = new DocumentLibrary(db);
        Assert.Equal(DocumentFolder.Defaults.Length, db.GetDocumentFolders().Count);
        Assert.Equal(manualsId, db.GetDocumentFolders().Single(f => f.Name == "Manuals").Id);
        Assert.Equal(manualsId, db.GetDocuments().Single(d => d.Id == doc.Id).FolderId);
        var sub = lib.CreateFolder("Manuals", db.GetDocumentFolders().Single(f => f.Name == "Designs")); // same name, other parent
        Assert.NotEqual(manualsId, sub.Id);
    }
}
