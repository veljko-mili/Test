namespace Fm.Core;

/// <summary>
/// The files of the Documentation tab. Each folder is a folder on disk under the project's Documents folder,
/// so the files can also be found without the program.
/// </summary>
public sealed class DocumentLibrary
{
    public const string RootFolder = "Documents";
    private readonly ProjectDatabase _db;

    public DocumentLibrary(ProjectDatabase db) => _db = db;

    public string FolderPath(DocumentFolder f) => Path.Combine(_db.ProjectFolder, RootFolder, f.Name);
    public string FullPath(DocumentInfo d) => Path.GetFullPath(Path.Combine(_db.ProjectFolder, d.Path));
    private string Relative(string full) => Path.GetRelativePath(_db.ProjectFolder, full);

    /// <summary>
    /// Copies a file into a folder. When the folder already has a document with this file name,
    /// <paramref name="confirmReplace"/> decides: replace it (its links and expiry date stay) or add nothing.
    /// </summary>
    public (AddDocumentResult Result, DocumentInfo? Document) Add(string source, DocumentFolder folder,
        Func<DocumentInfo, bool> confirmReplace, string? namePrefix = null, DateTime? today = null)
    {
        if (!File.Exists(source)) throw new FileNotFoundException("The file was not found.", source);
        var name = (namePrefix ?? "") + Path.GetFileName(source);
        var dir = FolderPath(folder);
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, name);
        var day = (today ?? DateTime.Today).Date;

        var existing = _db.GetDocuments().FirstOrDefault(d => d.FolderId == folder.Id && string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && !confirmReplace(existing)) return (AddDocumentResult.Skipped, existing);

        if (!SamePath(source, target)) File.Copy(source, target, overwrite: true);
        if (existing is not null)
        {
            existing.Path = Relative(target);
            existing.AddedAt = day;
            _db.SaveDocument(existing);
            return (AddDocumentResult.Replaced, existing);
        }
        var doc = _db.SaveDocument(new DocumentInfo { FolderId = folder.Id, Name = name, Path = Relative(target), AddedAt = day });
        return (AddDocumentResult.Added, doc);
    }

    /// <summary>Moves a document (and its file) to another folder. A name already used there gets " (2)".</summary>
    public void Move(DocumentInfo d, DocumentFolder to)
    {
        if (d.FolderId == to.Id) return;
        var dir = FolderPath(to);
        Directory.CreateDirectory(dir);
        var target = FreeName(dir, d.Name);
        var from = FullPath(d);
        if (File.Exists(from)) File.Move(from, target);
        d.FolderId = to.Id;
        d.Name = Path.GetFileName(target);
        d.Path = Relative(target);
        _db.SaveDocument(d);
    }

    public void RenameFolder(DocumentFolder f, string newName)
    {
        var oldDir = FolderPath(f);
        var oldName = f.Name;
        f.Name = newName;
        try { _db.SaveDocumentFolder(f); }
        catch { f.Name = oldName; throw; }
        var newDir = FolderPath(f);
        if (Directory.Exists(oldDir) && !SamePath(oldDir, newDir))
        {
            if (Directory.Exists(newDir))
                foreach (var file in Directory.GetFiles(oldDir)) File.Move(file, FreeName(newDir, Path.GetFileName(file)));
            else Directory.Move(oldDir, newDir);
        }
        foreach (var d in _db.GetDocuments().Where(d => d.FolderId == f.Id))
        {
            d.Path = Relative(Path.Combine(newDir, d.Name));
            _db.SaveDocument(d);
        }
    }

    /// <summary>Deletes a folder; its documents move to "Other". "Other" itself cannot be deleted.</summary>
    public void DeleteFolder(DocumentFolder f)
    {
        if (f.IsOther) throw new InvalidOperationException("The folder \"Other\" cannot be deleted: documents of deleted folders go there.");
        var other = OtherFolder();
        foreach (var d in _db.GetDocuments().Where(d => d.FolderId == f.Id)) Move(d, other);
        _db.DeleteDocumentFolder(f.Id, other.Id);
        try
        {
            var dir = FolderPath(f);
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        catch (IOException) { /* only tidying up */ }
    }

    /// <summary>Removes a document from the list, and its file too if asked.</summary>
    public void Delete(DocumentInfo d, bool deleteFile)
    {
        _db.DeleteDocument(d.Id);
        if (!deleteFile) return;
        var file = FullPath(d);
        if (File.Exists(file)) File.Delete(file);
    }

    public DocumentFolder OtherFolder() => Folder(DocumentFolder.Other);
    public DocumentFolder WorkOrdersFolder() => Folder(DocumentFolder.WorkOrders);

    /// <summary>A folder by name; created if it was deleted.</summary>
    public DocumentFolder Folder(string name) =>
        _db.GetDocumentFolders().FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? _db.SaveDocumentFolder(new DocumentFolder { Name = name });

    private static string FreeName(string dir, string name)
    {
        var path = Path.Combine(dir, name);
        if (!File.Exists(path)) return path;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (int i = 2; ; i++)
        {
            path = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(path)) return path;
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
}
