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
        StatusText = IsExpired ? "Expired" : ExpiresSoon ? (d.ExpiresAt!.Value.Date - today.Date).Days switch { 0 => "Today", 1 => "1 day", var n => $"{n} days" } : "";
    }

    public DocumentInfo Document { get; }
    public IReadOnlyList<WorkOrder> Orders { get; }
    public string Name => Document.Name;
    /// <summary>The folder's path ("Designs / HVAC").</summary>
    public string FolderName { get; }
    /// <summary>The folder's own name ("HVAC"); the path is its tooltip.</summary>
    public string FolderLeaf => FolderName[(FolderName.LastIndexOf(" / ", StringComparison.Ordinal) is var i and >= 0 ? i + 3 : 0)..];
    public DateTime AddedAt => Document.AddedAt;
    public DateTime? ExpiresAt => Document.ExpiresAt;
    public bool IsExpired { get; }
    public bool ExpiresSoon { get; }
    public string StatusText { get; }
    /// <summary>"PDF", "DOC", "XLS", "DWG", "IMG", "ZIP" or "FILE".</summary>
    public string FileKind => Fm.App.Views.DocumentUi.Kind(Document.Name);
    public string AddedText => Look.Date(AddedAt);
    public string ExpiresText => Look.Date(ExpiresAt);
    public int ElementCount => Document.Elements.Count;
    public string ElementsText => ElementCount == 0 ? "" : ElementCount.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public string OrderCountText => Orders.Count == 0 ? "" : Orders.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public string OrdersText => string.Join(", ", Orders.Select(o => o.Number));
}

/// <summary>Which documents of the folder are shown.</summary>
public enum DocumentFilter { All, Expiring, Expired }

/// <summary>A folder in the folder tree ("All documents" has no folder).</summary>
public sealed partial class FolderNode : ObservableObject
{
    public FolderNode(DocumentFolder? f, int count, string path)
    {
        Folder = f;
        Count = count;
        Path = path;
    }

    public DocumentFolder? Folder { get; }
    /// <summary>Documents directly in this folder.</summary>
    public int Count { get; }
    public string Name => Folder?.Name ?? "All documents";
    /// <summary>"Designs / HVAC".</summary>
    public string Path { get; }
    public bool IsAll => Folder is null;
    public string CountText => Count == 0 ? "" : Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public FolderNode? Parent { get; set; }
    public ObservableCollection<FolderNode> Children { get; } = new();

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isDropTarget;

    /// <summary>True for this folder and every folder inside it.</summary>
    public bool Contains(FolderNode other)
    {
        for (var n = other; n is not null; n = n.Parent) if (ReferenceEquals(n, this)) return true;
        return false;
    }
}

/// <summary>A folder in a drop-down: its path, indented.</summary>
public sealed record FolderOption(DocumentFolder Folder, string Path, int Depth)
{
    public string Indented => new string(' ', Depth * 4) + Folder.Name;
    public override string ToString() => Path;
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

    /// <summary>All folders in tree order, "All documents" first (flat, for lookups).</summary>
    public ObservableCollection<FolderNode> Folders { get; } = new();
    /// <summary>The top of the tree: "All documents" and the top-level folders.</summary>
    public ObservableCollection<FolderNode> FolderTree { get; } = new();
    /// <summary>The folders in tree order, for drop-downs.</summary>
    public IReadOnlyList<FolderOption> FolderOptions { get; private set; } = Array.Empty<FolderOption>();
    private readonly HashSet<long> _expanded = new();
    private readonly Dictionary<long, string> _pathById = new();
    public ObservableCollection<DocumentRow> Documents { get; } = new();
    /// <summary>Expired documents and those expiring in the next 30 days (for the Overview).</summary>
    public ObservableCollection<DocumentRow> Expiring { get; } = new();

    [ObservableProperty] private FolderNode? _selectedFolder;
    [ObservableProperty] private DocumentRow? _selectedDocument;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private DocumentFilter _filter;
    [ObservableProperty] private int _countAll;
    [ObservableProperty] private int _countExpiring;
    [ObservableProperty] private int _countExpired;
    public bool ShowsAll => Filter == DocumentFilter.All;
    public bool ShowsExpiring => Filter == DocumentFilter.Expiring;
    public bool ShowsExpired => Filter == DocumentFilter.Expired;
    /// <summary>The folder column is only needed when documents of several folders are listed.</summary>
    public bool ShowsSeveralFolders => SelectedFolder?.Folder is null || Search.Trim().Length > 0;
    [ObservableProperty] private bool _hasExpiring;

