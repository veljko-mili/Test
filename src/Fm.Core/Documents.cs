namespace Fm.Core;

/// <summary>A folder of the Documentation tab (also a folder on disk under Documents).</summary>
public sealed class DocumentFolder
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }

    /// <summary>Folders every project starts with. "Other" cannot be deleted: documents of a deleted folder go there.</summary>
    public static readonly string[] Defaults =
        { "Manuals", "Warranties", "Certificates", "Designs", "Contracts", "Photos", WorkOrders, Other };

    public const string Other = "Other";
    public const string WorkOrders = "Work orders";

    public bool IsOther => string.Equals(Name, Other, StringComparison.OrdinalIgnoreCase);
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
