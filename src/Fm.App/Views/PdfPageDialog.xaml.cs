using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Fm.Drawings;

namespace Fm.App.Views;

/// <summary>Chooses the page of a PDF that is the floor plan.</summary>
public partial class PdfPageDialog : Window
{
    public sealed record PageRow(int Index, BitmapSource Picture)
    {
        public string Text => $"Page {Index + 1}";
    }

    private readonly ObservableCollection<PageRow> _pages = new();
    private bool _closed;

    /// <summary>The chosen page, from 0.</summary>
    public int Page { get; private set; }

    public PdfPageDialog(string file)
    {
        InitializeComponent();
        PageList.ItemsSource = _pages;
        Closed += (_, _) => _closed = true;
        _ = LoadAsync(file);
    }

    /// <summary>The pictures appear one by one; a page can be chosen before all of them are there.</summary>
    private async Task LoadAsync(string file)
    {
        try
        {
            await Task.Run(() =>
            {
                int i = 0;
                foreach (var p in PdfPlan.Previews(file))
                {
                    if (_closed) return;
                    var row = new PageRow(i++, ModelView.ToBitmap(p));
                    Dispatcher.BeginInvoke(() =>
                    {
                        _pages.Add(row);
                        if (_pages.Count == 1) PageList.SelectedIndex = 0;
                    });
                }
            });
        }
        catch (Exception ex)
        {
            if (!_closed) Ui.Show(this, ex.Message, "PDF", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void PageList_SelectionChanged(object sender, SelectionChangedEventArgs e) => AddButton.IsEnabled = PageList.SelectedItem is not null;

    private void PageList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: PageRow }) Accept();
    }

    private void Add_Click(object sender, RoutedEventArgs e) => Accept();

    private void Accept()
    {
        if (PageList.SelectedItem is not PageRow row) return;
        Page = row.Index;
        DialogResult = true;
    }
}
