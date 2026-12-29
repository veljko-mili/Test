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

    /// <summary>The folder on disk: Documents\Designs\HVAC for the sub-folder HVAC of Designs.</summary>
    public string FolderPath(DocumentFolder f) => FolderPath(f, _db.GetDocumentFolders());

    private string FolderPath(DocumentFolder f, IReadOnlyCollection<DocumentFolder> all) =>
        Path.Combine(_db.ProjectFolder, RootFolder, DocumentFolder.PathOf(f, ReplaceIn(all, f), Path.DirectorySeparatorChar.ToString()));

    /// <summary>The list with <paramref name="f"/> as it is now in memory (it may not be saved yet).</summary>
    private static List<DocumentFolder> ReplaceIn(IReadOnlyCollection<DocumentFolder> all, DocumentFolder f) =>
        all.Where(x => x.Id != f.Id).Append(f).ToList();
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

        if (!SamePath(source, target)) _db.Changes.CopyIn(source, target);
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
    public void Move(DocumentInfo d, DocumentFolder to) => MoveDocument(d, to, null);

    /// <summary>
    /// Moves a document (and its file) to another folder. When a document with the same name is already there,
    /// <paramref name="confirmReplace"/> decides: replace it (that document is removed from the list) or leave this one
    /// where it is (returns false). Without <paramref name="confirmReplace"/> the moved file gets a free name, e.g. " (2)".
    /// </summary>
    public bool MoveDocument(DocumentInfo d, DocumentFolder to, Func<DocumentInfo, bool>? confirmReplace)
    {
        if (d.FolderId == to.Id) return false;
        var dir = FolderPath(to);
        Directory.CreateDirectory(dir);
        string target;
        var existing = confirmReplace is null ? null
            : _db.GetDocuments().FirstOrDefault(x => x.FolderId == to.Id && x.Id != d.Id && string.Equals(x.Name, d.Name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            if (!confirmReplace!(existing)) return false;
            _db.DeleteDocument(existing.Id);
            target = Path.Combine(dir, d.Name);
        }
        else target = confirmReplace is null || File.Exists(Path.Combine(dir, d.Name)) ? FreeName(dir, d.Name) : Path.Combine(dir, d.Name);
        var from = FullPath(d);
        if (File.Exists(from) && !SamePath(from, target))
        {
            if (File.Exists(target)) _db.Changes.Delete(target);
            _db.Changes.Move(from, target);
        }
        d.FolderId = to.Id;
        d.Name = Path.GetFileName(target);
        d.Path = Relative(target);
        _db.SaveDocument(d);
        return true;
    }

    /// <summary>Creates a folder (inside <paramref name="parent"/>, or at the top) and its folder on disk.</summary>
    public DocumentFolder CreateFolder(string name, DocumentFolder? parent)
    {
        var f = _db.SaveDocumentFolder(new DocumentFolder { Name = name, ParentId = parent?.Id });
        try { Directory.CreateDirectory(FolderPath(f)); } catch (IOException) { /* made when a file is added */ }
        return f;
    }

    public void RenameFolder(DocumentFolder f, string newName)
    {
        if (f.IsOther) throw new InvalidOperationException("The folder \"Other\" cannot be renamed.");
        Relocate(f, () => f.Name = newName);
    }

    /// <summary>Moves a folder (with everything in it) into another folder, or to the top (<paramref name="parent"/> null).</summary>
    public void MoveFolder(DocumentFolder f, DocumentFolder? parent)
    {
        if (f.IsOther) throw new InvalidOperationException("The folder \"Other\" cannot be moved.");
        if (f.ParentId == parent?.Id) return;
        Relocate(f, () => f.ParentId = parent?.Id);
    }

    /// <summary>Renames or moves a folder: the database, the folder on disk and the paths of all documents inside.</summary>
    private void Relocate(DocumentFolder f, Action change)
    {
        var all = _db.GetDocumentFolders();
        var oldDir = FolderPath(f, all);
        var (oldName, oldParent) = (f.Name, f.ParentId);
        change();
        try { _db.SaveDocumentFolder(f); }
        catch { (f.Name, f.ParentId) = (oldName, oldParent); throw; }
        var newDir = FolderPath(f, _db.GetDocumentFolders());

        // Where each file went (a file already there with the same name gets a free name)
        var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(oldDir) && !SamePath(oldDir, newDir)) MoveDirectory(oldDir, newDir, moved);

        var ids = _db.SubtreeIds(f.Id).ToHashSet();
        foreach (var d in _db.GetDocuments().Where(d => ids.Contains(d.FolderId)))
        {
            var oldFull = FullPath(d);
            var newFull = moved.TryGetValue(oldFull, out var m) ? m
                : IsInside(oldFull, oldDir) ? Path.Combine(newDir, Path.GetRelativePath(oldDir, oldFull)) : oldFull;
            d.Name = Path.GetFileName(newFull);
            d.Path = Relative(newFull);
            _db.SaveDocument(d);
        }
    }

    private void MoveDirectory(string from, string to, Dictionary<string, string> moved)
    {
        if (!Directory.Exists(to) || SamePath(from, to) /* only the letter case changed */)
        {
            _db.Changes.Move(from, to);
            return;
        }
        // The target is already there on disk: move the contents into it
        foreach (var file in Directory.GetFiles(from))
        {
            var target = FreeName(to, Path.GetFileName(file));
            _db.Changes.Move(file, target);
            moved[Path.GetFullPath(file)] = Path.GetFullPath(target);
        }
        foreach (var sub in Directory.GetDirectories(from))
            MoveDirectory(sub, Path.Combine(to, Path.GetFileName(sub)), moved);
        try { Directory.Delete(from); } catch (IOException) { /* something else is still in it */ }
    }

    private static bool IsInside(string path, string dir) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Deletes a folder with its sub-folders; their documents move to "Other". "Other" itself cannot be deleted.</summary>
    public void DeleteFolder(DocumentFolder f)
    {
        if (f.IsOther) throw new InvalidOperationException("The folder \"Other\" cannot be deleted: documents of deleted folders go there.");
        var other = OtherFolder();
        var all = _db.GetDocumentFolders();
        var ids = _db.SubtreeIds(f.Id);
        var dirs = ids.Select(id => all.FirstOrDefault(x => x.Id == id)).OfType<DocumentFolder>().Select(x => FolderPath(x, all)).ToList();
        foreach (var d in _db.GetDocuments().Where(d => ids.Contains(d.FolderId))) Move(d, other);
        _db.DeleteDocumentFolder(f.Id, other.Id);
        foreach (var dir in dirs.AsEnumerable().Reverse()) // the deepest first
        {
            try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
            catch (IOException) { /* only tidying up */ }
        }
    }

    /// <summary>Removes a document from the list, and its file too if asked.</summary>
    public void Delete(DocumentInfo d, bool deleteFile)
    {
        _db.DeleteDocument(d.Id);
        if (!deleteFile) return;
        var file = FullPath(d);
        if (File.Exists(file)) _db.Changes.Delete(file);
    }

    public DocumentFolder OtherFolder() => Folder(DocumentFolder.Other);

    public const string WorkOrdersFolderSetting = "documents.workOrdersFolderId";

    /// <summary>The folder for work order attachments: "Work orders", also after it was renamed or moved.</summary>
    public DocumentFolder WorkOrdersFolder()
    {
        var all = _db.GetDocumentFolders();
        if (long.TryParse(_db.GetSetting(WorkOrdersFolderSetting), out var id) && all.FirstOrDefault(f => f.Id == id) is { } kept) return kept;
        var f = Folder(DocumentFolder.WorkOrders);
        _db.SetSetting(WorkOrdersFolderSetting, f.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return f;
    }

    /// <summary>A top-level folder by name; created if it was deleted.</summary>
    public DocumentFolder Folder(string name) =>
        _db.GetDocumentFolders().FirstOrDefault(f => f.ParentId is null && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))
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
