using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using Fm.Core;

namespace Fm.App.ViewModels;

/// <summary>A row of the documents list.</summary>
public sealed class DocumentRow
{
    public DocumentRow(DocumentInfo d, string folder, IReadOnlyList<WorkOrder> orders, DateTime today)
    {
        Document = d;
        FolderName = folder;
        Orders = orders;
        IsExpired = d.IsExpired(today);
        ExpiresSoon = d.ExpiresSoon(today);
        StatusText = IsExpired ? "Expired" : ExpiresSoon ? $"Expires in {(d.ExpiresAt!.Value.Date - today.Date).Days} d" : "";
    }

    public DocumentInfo Document { get; }
    public IReadOnlyList<WorkOrder> Orders { get; }
    public string Name => Document.Name;
    public string FolderName { get; }
    public DateTime AddedAt => Document.AddedAt;
    public DateTime? ExpiresAt => Document.ExpiresAt;
    public bool IsExpired { get; }
    public bool ExpiresSoon { get; }
    public string StatusText { get; }
    public string Icon => Fm.App.Views.DocumentUi.Icon(Document.Name);
    public string ElementsText => Document.Elements.Count switch { 0 => "", 1 => "🧊", var n => $"🧊 {n}" };
    public string OrdersText => string.Join(", ", Orders.Select(o => $"#{o.Number}"));
}

/// <summary>A folder in the folder list ("All documents" has no folder).</summary>
public sealed class FolderRow
{
    public FolderRow(DocumentFolder? f, int count)
    {
        Folder = f;
        Count = count;
    }

    public DocumentFolder? Folder { get; }
    public int Count { get; }
    public string Name => Folder?.Name ?? "All documents";
    public bool IsAll => Folder is null;
}

public partial class DocumentsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private List<DocumentInfo> _all = new();
    private Dictionary<long, List<long>> _ordersByDoc = new();
    private Dictionary<long, List<long>> _docsByOrder = new();
    private bool _refreshing;

    public DocumentsViewModel(MainViewModel main) => _main = main;

    public MainViewModel Main => _main;

    public ObservableCollection<FolderRow> Folders { get; } = new();
    public ObservableCollection<DocumentRow> Documents { get; } = new();
    /// <summary>Expired documents and those expiring in the next 30 days (for the Overview).</summary>
    public ObservableCollection<DocumentRow> Expiring { get; } = new();

    [ObservableProperty] private FolderRow? _selectedFolder;
    [ObservableProperty] private DocumentRow? _selectedDocument;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _expiringOnly;
    [ObservableProperty] private bool _hasExpiring;

    public IReadOnlyList<DocumentFolder> AllFolders { get; private set; } = Array.Empty<DocumentFolder>();
    public IReadOnlyList<DocumentInfo> AllDocuments => _all;
    public DocumentLibrary? Library => _main.Db is { } db ? new DocumentLibrary(db) : null;

    partial void OnSelectedFolderChanged(FolderRow? value) { if (!_refreshing) ApplyFilter(); }
    partial void OnSearchChanged(string value) => ApplyFilter();
    partial void OnExpiringOnlyChanged(bool value) => ApplyFilter();

    public void Refresh()
    {
        var db = _main.Db;
        _all = db?.GetDocuments() ?? new();
        AllFolders = db?.GetDocumentFolders() ?? new List<DocumentFolder>();
        var pairs = db?.GetOrderDocuments() ?? new();
        _ordersByDoc = pairs.GroupBy(p => p.DocumentId).ToDictionary(g => g.Key, g => g.Select(p => p.OrderId).ToList());
        _docsByOrder = pairs.GroupBy(p => p.OrderId).ToDictionary(g => g.Key, g => g.Select(p => p.DocumentId).ToList());

        var keepFolder = SelectedFolder?.Folder?.Id;
        var keepAll = SelectedFolder?.IsAll ?? true;
        var rows = new List<FolderRow> { new(null, _all.Count) };
        rows.AddRange(AllFolders.Select(f => new FolderRow(f, _all.Count(d => d.FolderId == f.Id))));
        _refreshing = true;
        try
        {
            MainViewModel.Reset(Folders, rows);
            SelectedFolder = keepAll ? rows[0] : rows.FirstOrDefault(r => r.Folder?.Id == keepFolder) ?? rows[0];
        }
        finally { _refreshing = false; }

        var today = MainViewModel.Today;
        var expiring = _all.Where(d => d.IsExpired(today) || d.ExpiresSoon(today)).OrderBy(d => d.ExpiresAt).Select(Row).ToList();
        MainViewModel.Reset(Expiring, expiring);
        HasExpiring = expiring.Count > 0;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var keep = SelectedDocument?.Document.Id;
        var today = MainViewModel.Today;
        var q = Search.Trim();
        IEnumerable<DocumentInfo> docs = _all;
        if (SelectedFolder?.Folder is { } f) docs = docs.Where(d => d.FolderId == f.Id);
        if (ExpiringOnly) docs = docs.Where(d => d.IsExpired(today) || d.ExpiresSoon(today));
        var rows = docs.Select(Row).Where(r => q.Length == 0
            || r.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || r.FolderName.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || (r.Document.Note?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false)
            || r.Document.Elements.Any(e => e.Name?.Contains(q, StringComparison.CurrentCultureIgnoreCase) == true || e.FmCode == q)
            || r.OrdersText.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        MainViewModel.Reset(Documents, rows);
        SelectedDocument = rows.FirstOrDefault(r => r.Document.Id == keep);
    }

    public DocumentRow Row(DocumentInfo d)
    {
        var folder = AllFolders.FirstOrDefault(f => f.Id == d.FolderId)?.Name ?? "";
        var orders = _ordersByDoc.TryGetValue(d.Id, out var ids)
            ? ids.Select(id => _main.AllOrders.FirstOrDefault(o => o.Id == id)).OfType<WorkOrder>().ToList()
            : new List<WorkOrder>();
        return new DocumentRow(d, folder, orders, MainViewModel.Today);
    }

    public IEnumerable<DocumentRow> ForElement(string guid) =>
        _all.Where(d => d.IsLinkedTo(guid)).Select(Row);

    public List<DocumentInfo> ForOrder(long orderId) =>
        _docsByOrder.TryGetValue(orderId, out var ids) ? ids.Select(id => _all.FirstOrDefault(d => d.Id == id)).OfType<DocumentInfo>().ToList() : new();

    public string? FullPath(DocumentInfo d) => Library?.FullPath(d);

    public void Select(long documentId)
    {
        Search = "";
        ExpiringOnly = false;
        SelectedFolder = Folders.FirstOrDefault();
        SelectedDocument = Documents.FirstOrDefault(r => r.Document.Id == documentId);
    }

    /// <summary>Saves a changed document (folder, expiry, note, elements) and refreshes everything.</summary>
    public void Save(DocumentInfo d)
    {
        _main.Db?.SaveDocument(d);
        _main.NotifyChanged();
    }

    public int LinkElements(DocumentInfo d, IEnumerable<OrderElement> elements)
    {
        int added = 0;
        foreach (var e in elements)
            if (!string.IsNullOrEmpty(e.Guid) && !d.IsLinkedTo(e.Guid)) { d.Elements.Add(e.Clone()); added++; }
        if (added > 0) Save(d);
        return added;
    }
}
