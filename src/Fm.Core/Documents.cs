namespace Fm.Core;

/// <summary>A folder of the Documentation tab (also a folder on disk under Documents).</summary>
public sealed class DocumentFolder
{
    public long Id { get; set; }
    /// <summary>The folder it is in; null for a top-level folder.</summary>
    public long? ParentId { get; set; }
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }

    /// <summary>Folders every project starts with. "Other" cannot be deleted: documents of a deleted folder go there.</summary>
    public static readonly string[] Defaults =
        { "Manuals", "Warranties", "Certificates", "Designs", "Contracts", "Photos", WorkOrders, Other };

    public const string Other = "Other";
    public const string WorkOrders = "Work orders";

    /// <summary>The top-level "Other" folder (it cannot be moved, renamed or deleted).</summary>
    public bool IsOther => ParentId is null && string.Equals(Name, Other, StringComparison.OrdinalIgnoreCase);

    /// <summary>"Designs / HVAC": the folder's names from the top.</summary>
    public static string PathOf(DocumentFolder f, IReadOnlyCollection<DocumentFolder> all, string separator = " / ")
    {
        var names = new List<string>();
        var byId = all.ToDictionary(x => x.Id);
        for (DocumentFolder? x = f; x is not null && names.Count < 64; x = x.ParentId is { } p && byId.TryGetValue(p, out var up) ? up : null)
            names.Add(x.Name);
        names.Reverse();
        return string.Join(separator, names);
    }

    /// <summary>The folders in tree order (each folder followed by its sub-folders), with their depth.</summary>
    public static List<(DocumentFolder Folder, int Depth)> TreeOrder(IReadOnlyCollection<DocumentFolder> all)
    {
        var result = new List<(DocumentFolder, int)>();
        var children = all.ToLookup(f => f.ParentId ?? 0);
        void Add(long parent, int depth)
        {
            foreach (var f in children[parent].OrderBy(f => f.SortOrder).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                result.Add((f, depth));
                if (depth < 64) Add(f.Id, depth + 1);
            }
        }
        Add(0, 0);
        return result;
    }
}

/// <summary>A file of the object: a manual, warranty, certificate, design, contract, photo…</summary>
public sealed class DocumentInfo
{
    public long Id { get; set; }
    public long FolderId { get; set; }
    /// <summary>File name shown in the list (the file's name on disk).</summary>
    public string Name { get; set; } = "";
    /// <summary>File path, relative to the project folder.</summary>
    public string Path { get; set; } = "";
    public DateTime AddedAt { get; set; }
    /// <summary>Optional: when a warranty or certificate stops being valid.</summary>
    public DateTime? ExpiresAt { get; set; }
    public string? Note { get; set; }
    /// <summary>Model elements the document belongs to (same links as work orders: GlobalId, with the FM code as a fallback).</summary>
    public List<OrderElement> Elements { get; set; } = new();

    /// <summary>Days before the expiry date when the document is reported as expiring soon.</summary>
    public const int WarningDays = 30;

    public bool IsExpired(DateTime today) => ExpiresAt is { } d && d.Date < today.Date;
    public bool ExpiresSoon(DateTime today) => ExpiresAt is { } d && d.Date >= today.Date && d.Date <= today.Date.AddDays(WarningDays);
    public bool IsLinkedTo(string guid) => Elements.Any(e => e.Guid == guid);
}

/// <summary>What happened when a file was added.</summary>
public enum AddDocumentResult { Added, Replaced, Skipped }
