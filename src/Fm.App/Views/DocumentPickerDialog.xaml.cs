using System.Windows;
using System.Windows.Controls;
using Fm.App.ViewModels;
using Fm.Core;

namespace Fm.App.Views;

/// <summary>Chooses one or more documents (to link them to an element or attach them to an order); can also add a new file.</summary>
public partial class DocumentPickerDialog : Window
{
    private sealed record FolderChoice(string Name, long? Id);

    private readonly MainViewModel _vm;
    private readonly HashSet<long> _exclude;
    private readonly Func<DocumentFolder>? _newFileFolder;
    private readonly string? _newFilePrefix;
    private readonly HashSet<long> _checked = new();
    private bool _applying;

    public List<DocumentInfo> Result { get; } = new();

    /// <param name="exclude">Documents already linked (not offered again).</param>
    /// <param name="newFileFolder">Folder for "Add new file…" (null = the folder chosen in the list, or Other).</param>
    /// <param name="newFilePrefix">Prefix for the names of new files (e.g. "#12 ").</param>
    public DocumentPickerDialog(MainViewModel vm, string header, IEnumerable<long>? exclude = null,
        Func<DocumentFolder>? newFileFolder = null, string? newFilePrefix = null, string okText = "Link")
    {
        InitializeComponent();
        _vm = vm;
        _exclude = exclude?.ToHashSet() ?? new();
        _newFileFolder = newFileFolder;
        _newFilePrefix = newFilePrefix;
        HeaderText.Text = header;
        OkButton.Content = okText;
        FolderBox.ItemsSource = new[] { new FolderChoice("All folders", null) }
            .Concat(vm.Documents.AllFolders.Select(f => new FolderChoice(f.Name, f.Id))).ToList();
        FolderBox.SelectedIndex = 0;
        Apply();
    }

    private void Apply()
    {
        _applying = true;
        try
        {
            var q = SearchBox.Text.Trim();
            var folder = (FolderBox.SelectedItem as FolderChoice)?.Id;
            var today = MainViewModel.Today;
            var rows = _vm.Documents.AllDocuments
                .Where(d => !_exclude.Contains(d.Id) && (folder is null || d.FolderId == folder))
                .Select(d => new DocumentRow(d, _vm.Documents.AllFolders.FirstOrDefault(f => f.Id == d.FolderId)?.Name ?? "", Array.Empty<WorkOrder>(), today))
                .Where(r => q.Length == 0 || r.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                                          || r.FolderName.Contains(q, StringComparison.CurrentCultureIgnoreCase))
                .OrderByDescending(r => r.AddedAt).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            List.ItemsSource = rows;
            foreach (var r in rows.Where(r => _checked.Contains(r.Document.Id))) List.SelectedItems.Add(r);
            EmptyText.Visibility = _vm.Documents.AllDocuments.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _applying = false; }
        UpdateCount();
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsInitialized && FolderBox.ItemsSource is not null) Apply();
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applying) return;
        foreach (DocumentRow r in e.AddedItems) _checked.Add(r.Document.Id);
        foreach (DocumentRow r in e.RemovedItems) _checked.Remove(r.Document.Id);
        UpdateCount();
    }

    private void UpdateCount()
    {
        CountText.Text = _checked.Count == 0 ? "" : $"{_checked.Count} selected";
        OkButton.IsEnabled = _checked.Count > 0;
    }

    private void AddFile_Click(object sender, RoutedEventArgs e)
    {
        if (DocumentUi.ChooseFiles(this) is not { } files || _vm.Documents.Library is not { } lib) return;
        var folder = _newFileFolder?.Invoke()
                     ?? ((FolderBox.SelectedItem as FolderChoice)?.Id is { } id ? _vm.Documents.AllFolders.FirstOrDefault(f => f.Id == id) : null)
                     ?? lib.OtherFolder();
        AddFiles(files, folder);
    }

    /// <summary>Adds files and checks them in the list (also used by tests).</summary>
    internal void AddFiles(IEnumerable<string> files, DocumentFolder folder)
    {
        foreach (var d in DocumentUi.AddFiles(this, _vm, files, folder, _newFilePrefix))
        {
            _exclude.Remove(d.Id);
            _checked.Add(d.Id);
        }
        SearchBox.Text = "";
        Apply();
    }

    internal void Check(long documentId)
    {
        _checked.Add(documentId);
        Apply();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Result.Clear();
        Result.AddRange(_vm.Documents.AllDocuments.Where(d => _checked.Contains(d.Id)));
        if (Result.Count == 0) return;
        DialogResult = true;
    }
}
