using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Fm.App.ViewModels;
using Fm.Core;

namespace Fm.App.Views;

/// <summary>The Documentation tab: folders, the list of documents and the details of the selected one.</summary>
public partial class DocumentsView : UserControl
{
    private bool _loading;

    public DocumentsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (Vm is { } vm) vm.Documents.CollectionChanged += (_, _) => UpdateHint();
            UpdateHint();
            ShowDetails();
        };
    }

    /// <summary>Elements selected on the Model tab (set by the main window).</summary>
    internal Func<List<OrderElement>>? ModelSelection { get; set; }
    internal event Action<List<string>>? ShowInModelRequested;
    internal event Action<WorkOrder>? OpenOrderRequested;

    private DocumentsViewModel? Vm => DataContext as DocumentsViewModel;
    private MainViewModel? Main => Vm?.Main;
    private Window? Owner => Window.GetWindow(this);
    private DocumentRow? Selected => Vm?.SelectedDocument;

    /// <summary>The area under the table where files can be dropped, and the folder column.</summary>
    private void UpdateHint()
    {
        DropHint.Visibility = Vm is { ShowsAll: true } vm && vm.Search.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        DropHintText.Text = $"Drop files here to add them to “{SelectedFolder?.Name ?? DocumentFolder.Other}”";
        FolderColumn.Visibility = Vm?.ShowsSeveralFolders != false ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowAll_Click(object sender, RoutedEventArgs e) => SetFilter(DocumentFilter.All);
    private void ShowExpiring_Click(object sender, RoutedEventArgs e) => SetFilter(DocumentFilter.Expiring);
    private void ShowExpired_Click(object sender, RoutedEventArgs e) => SetFilter(DocumentFilter.Expired);

    private void SetFilter(DocumentFilter f)
    {
        if (Vm is { } vm) vm.Filter = f;
        UpdateHint();
    }

    private void CloseDetails_Click(object sender, RoutedEventArgs e) => DocumentsGrid.UnselectAll();
    private void More_Click(object sender, RoutedEventArgs e) => Look.OpenMenu(sender);

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) { Ui.Show(Owner, ex.Message, "Documents", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    // ---------- Folders ----------
    private FolderNode? SelectedNode => Vm?.SelectedFolder;
    private DocumentFolder? SelectedFolder => SelectedNode?.Folder;

    private void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is FolderNode n && Vm is { } vm && !ReferenceEquals(vm.SelectedFolder, n)) vm.SelectedFolder = n;
        UpdateHint();
    }

    /// <summary>A right click selects the folder under the mouse first, as in Explorer.</summary>
    private void FolderTree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (NodeAt(e.OriginalSource) is { } n && Vm is { } vm) vm.SelectedFolder = n;
    }

    private void FolderMenu_Opened(object sender, RoutedEventArgs e)
    {
        var f = SelectedFolder;
        NewFolderItem.Header = f is null ? "New folder" : $"New folder in \"{f.Name}\"";
        RenameFolderItem.IsEnabled = f is { IsOther: false };
        DeleteFolderItem.IsEnabled = f is { IsOther: false };
    }

    /// <summary>F2 renames and Delete deletes the selected folder, as in Explorer.</summary>
    private void FolderTree_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F2) { RenameFolder_Click(sender, e); e.Handled = true; }
        else if (e.Key == Key.Delete) { DeleteFolder_Click(sender, e); e.Handled = true; }
    }

    private void NewFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Main?.Db is null || Vm?.Library is null) return;
        var parent = SelectedFolder;
        var dlg = new TextPromptDialog("New folder", parent is null ? "Folder name" : $"New folder in \"{parent.Name}\"", "") { Owner = Owner };
        if (dlg.ShowDialog() != true) return;
        Try(() => CreateFolder(dlg.Value, parent));
    }

    internal DocumentFolder CreateFolder(string name, DocumentFolder? parent)
    {
        if (parent is not null && Vm!.Folders.FirstOrDefault(n => n.Folder?.Id == parent.Id) is { } pn) pn.IsExpanded = true;
        DocumentFolder f = null!;
        Main!.Change($"New folder \"{name}\"", () => { f = Vm!.Library!.CreateFolder(name, parent); Main.NotifyChanged(); });
        Vm.SelectedFolder = Vm.Folders.FirstOrDefault(r => r.Folder?.Id == f.Id);
        return f;
    }

    private void RenameFolder_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedFolder is not { IsOther: false } f || Vm?.Library is null) return;
        var dlg = new TextPromptDialog("Rename folder", "Folder name", f.Name) { Owner = Owner };
        if (dlg.ShowDialog() != true || dlg.Value == f.Name) return;
        Try(() => RenameFolder(f, dlg.Value));
    }

    internal void RenameFolder(DocumentFolder f, string name)
    {
        Main!.Change($"Rename folder \"{f.Name}\"", () => { Vm!.Library!.RenameFolder(f, name); Main.NotifyChanged(); });
    }

    private void DeleteFolder_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedFolder is not { IsOther: false } f || Main?.Db is not { } db) return;
        var ids = db.SubtreeIds(f.Id).ToHashSet();
        var count = Vm!.AllDocuments.Count(d => ids.Contains(d.FolderId));
        var subs = ids.Count - 1;
        var text = $"Delete the folder \"{f.Name}\"" + (subs > 0 ? $" and its {Look.Count(subs, "sub-folder")}" : "") + "?"
                   + (count > 0 ? $"\n\n{Look.Count(count, "document")} in it will be moved to \"{DocumentFolder.Other}\"." : "");
        if (Ui.Show(Owner, text, "Delete folder", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Try(() => DeleteFolder(f));
    }

    internal void DeleteFolder(DocumentFolder f)
    {
        Main!.Change($"Delete folder \"{f.Name}\"", () =>
        {
            Vm!.Library!.DeleteFolder(f);
            Vm.SelectedFolder = Vm.Folders.FirstOrDefault();
            Main.NotifyChanged();
        });
    }

    /// <summary>Moves a folder into another one (or to the top when <paramref name="parent"/> is null).</summary>
    internal void MoveFolder(DocumentFolder f, DocumentFolder? parent)
    {
        Main!.Change($"Move folder \"{f.Name}\"", () => Vm!.Library!.MoveFolder(f, parent));
        if (parent is not null && Vm.Folders.FirstOrDefault(n => n.Folder?.Id == parent.Id) is { } pn) pn.IsExpanded = true;
        Main!.NotifyChanged();
        Vm.SelectedFolder = Vm.Folders.FirstOrDefault(n => n.Folder?.Id == f.Id);
    }

    /// <summary>Moves documents into a folder; for a name already there it asks whether to replace it.</summary>
    internal int MoveDocuments(IEnumerable<long> ids, DocumentFolder to)
    {
        if (Vm?.Library is not { } lib) return 0;
        var toMove = Vm.AllDocuments.Where(d => ids.Contains(d.Id) && d.FolderId != to.Id).ToList();
        int moved = 0;
        var errors = new List<string>();
        Main!.Change(toMove.Count == 1 ? $"Move \"{toMove[0].Name}\"" : $"Move {toMove.Count} documents", () =>
        {
        foreach (var d in toMove)
        {
            try
            {
                if (lib.MoveDocument(d, to, existing => Ui.Show(Owner,
                        $"\"{existing.Name}\" is already in the folder {Vm.PathOf(to.Id)}.\n\nReplace it with the one you are moving?",
                        "Replace document", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes))
                    moved++;
            }
            catch (Exception ex) { errors.Add($"{d.Name}: {ex.Message}"); }
        }
        Main.NotifyChanged();
        });
        if (errors.Count > 0)
            Ui.Show(Owner, "Some documents were not moved:\n\n" + string.Join("\n", errors), "Documents", MessageBoxButton.OK, MessageBoxImage.Warning);
        return moved;
    }

    // ---------- Dragging ----------
    private const string DocumentsFormat = "FmMaintenance.Documents";
    private const string FolderFormat = "FmMaintenance.Folder";
    private Point? _dragStart;
    private FolderNode? _dragNode;
    private DataGridRow? _pendingRow;
    private FolderNode? _dropNode;

    private static FolderNode? NodeAt(object source)
    {
        var d = source as DependencyObject;
        while (d is not null and not TreeViewItem)
            d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return (d as TreeViewItem)?.DataContext as FolderNode;
    }

    private static bool Moved(Point start, Point now) =>
        Math.Abs(now.X - start.X) >= SystemParameters.MinimumHorizontalDragDistance
        || Math.Abs(now.Y - start.Y) >= SystemParameters.MinimumVerticalDragDistance;

    private void FolderTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(FolderTree);
        _dragNode = NodeAt(e.OriginalSource);
    }

    private void FolderTree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragStart is not { } start || _dragNode is not { Folder: { IsOther: false } f }) return;
        if (!Moved(start, e.GetPosition(FolderTree))) return;
        _dragStart = null;
        DragDrop.DoDragDrop(FolderTree, new DataObject(FolderFormat, f.Id), DragDropEffects.Move);
        SetDropNode(null);
    }

    /// <summary>Several selected rows can be dragged: a press on one of them must not select only that row yet.</summary>
    private void Grid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(DocumentsGrid);
        _pendingRow = null;
        var row = RowAt(e.OriginalSource);
        if (row is { IsSelected: true } && DocumentsGrid.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None && e.ClickCount == 1)
        {
            _pendingRow = row;
            e.Handled = true;
        }
    }

    private void Grid_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragStart is not { } start || !Moved(start, e.GetPosition(DocumentsGrid))) return;
        if (RowAt(e.OriginalSource) is null && _pendingRow is null) return;
        var ids = DocumentsGrid.SelectedItems.OfType<DocumentRow>().Select(r => r.Document.Id).ToArray();
        if (ids.Length == 0) return;
        _dragStart = null;
        _pendingRow = null;
        DragDrop.DoDragDrop(DocumentsGrid, new DataObject(DocumentsFormat, ids), DragDropEffects.Move);
        SetDropNode(null);
    }

    private void Grid_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Pressed on one of several selected rows and released without dragging: now select only that row
        if (_pendingRow is { DataContext: DocumentRow r })
        {
            DocumentsGrid.SelectedItems.Clear();
            DocumentsGrid.SelectedItem = r;
        }
        _pendingRow = null;
        _dragStart = null;
    }

    private static DataGridRow? RowAt(object source)
    {
        var d = source as DependencyObject;
        while (d is not null and not DataGridRow)
            d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as DataGridRow;
    }

    /// <summary>What a drop on a folder of the tree would do (None when it is not allowed).</summary>
    private DragDropEffects DropEffect(IDataObject data, FolderNode? node)
    {
        if (node is null || Main?.Db is null) return DragDropEffects.None;
        if (data.GetDataPresent(DataFormats.FileDrop)) return DragDropEffects.Copy;
        if (data.GetData(DocumentsFormat) is long[]) return node.IsAll ? DragDropEffects.None : DragDropEffects.Move;
        if (data.GetData(FolderFormat) is long id)
        {
            var dragged = Vm!.Folders.FirstOrDefault(n => n.Folder?.Id == id);
            if (dragged is null || dragged.Contains(node)) return DragDropEffects.None; // not into itself or its own sub-folder
            if (dragged.Folder!.ParentId == node.Folder?.Id) return DragDropEffects.None; // already there
            return DragDropEffects.Move;
        }
        return DragDropEffects.None;
    }

    private void SetDropNode(FolderNode? node)
    {
        if (ReferenceEquals(_dropNode, node)) return;
        if (_dropNode is not null) _dropNode.IsDropTarget = false;
        _dropNode = node;
        if (node is not null) node.IsDropTarget = true;
    }

    private void FolderTree_DragOver(object sender, DragEventArgs e)
    {
        var node = NodeAt(e.OriginalSource);
        e.Effects = DropEffect(e.Data, node);
        SetDropNode(e.Effects == DragDropEffects.None ? null : node);
        e.Handled = true;
    }

    private void FolderTree_DragLeave(object sender, DragEventArgs e) => SetDropNode(null);

    private void FolderTree_Drop(object sender, DragEventArgs e)
    {
        var node = NodeAt(e.OriginalSource);
        SetDropNode(null);
        e.Handled = true;
        if (node is null || DropEffect(e.Data, node) == DragDropEffects.None) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            // Dropped on "All documents": they go to Other, as with no folder chosen
            var to = node.Folder ?? Vm!.Library!.OtherFolder();
            AddFiles(files, to);
        }
        else if (e.Data.GetData(DocumentsFormat) is long[] ids && node.Folder is { } to) MoveDocuments(ids, to);
        else if (e.Data.GetData(FolderFormat) is long id && Vm!.AllFolders.FirstOrDefault(f => f.Id == id) is { } f)
            Try(() => MoveFolder(f, node.Folder));
    }

    // ---------- Adding files ----------
    /// <summary>The folder new files go to: the selected one, or Other when all documents are shown.</summary>
    private DocumentFolder TargetFolder(DocumentFolder? dropped = null) => dropped ?? SelectedFolder ?? Vm!.Library!.OtherFolder();

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        if (Main?.Db is null) return;
        if (DocumentUi.ChooseFiles(Owner) is { } files) AddFiles(files);
    }

    /// <summary>Copies files into the project and selects the last one (also used by tests).</summary>
    internal List<DocumentInfo> AddFiles(IEnumerable<string> files, DocumentFolder? folder = null)
    {
        if (Main?.Db is null) return new();
        var target = TargetFolder(folder);
        var added = DocumentUi.AddFiles(Owner, Main, files, target);
        if (added.Count > 0)
        {
            // Show the folder they went to (unless all documents are shown)
            if (Vm!.SelectedFolder is { IsAll: false } sel && sel.Folder!.Id != target.Id
                && Vm.Folders.FirstOrDefault(n => n.Folder?.Id == target.Id) is { } tn) Vm.SelectedFolder = tn;
            Vm.Search = "";
            Vm.Filter = DocumentFilter.All;
            Vm.SelectedDocument = Vm.Documents.FirstOrDefault(r => r.Document.Id == added[^1].Id);
            if (Vm.SelectedDocument is { } row) DocumentsGrid.ScrollIntoView(row);
        }
        return added;
    }

    private void Files_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && Main?.Db is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Grid_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddFiles(files);
        e.Handled = true;
    }

    // ---------- Opening ----------
    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } r && Main is { } m) DocumentUi.Open(Owner, m, r.Document);
    }

    private void Grid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        var d = e.OriginalSource as DependencyObject;
        while (d is not null and not DataGridRow and not System.Windows.Controls.Primitives.DataGridColumnHeader)
            d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        if (d is DataGridRow) Open_Click(sender, e);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } r && Main is { } m) DocumentUi.ShowInFolder(m, r.Document);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } r || Vm?.Library is not { } lib) return;
        var links = r.Document.Elements.Count + r.Orders.Count;
        var answer = Ui.Show(Owner,
            $"Delete \"{r.Name}\" from the documents?" + (links > 0 ? " Its links to model elements and work orders are removed too." : "") +
            "\n\nAlso delete the file from the disk?\n\nYes – delete the file too\nNo – keep the file in the project folder",
            "Delete document", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel) return;
        Try(() => Main!.Change($"Delete \"{r.Name}\"", () =>
        {
            lib.Delete(r.Document, deleteFile: answer == MessageBoxResult.Yes);
            Main.NotifyChanged();
        }));
    }

    // ---------- Details ----------
    private void DocumentsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowDetails();

    private void ShowDetails()
    {
        var r = Selected;
        DetailPanel.Visibility = r is null ? Visibility.Collapsed : Visibility.Visible;
        if (r is null || Vm is null) return;
        _loading = true;
        try
        {
            var d = r.Document;
            DetailIcon.DataContext = r;
            DetailStatus.DataContext = r;
            ClearExpiryButton.Visibility = d.ExpiresAt is null ? Visibility.Collapsed : Visibility.Visible;
            DetailName.Text = d.Name;
            var path = Vm.FullPath(d);
            var size = path is not null && File.Exists(path) ? SizeText(new FileInfo(path).Length) : "file missing";
            DetailInfo.Text = $"{size} · Added {Look.Date(d.AddedAt)}";
            DetailInfo.ToolTip = d.Path;
            DetailFolder.ItemsSource = Vm.FolderOptions;
            DetailFolder.SelectedItem = Vm.FolderOptions.FirstOrDefault(o => o.Folder.Id == d.FolderId);
            DetailExpires.SelectedDate = d.ExpiresAt;
            DetailNote.Text = d.Note ?? "";
            DetailElements.ItemsSource = d.Elements.ToList();
            NoElementsText.Visibility = d.Elements.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowInModelButton.Visibility = d.Elements.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            DetailOrders.ItemsSource = r.Orders;
            NoOrdersText.Visibility = r.Orders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _loading = false; }
    }

    private static string SizeText(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes / (1024.0 * 1024):0.0} MB",
    };

    private void DetailFolder_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || Selected is not { } r || DetailFolder.SelectedItem is not FolderOption o || o.Folder.Id == r.Document.FolderId) return;
        MoveDocuments(new[] { r.Document.Id }, o.Folder);
        ShowDetails(); // shows the old folder again when the move was not done
    }

    internal void MoveTo(DocumentInfo d, DocumentFolder f) => MoveDocuments(new[] { d.Id }, f);

    private void DetailExpires_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || Selected is not { } r) return;
        SetExpiry(r.Document, DetailExpires.SelectedDate);
    }

    private void ClearExpiry_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } r) SetExpiry(r.Document, null);
    }

    internal void SetExpiry(DocumentInfo d, DateTime? date)
    {
        if (d.ExpiresAt?.Date == date?.Date) return;
        d.ExpiresAt = date?.Date;
        Try(() => Vm!.Save(d));
    }

    private void DetailNote_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading || Selected is not { } r) return;
        var note = DetailNote.Text.Trim();
        if ((r.Document.Note ?? "") == note) return;
        r.Document.Note = note.Length == 0 ? null : note;
        Try(() => Vm!.Save(r.Document));
    }

    // ---------- Model elements ----------
    private void LinkSelected_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } r) return;
        var elements = ModelSelection?.Invoke() ?? new();
        if (elements.Count == 0)
        {
            Ui.Show(Owner, "Select elements on the Model tab first (click, Ctrl+click or a selection box), then come back and link them.",
                "Link elements", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Try(() => Vm!.LinkElements(r.Document, elements));
    }

    private void RemoveElement_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } r || sender is not FrameworkElement { Tag: OrderElement el }) return;
        r.Document.Elements.RemoveAll(x => x.Guid == el.Guid);
        Try(() => Vm!.Save(r.Document));
    }

    private void ShowInModel_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { Document.Elements.Count: > 0 } r) ShowInModelRequested?.Invoke(r.Document.Elements.Select(x => x.Guid).ToList());
    }

    private void Element_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OrderElement el }) ShowInModelRequested?.Invoke(new List<string> { el.Guid });
    }

    // ---------- Work orders ----------
    private void Order_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: WorkOrder o }) OpenOrderRequested?.Invoke(o);
    }

    private void AttachToOrder_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } r || Main is null) return;
        var dlg = new OrderPickerDialog(Main.AllOrders.Where(o => r.Orders.All(x => x.Id != o.Id)).ToList(), $"Attach \"{r.Name}\" to:") { Owner = Owner };
        if (dlg.ShowDialog() != true || dlg.Result is not { } order) return;
        Try(() => AttachToOrder(r.Document, order));
    }

    internal void AttachToOrder(DocumentInfo d, WorkOrder order)
    {
        var db = Main!.Db!;
        var ids = db.GetOrderDocumentIds(order.Id);
        Main.Change($"Attach \"{d.Name}\" to work order {order.Number}", () =>
        {
            if (!ids.Contains(d.Id)) db.SetOrderDocuments(order.Id, ids.Append(d.Id));
            Main.NotifyChanged();
        });
    }

    private void DetachOrder_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } r || sender is not FrameworkElement { Tag: WorkOrder o } || Main?.Db is not { } db) return;
        Try(() => Main.Change($"Detach \"{r.Name}\" from work order {o.Number}", () =>
        {
            db.SetOrderDocuments(o.Id, db.GetOrderDocumentIds(o.Id).Where(id => id != r.Document.Id));
            Main.NotifyChanged();
        }));
    }
}
