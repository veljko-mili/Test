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

    private void UpdateHint() =>
        DropHint.Visibility = Vm is { Documents.Count: 0 } vm && vm.Search.Length == 0 && !vm.ExpiringOnly ? Visibility.Visible : Visibility.Collapsed;

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) { Ui.Show(Owner, ex.Message, "Documents", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    // ---------- Folders ----------
    private DocumentFolder? SelectedFolder => Vm?.SelectedFolder?.Folder;

    private void FolderList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RenameFolderButton.IsEnabled = SelectedFolder is { IsOther: false };
        DeleteFolderButton.IsEnabled = SelectedFolder is { IsOther: false };
        UpdateHint();
    }

    private void NewFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Main?.Db is not { } db) return;
        var dlg = new TextPromptDialog("New folder", "Folder name", "") { Owner = Owner };
        if (dlg.ShowDialog() != true) return;
        Try(() =>
        {
            var f = db.SaveDocumentFolder(new DocumentFolder { Name = dlg.Value });
            Main.NotifyChanged();
            Vm!.SelectedFolder = Vm.Folders.FirstOrDefault(r => r.Folder?.Id == f.Id);
        });
    }

    private void RenameFolder_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedFolder is not { IsOther: false } f || Vm?.Library is not { } lib) return;
        var dlg = new TextPromptDialog("Rename folder", "Folder name", f.Name) { Owner = Owner };
        if (dlg.ShowDialog() != true || dlg.Value == f.Name) return;
        Try(() => RenameFolder(f, dlg.Value));
    }

    internal void RenameFolder(DocumentFolder f, string name)
    {
        Vm!.Library!.RenameFolder(f, name);
        Main!.NotifyChanged();
    }

    private void FolderList_DoubleClick(object sender, MouseButtonEventArgs e) => RenameFolder_Click(sender, e);

    private void DeleteFolder_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedFolder is not { IsOther: false } f) return;
        var count = Vm!.AllDocuments.Count(d => d.FolderId == f.Id);
        var text = count == 0 ? $"Delete the folder \"{f.Name}\"?"
            : $"Delete the folder \"{f.Name}\"?\n\nIts {count} document(s) will be moved to \"{DocumentFolder.Other}\".";
        if (Ui.Show(Owner, text, "Delete folder", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Try(() => DeleteFolder(f));
    }

    internal void DeleteFolder(DocumentFolder f)
    {
        Vm!.Library!.DeleteFolder(f);
        Vm.SelectedFolder = Vm.Folders.FirstOrDefault();
        Main!.NotifyChanged();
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
        var added = DocumentUi.AddFiles(Owner, Main, files, TargetFolder(folder));
        if (added.Count > 0)
        {
            Vm!.Search = "";
            Vm.ExpiringOnly = false;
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

    private void FolderList_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        // The folder under the mouse, or the selected one
        var d = e.OriginalSource as DependencyObject;
        while (d is not null and not ListBoxItem) d = System.Windows.Media.VisualTreeHelper.GetParent(d);
        var folder = (d as ListBoxItem)?.DataContext is FolderRow { Folder: { } f } ? f : null;
        if (folder is not null) Vm!.SelectedFolder = Vm.Folders.FirstOrDefault(r => r.Folder?.Id == folder.Id);
        AddFiles(files, folder);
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
        Try(() =>
        {
            lib.Delete(r.Document, deleteFile: answer == MessageBoxResult.Yes);
            Main!.NotifyChanged();
        });
    }

    // ---------- Details ----------
    private void DocumentsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowDetails();

    private void ShowDetails()
    {
        var r = Selected;
        NoDocumentText.Visibility = r is null ? Visibility.Visible : Visibility.Collapsed;
        DetailPanel.Visibility = r is null ? Visibility.Collapsed : Visibility.Visible;
        if (r is null || Vm is null) return;
        _loading = true;
        try
        {
            var d = r.Document;
            DetailIcon.Text = r.Icon;
            DetailName.Text = d.Name;
            var path = Vm.FullPath(d);
            var size = path is not null && File.Exists(path) ? SizeText(new FileInfo(path).Length) : "file missing";
            DetailInfo.Text = $"Added {d.AddedAt:d} · {size}\n{d.Path}";
            DetailFolder.ItemsSource = Vm.AllFolders;
            DetailFolder.SelectedItem = Vm.AllFolders.FirstOrDefault(f => f.Id == d.FolderId);
            DetailExpires.SelectedDate = d.ExpiresAt;
            DetailStatus.Text = r.IsExpired ? $"⚠ Expired on {d.ExpiresAt:d}" : r.ExpiresSoon ? $"⚠ {r.StatusText} ({d.ExpiresAt:d})" : "";
            DetailStatus.Foreground = (System.Windows.Media.Brush)FindResource(r.IsExpired ? "RedBrush" : "OrangeBrush");
            DetailNote.Text = d.Note ?? "";
            DetailElements.ItemsSource = d.Elements.ToList();
            NoElementsText.Visibility = d.Elements.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowInModelButton.IsEnabled = d.Elements.Count > 0;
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
        if (_loading || Selected is not { } r || DetailFolder.SelectedItem is not DocumentFolder f || f.Id == r.Document.FolderId) return;
        Try(() => MoveTo(r.Document, f));
    }

    internal void MoveTo(DocumentInfo d, DocumentFolder f)
    {
        Vm!.Library!.Move(d, f);
        Main!.NotifyChanged();
    }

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

    // ---------- Work orders ----------
    private void Order_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkContentElement { Tag: WorkOrder o }) OpenOrderRequested?.Invoke(o);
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
        if (!ids.Contains(d.Id)) db.SetOrderDocuments(order.Id, ids.Append(d.Id));
        Main.NotifyChanged();
    }

    private void DetachOrder_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } r || sender is not FrameworkElement { Tag: WorkOrder o } || Main?.Db is not { } db) return;
        Try(() =>
        {
            db.SetOrderDocuments(o.Id, db.GetOrderDocumentIds(o.Id).Where(id => id != r.Document.Id));
            Main.NotifyChanged();
        });
    }
}