    public IReadOnlyList<DocumentFolder> AllFolders { get; private set; } = Array.Empty<DocumentFolder>();
    public IReadOnlyList<DocumentInfo> AllDocuments => _all;
    public DocumentLibrary? Library => _main.Db is { } db ? new DocumentLibrary(db) : null;

    partial void OnSelectedFolderChanged(FolderNode? value)
    {
        if (value is not null)
        {
            value.IsSelected = true;
            for (var p = value.Parent; p is not null; p = p.Parent) p.IsExpanded = true;
        }
        if (!_refreshing) ApplyFilter();
    }

    public string PathOf(long folderId) => _pathById.TryGetValue(folderId, out var p) ? p : "";
    partial void OnSearchChanged(string value) => ApplyFilter();
    partial void OnFilterChanged(DocumentFilter value)
    {
        OnPropertyChanged(nameof(ShowsAll));
        OnPropertyChanged(nameof(ShowsExpiring));
        OnPropertyChanged(nameof(ShowsExpired));
        ApplyFilter();
    }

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
        foreach (var n in Folders.Where(n => n.Folder is not null))
            if (n.IsExpanded) _expanded.Add(n.Folder!.Id); else _expanded.Remove(n.Folder!.Id);

        _pathById.Clear();
        foreach (var f in AllFolders) _pathById[f.Id] = DocumentFolder.PathOf(f, AllFolders);
        var order = DocumentFolder.TreeOrder(AllFolders);
        FolderOptions = order.Select(x => new FolderOption(x.Folder, _pathById[x.Folder.Id], x.Depth)).ToList();

        var all = new FolderNode(null, _all.Count, "All documents");
        var flat = new List<FolderNode> { all };
        var nodes = new Dictionary<long, FolderNode>();
        var top = new List<FolderNode> { all };
        foreach (var (f, _) in order)
        {
            var node = new FolderNode(f, _all.Count(d => d.FolderId == f.Id), _pathById[f.Id]) { IsExpanded = _expanded.Contains(f.Id) };
            nodes[f.Id] = node;
            flat.Add(node);
            if (f.ParentId is { } pid && nodes.TryGetValue(pid, out var parent))
            {
                node.Parent = parent;
                parent.Children.Add(node);
            }
            else top.Add(node);
        }
        _refreshing = true;
        try
        {
            MainViewModel.Reset(Folders, flat);
            MainViewModel.Reset(FolderTree, top);
            SelectedFolder = keepAll || keepFolder is null || !nodes.TryGetValue(keepFolder.Value, out var kept) ? all : kept;
        }
        finally { _refreshing = false; }
        OnPropertyChanged(nameof(FolderOptions));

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
        // A folder shows only its own documents (as in Explorer); a search looks in all folders
        if (SelectedFolder?.Folder is { } f && q.Length == 0) docs = docs.Where(d => d.FolderId == f.Id);
        var found = docs.Select(Row).Where(r => q.Length == 0
            || r.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || r.FolderName.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || (r.Document.Note?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false)
            || r.Document.Elements.Any(e => e.Name?.Contains(q, StringComparison.CurrentCultureIgnoreCase) == true || e.FmCode == q)
            || r.OrdersText.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        CountAll = found.Count;
        CountExpiring = found.Count(r => r.ExpiresSoon);
        CountExpired = found.Count(r => r.IsExpired);
        var rows = found.Where(r => Filter switch { DocumentFilter.Expiring => r.ExpiresSoon, DocumentFilter.Expired => r.IsExpired, _ => true }).ToList();
        OnPropertyChanged(nameof(ShowsSeveralFolders));
        MainViewModel.Reset(Documents, rows);
        SelectedDocument = rows.FirstOrDefault(r => r.Document.Id == keep);
    }

    public DocumentRow Row(DocumentInfo d)
    {
        var folder = PathOf(d.FolderId);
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

    public void ShowAll()
    {
        Search = "";
        Filter = DocumentFilter.All;
        SelectedFolder = Folders.FirstOrDefault();
    }

    public void Select(long documentId)
    {
        ShowAll();
        SelectedDocument = Documents.FirstOrDefault(r => r.Document.Id == documentId);
    }

    /// <summary>Saves a changed document (folder, expiry, note, elements) and refreshes everything.</summary>
    public void Save(DocumentInfo d)
    {
        _main.Change($"Change document \"{d.Name}\"", () =>
        {
            _main.Db?.SaveDocument(d);
            _main.NotifyChanged();
        });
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
