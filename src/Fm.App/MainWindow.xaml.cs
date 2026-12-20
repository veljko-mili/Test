using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Fm.App.ViewModels;
using Fm.App.Views;
using Fm.Core;
using Microsoft.Win32;

namespace Fm.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        ModelView.Attach(_vm);
        ModelView.OpenOrderRequested += o => EditOrder(o);
        ModelView.NewOrderRequested += o => EditOrder(o);
        ModelView.OpenDocumentRequested += ShowDocument;
        DocumentsView.ModelSelection = () => ModelView.SelectedOrderElements();
        DocumentsView.ShowInModelRequested += ShowInModel;
        DocumentsView.OpenOrderRequested += o => EditOrder(o);
        Loaded += (_, _) => RefreshStartScreen();
        Closed += (_, _) => _vm.CloseProject();
        PreviewKeyDown += Window_PreviewKeyDown;
        PreviewKeyUp += (_, e) =>
        {
            if (ReferenceEquals(Tabs.SelectedItem, ModelTab) && ModelView.HandleAltKey(e, down: false)) e.Handled = true;
        };
    }

    /// <summary>Space in the model tab zooms to the selection (or shows the whole model), unless you are typing.</summary>
    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        // Alt with the mouse over the 3D view: walk through the building (see ModelView.Walk.cs)
        if (ReferenceEquals(Tabs.SelectedItem, ModelTab)
            && (ModelView.HandleAltKey(e, down: true) || ModelView.HandleWalkKey(e.Key)))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == System.Windows.Input.Key.Escape && ReferenceEquals(Tabs.SelectedItem, ModelTab) && ModelView.HandleEscape())
        {
            e.Handled = true;
            return;
        }
        if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None) return;
        if (!ReferenceEquals(Tabs.SelectedItem, ModelTab)) return;
        if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase
            or System.Windows.Controls.PasswordBox
            or System.Windows.Controls.ComboBox { IsEditable: true }) return;
        if (e.Key == System.Windows.Input.Key.Space) ModelView.FitSmart();
        else if (!ModelView.HandleKey(e.Key)) return;
        e.Handled = true;
    }

    internal MainViewModel ViewModel => _vm;

    // ---------- Start screen ----------
    internal IReadOnlyList<ProjectCard> StartCards { get; private set; } = Array.Empty<ProjectCard>();

    /// <summary>Shows the project cards; the numbers and pictures are read in the background.</summary>
    internal void RefreshStartScreen()
    {
        var cards = AppSettings.RecentProjects.Items.Select(p => new ProjectCard(p)).ToList();
        StartCards = cards;
        ProjectCards.ItemsSource = cards;
        NoProjectsText.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var today = MainViewModel.Today;
        foreach (var card in cards)
            _ = Task.Run(() => card.LoadDetails(today, a => Dispatcher.BeginInvoke(a)));
    }

    private void ProjectCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<ButtonBase>(d) is not null) return; // the star
        if (sender is not FrameworkElement { Tag: ProjectCard card }) return;
        if (card.Missing)
        {
            if (Ui.Show(this, $"The project file was not found:\n{card.Path}\n\nRemove it from the list?", "Project",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                AppSettings.RecentProjects.Remove(card.Path);
                RefreshStartScreen();
            }
            return;
        }
        OpenProject(card.Path);
    }

    private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null and not T) d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    private void ProjectPin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ProjectCard card }) return;
        AppSettings.RecentProjects.SetPinned(card.Path, !card.Pinned);
        RefreshStartScreen();
        e.Handled = true;
    }

    private void ProjectFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProjectCard card } && Directory.Exists(card.Folder))
            Process.Start(new ProcessStartInfo("explorer.exe", card.Folder) { UseShellExecute = true });
    }

    private void ProjectRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ProjectCard card }) return;
        AppSettings.RecentProjects.Remove(card.Path);
        RefreshStartScreen();
    }

    // ---------- File menu ----------
    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "New project",
            Filter = $"FM project (*{ProjectDatabase.FileExtension})|*{ProjectDatabase.FileExtension}",
            FileName = "New project" + ProjectDatabase.FileExtension,
            OverwritePrompt = true,
        };
        if (dlg.ShowDialog(this) != true) return;
        if (File.Exists(dlg.FileName)) File.Delete(dlg.FileName);
        OpenProject(dlg.FileName);
    }

    private void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Open project",
            Filter = $"FM project (*{ProjectDatabase.FileExtension})|*{ProjectDatabase.FileExtension}",
        };
        if (dlg.ShowDialog(this) == true) OpenProject(dlg.FileName);
    }

    internal void OpenProject(string path)
    {
        try
        {
            _vm.OpenProject(path);
            Tabs.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            Ui.Show(this, $"The project could not be opened:\n{ex.Message}", "Project", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void CloseProject_Click(object sender, RoutedEventArgs e)
    {
        _vm.CloseProject();
        RefreshStartScreen();
        await ModelView.EnsureLoadedAsync();
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Export work orders",
            Filter = "CSV for Excel (*.csv)|*.csv",
            FileName = $"Work orders {DateTime.Today:yyyy-MM-dd}.csv",
        };
        if (dlg.ShowDialog(this) != true) return;
        _vm.ExportOrdersCsv(dlg.FileName);
        Ui.Show(this, "The work orders were exported.", "Export", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Db is { } db) Process.Start(new ProcessStartInfo("explorer.exe", db.ProjectFolder) { UseShellExecute = true });
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private async void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // SelectionChanged of the grids bubbles up to the TabControl: react only to a tab change
        if (!ReferenceEquals(e.OriginalSource, Tabs)) return;
        if (Tabs.SelectedItem == ModelTab) await ModelView.EnsureLoadedAsync();
    }

    // ---------- Work orders ----------
    private WorkOrderRow? SelectedOrderRow => OrdersGrid.SelectedItem as WorkOrderRow;

    private void NewOrder_Click(object sender, RoutedEventArgs e) => EditOrder(new WorkOrder());

    private void EditOrder_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedOrderRow is { } r) EditOrder(r.Order);
    }

    private void OrderGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: WorkOrderRow r } && IsOnRow(e)) EditOrder(r.Order);
    }

    private void OrderInModel_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedOrderRow?.Order is { Elements.Count: > 0 } o) ShowInModel(o.Elements.Select(x => x.Guid));
        else Ui.Show(this, "The selected order is not linked to any model element.", "Model", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>Opens the order form. <paramref name="original"/> is the saved order (or a new one).</summary>
    internal void EditOrder(WorkOrder original, WorkOrder? draft = null)
    {
        if (_vm.Db is null) return;
        var dlg = new WorkOrderDialog(original, draft, _vm) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        try
        {
            switch (dlg.Outcome)
            {
                case WorkOrderDialogResult.Saved:
                    var next = _vm.SaveOrder(dlg.Result);
                    if (next is not null)
                        Ui.Show(this, $"Order #{dlg.Result.Number} is done. The next one, #{next.Number}, was created for {next.DueDate:d}.",
                            "Recurring order", MessageBoxButton.OK, MessageBoxImage.Information);
                    break;
                case WorkOrderDialogResult.Deleted:
                    _vm.DeleteOrder(original);
                    break;
                case WorkOrderDialogResult.ShowInModel:
                    ShowInModel(dlg.Result.Elements.Select(x => x.Guid));
                    break;
                case WorkOrderDialogResult.PickElements:
                    PickElements(original, dlg.Result);
                    break;
            }
        }
        catch (Exception ex)
        {
            Ui.Show(this, ex.Message, "Work order", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Switches to the model so the user can pick elements, then returns to the order form.</summary>
    private async void PickElements(WorkOrder original, WorkOrder draft)
    {
        Tabs.SelectedItem = ModelTab;
        await ModelView.EnsureLoadedAsync();
        ModelView.StartPicking(draft, picked =>
        {
            if (picked is not null) draft.Elements = picked;
            EditOrder(original, draft);
        });
    }

    private async void ShowInModel(IEnumerable<string> guids)
    {
        var list = guids.ToList();
        Tabs.SelectedItem = ModelTab;
        await ModelView.EnsureLoadedAsync();
        ModelView.SelectByGuids(list);
    }

    // ---------- Documents ----------
    /// <summary>Shows a document on the Documentation tab.</summary>
    internal void ShowDocument(DocumentInfo d)
    {
        _vm.Documents.Select(d.Id);
        Tabs.SelectedItem = DocumentsTab;
        if (_vm.Documents.SelectedDocument is { } row) DocumentsView.DocumentsGrid.ScrollIntoView(row);
    }

    private void ExpiringGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (IsOnRow(e) && ExpiringGrid.SelectedItem is DocumentRow r) ShowDocument(r.Document);
    }

    // ---------- Companies and people ----------
    private CompanyCard? SelectedCompany => _vm.People.SelectedCompany;
    private PersonRow? SelectedPerson => PeopleGrid.SelectedItem as PersonRow;

    private void NewCompany_Click(object sender, RoutedEventArgs e) => EditCompany(new Company());

    private void EditCompany_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCompany is { } c) EditCompany(c.Company);
    }

    private void CompanyList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectedCompany is { } c && e.OriginalSource is FrameworkElement { DataContext: CompanyCard }) EditCompany(c.Company);
    }

    private void EditCompany(Company company)
    {
        var dlg = new CompanyDialog(company) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        Try(() => _vm.SaveCompany(dlg.Result));
    }

    private void DeleteCompany_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCompany is not { } c) return;
        var msg = $"Delete \"{c.Name}\" and its {c.People.Count} people?\nTheir orders are kept but become unassigned.";
        if (Ui.Show(this, msg, "Delete company", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            Try(() => _vm.DeleteCompany(c.Company));
    }

    private void NewPerson_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCompany is { } c) EditPerson(new Person { CompanyId = c.Company.Id });
    }

    private void EditPerson_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedPerson is { } p) EditPerson(p.Person);
    }

    private void PeopleGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectedPerson is { } p && IsOnRow(e)) EditPerson(p.Person);
    }

    private void EditPerson(Person person)
    {
        var dlg = new PersonDialog(person, _vm.Companies) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        Try(() => _vm.SavePerson(dlg.Result));
    }

    private void DeletePerson_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedPerson is not { } p) return;
        if (Ui.Show(this, $"Delete {p.Name}?\nTheir orders stay assigned to the company.", "Delete person",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            Try(() => _vm.DeletePerson(p.Person));
    }

    private void CompanyOrders_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCompany is not { } c) return;
        _vm.FilterOrdersBy(c.Company.Id, null);
        Tabs.SelectedItem = OrdersTab;
    }

    private void PersonOrders_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedPerson is not { } p) return;
        _vm.FilterOrdersBy(p.Person.CompanyId, p.Person.Id);
        Tabs.SelectedItem = OrdersTab;
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) { Ui.Show(this, ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    /// <summary>A double click on a column header must not open a row.</summary>
    private static bool IsOnRow(MouseButtonEventArgs e)
    {
        var d = e.OriginalSource as DependencyObject;
        while (d is not null and not DataGridRow and not DataGridColumnHeader)
            d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        return d is DataGridRow;
    }
}
