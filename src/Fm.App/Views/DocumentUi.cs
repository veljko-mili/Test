using System.Diagnostics;
using System.IO;
using System.Windows;
using Fm.App.ViewModels;
using Fm.Core;
using Microsoft.Win32;

namespace Fm.App.Views;

/// <summary>Adding and opening document files (shared by the Documentation tab, the model and the order form).</summary>
internal static class DocumentUi
{
    /// <summary>The last file "opened" in test mode (nothing is started then).</summary>
    internal static string? LastOpened { get; set; }

    public static string[]? ChooseFiles(Window? owner)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Add documents",
            Multiselect = true,
            Filter = "All files|*.*|PDF|*.pdf|Word|*.doc;*.docx|Excel|*.xls;*.xlsx;*.csv|Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.heic|Drawings|*.dwg;*.dxf",
        };
        return dlg.ShowDialog(owner) == true ? dlg.FileNames : null;
    }

    /// <summary>
    /// Copies files into a folder of the project. For a name that is already in the folder it asks whether to replace it.
    /// Returns the documents that were added or replaced.
    /// </summary>
    public static List<DocumentInfo> AddFiles(Window? owner, MainViewModel vm, IEnumerable<string> files, DocumentFolder folder, string? namePrefix = null)
    {
        var result = new List<DocumentInfo>();
        if (vm.Documents.Library is not { } lib) return result;
        var errors = new List<string>();
        var list = files.ToList();
        vm.Change(() => result.Count == 1 ? $"Add document \"{result[0].Name}\"" : $"Add {result.Count} documents", () =>
        {
        foreach (var file in list)
        {
            if (Directory.Exists(file)) { errors.Add($"{Path.GetFileName(file)}: folders cannot be added, only files."); continue; }
            try
            {
                var (r, doc) = lib.Add(file, folder,
                    existing => Ui.Show(owner, $"\"{existing.Name}\" is already in the folder {folder.Name}.\n\nReplace it? Its links and expiry date are kept.",
                        "Replace document", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes,
                    namePrefix, MainViewModel.Today);
                if (r != AddDocumentResult.Skipped && doc is not null) result.Add(doc);
            }
            catch (Exception ex) { errors.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
        }
        vm.NotifyChanged();
        });
        if (errors.Count > 0)
            Ui.Show(owner, "Some files were not added:\n\n" + string.Join("\n", errors), "Documents", MessageBoxButton.OK, MessageBoxImage.Warning);
        return result;
    }

    public static void Open(Window? owner, MainViewModel vm, DocumentInfo d)
    {
        var path = vm.Documents.FullPath(d);
        if (path is null || !File.Exists(path))
        {
            Ui.Show(owner, $"The file of \"{d.Name}\" was not found:\n{path}", "Open document", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (Ui.TestMode) { LastOpened = path; return; }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Ui.Show(owner, ex.Message, "Open document", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    public static void ShowInFolder(MainViewModel vm, DocumentInfo d)
    {
        var path = vm.Documents.FullPath(d);
        if (path is null || Ui.TestMode) return;
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir)) Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception) { /* nothing to do */ }
    }

    /// <summary>The short name of a file type, shown as a coloured tag.</summary>
    public static string Kind(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".pdf" => "PDF",
        ".doc" or ".docx" or ".rtf" or ".odt" => "DOC",
        ".xls" or ".xlsx" or ".csv" or ".ods" => "XLS",
        ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".heic" or ".webp" => "IMG",
        ".dwg" or ".dxf" => "DWG",
        ".zip" or ".rar" or ".7z" => "ZIP",
        ".txt" => "TXT",
        _ => "FILE",
    };
}
