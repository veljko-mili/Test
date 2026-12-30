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
        _vm.Confirm = text => Ui.Show(this, text, "Currency", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        _vm.Warn = text => Ui.Show(this, text, "Currency", MessageBoxButton.OK, MessageBoxImage.Information);
        _vm.ConfirmStatus = text => Ui.Show(this, text, "Work order", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        _vm.ConfirmOverwrite = text => Ui.Show(this, text, "Undo", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        ModelView.UndoRequested += UndoOrRedo;
        ModelView.NextOrderMade += TellAboutNext;
        PanelElements.ItemClicked += i => { if (_vm.PanelOrder?.Order is { } o) ShowOrderInModel(o, i.Guid); };
        PanelElements.DoneChanged += (items, done) =>
        {
            if (_vm.PanelOrder?.Order is { } o) Try(() => TellAboutNext(o, _vm.SetElementsDone(o, items.Select(i => i.Guid).ToHashSet(), done)));
        };
        PanelElements.ColumnsClicked += async () => await ColumnsDialog.ChooseAsync(this, _vm, PanelElements.Items.Select(i => i.Guid).ToList());
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.PanelOrder)) ShowPanelElements(); };
        VersionText.Text = "v" + typeof(MainWindow).Assembly.GetName().Version?.ToString(3);
        ModelView.Attach(_vm);
        ModelView.OpenOrderRequested += o => EditOrder(o);
        ModelView.NewOrderRequested += (order, draft) =>
        {
            // Cancel goes back to the short form with what was filled in there
            if (!EditOrder(order, draft) && draft is not null) ModelView.StartOrderForm(order, draft);
        };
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
        // Ctrl+Z / Ctrl+Y on every tab; in a text box they belong to the text
        if (System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control) && e.Key is System.Windows.Input.Key.Z or System.Windows.Input.Key.Y)
        {
            if (!_vm.HasProject || System.Windows.Input.Keyboard.FocusedElement is TextBoxBase { IsReadOnly: false }) return;
            bool shift = System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift);
            UndoOrRedo(e.Key == System.Windows.Input.Key.Y || shift);
            e.Handled = true;
            return;
        }
        if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None) return;
        if (!ReferenceEquals(Tabs.SelectedItem, ModelTab)) return;
        if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase
            or System.Windows.Controls.PasswordBox
            or System.Windows.Controls.ComboBox { IsEditable: true }) return;
        if (ModelView.OrderForm.IsKeyboardFocusWithin) return; // H, I and Space belong to the form there
        if (e.Key == System.Windows.Input.Key.Space) ModelView.FitSmart();
        else if (!ModelView.HandleKey(e.Key)) return;
        e.Handled = true;
    }

    internal MainViewModel ViewModel => _vm;

    // ---------- Undo ----------
    internal void UndoOrRedo(bool redo)
    {
        try { if (redo) _vm.Undo.Redo(); else _vm.Undo.Undo(); }
        catch (Exception ex)
        {
            _vm.NotifyChanged();
            Ui.Show(this, $"This cannot be {(redo ? "done again" : "undone")}:\n{ex.Message}", redo ? "Redo" : "Undo", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => UndoOrRedo(redo: false);
    private void Redo_Click(object sender, RoutedEventArgs e) => UndoOrRedo(redo: true);

    /// <summary>The elements of the order in the panel, by level and room.</summary>
    private void ShowPanelElements() =>
        PanelElements.Show(_vm.PanelOrder?.Order is { } o ? ElementItem.From(ElementItem.Sorted(o.Elements), _vm, canCheck: true) : Array.Empty<ElementItem>(), $"order {_vm.PanelOrder?.Order.Id}");

    // ---------- Start screen ----------
    internal IReadOnlyList<ProjectCard> StartCards { get; private set; } = Array.Empty<ProjectCard>();

    /// <summary>Shows the project cards; the numbers and pictures are read in the background.</summary>
    internal void RefreshStartScreen()
    {
        StartCards = AppSettings.RecentProjects.Items.Select(p => new ProjectCard(p)).ToList();
        ShowCards();
        ShowTotals();
        var today = MainViewModel.Today;
        foreach (var card in StartCards)
            _ = Task.Run(() => card.LoadDetails(today, a => Dispatcher.BeginInvoke(() => { a(); ShowTotals(); })));
    }

    private void ShowCards()
    {
        var q = ProjectSearch.Text.Trim();
        var cards = StartCards.Where(c => q.Length == 0 || c.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                                                        || c.Folder.Contains(q, StringComparison.CurrentCultureIgnoreCase));
        ProjectCards.ItemsSource = cards.Cast<object>().Append(new NewProjectTile()).ToList();
    }

    /// <summary>The numbers of all projects together.</summary>
    private void ShowTotals()
    {
        TotalOpen.Text = StartCards.Sum(c => c.OpenOrders).ToString();
        TotalUrgent.Text = StartCards.Sum(c => c.Urgent).ToString();
        TotalOverdue.Text = StartCards.Sum(c => c.Overdue).ToString();
    }

    private void ProjectSearch_TextChanged(object sender, TextChangedEventArgs e) => ShowCards();
    private void NewProjectTile_Click(object sender, MouseButtonEventArgs e) => NewProject_Click(sender, e);

    private static string? DroppedProject(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] files
        ? files.FirstOrDefault(f => f.EndsWith(ProjectDatabase.FileExtension, StringComparison.OrdinalIgnoreCase)) : null;

    private void Start_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedProject(e) is null ? DragDropEffects.None : DragDropEffects.Link;
        e.Handled = true;
    }

    private void Start_Drop(object sender, DragEventArgs e)
    {
        if (DroppedProject(e) is { } file) OpenProject(file);
    }

    private void ProjectOpen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProjectCard card }) OpenProject(card.Path);
    }

    /// <summary>"•••" on a card: the same menu as a right click on the card.</summary>
    private void ProjectMore_Click(object sender, RoutedEventArgs e)
    {
        for (var d = sender as DependencyObject; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
            if (d is Border { ContextMenu: { } menu } card)
            {
                menu.PlacementTarget = card;
                menu.Placement = PlacementMode.MousePoint;
                menu.IsOpen = true;
                break;
            }
        e.Handled = true;
    }

    private void ProjectPicture_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ProjectCard card }) return;
        var dlg = new OpenFileDialog { Title = $"Picture of {card.Name}", Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp" };
        if (dlg.ShowDialog(this) == true) Try(() => SetProjectPicture(card, dlg.FileName));
    }

    /// <summary>The user's own picture on a card; null goes back to the picture of the model.</summary>
    internal void SetProjectPicture(ProjectCard card, string? file)
    {
        if (file is null) ProjectCard.RemoveOwnPicture(card.Path);
        else ProjectCard.SetOwnPicture(card.Path, file);
        RefreshStartScreen();
    }

    private void ProjectModelPicture_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProjectCard card }) Try(() => SetProjectPicture(card, null));
    }

    // ---------- The window ----------
    private void Minimise_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void Maximise_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    /// <summary>A maximised window without a title bar reaches over the screen edge by its invisible frame: keep the content inside.</summary>
    private void Window_StateChanged(object? sender, EventArgs e)
    {
        bool max = WindowState == WindowState.Maximized;
        const int paddedBorder = 92; // SM_CXPADDEDBORDER
        var pad = max ? SystemParameters.WindowResizeBorderThickness.Left
                        + GetSystemMetrics(paddedBorder) / System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX : 0;
        Root.Margin = new Thickness(pad);
        Look.SetIcon(MaximiseButton, System.Windows.Media.Geometry.Parse(max ? "M2.5 2.5V0.5H9.5V7.5H7.5M0.5 2.5H7.5V9.5H0.5Z" : "M0.5 0.5H9.5V9.5H0.5Z"));
        MaximiseButton.ToolTip = max ? "Restore" : "Maximise";
    }

    private void More_Click(object sender, RoutedEventArgs e) => Look.OpenMenu(sender);

    // ---------- Overview ----------
    private void OpenOrders(OrderFilter filter)
    {
        _vm.ShowOrders(filter);
        Tabs.SelectedItem = OrdersTab;
    }

    private void StatOpen_Click(object sender, RoutedEventArgs e) => OpenOrders(OrderFilter.Open);
    private void StatUrgent_Click(object sender, RoutedEventArgs e) => OpenOrders(OrderFilter.Urgent);
    private void StatOverdue_Click(object sender, RoutedEventArgs e) => OpenOrders(OrderFilter.Overdue);
    private void StatDue_Click(object sender, RoutedEventArgs e) => OpenOrders(OrderFilter.DueSoon);
    private void StatDone_Click(object sender, RoutedEventArgs e) => OpenOrders(OrderFilter.DoneThisMonth);
    private void StatRecurring_Click(object sender, RoutedEventArgs e) => OpenOrders(OrderFilter.Recurring);
    private void CurrencyButton_Click(object sender, RoutedEventArgs e) => CurrencyPopup.IsOpen = true;

    private void ExpiringAll_Click(object sender, RoutedEventArgs e)
    {
        _vm.Documents.ShowAll();
        Tabs.SelectedItem = DocumentsTab;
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
        var answer = Ui.Show(this, $"Remove \"{card.Name}\" from the list?\n\nThe project and its files stay on the disk:\n{card.Path}\n\nYou can add it again with \"Open project…\".",
            "Remove from the list", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer is not (MessageBoxResult.OK or MessageBoxResult.Yes)) return;
        AppSettings.RecentProjects.Remove(card.Path);
        RefreshStartScreen();
    }

    private void ProjectRename_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ProjectCard card }) return;
        var dlg = new TextPromptDialog("Rename project", "Name of the project (its file gets this name too):", card.Name) { Owner = this };
        if (dlg.ShowDialog() == true) Try(() => RenameProject(card, dlg.Value));
    }

    internal void RenameProject(ProjectCard card, string name)
    {
        var path = ProjectFiles.Rename(card.Path, name, ProjectCard.PictureTypes.Select(t => ".picture" + t));
        AppSettings.RecentProjects.Rename(card.Path, path);
        if (string.Equals(AppSettings.LastProject, card.Path, StringComparison.OrdinalIgnoreCase)) AppSettings.LastProject = path;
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

    private void ExportElements_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Export the elements of work orders",
            Filter = "CSV for Excel (*.csv)|*.csv",
            FileName = $"Work order elements {DateTime.Today:yyyy-MM-dd}.csv",
        };
        if (dlg.ShowDialog(this) != true) return;
        Try(() =>
        {
            _vm.ExportElementsCsv(dlg.FileName);
            Ui.Show(this, "The elements of the work orders were exported.", "Export", MessageBoxButton.OK, MessageBoxImage.Information);
        });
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
    private WorkOrderRow? SelectedOrderRow => _vm.PanelOrder;

    private void OrderChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OrderChip chip }) _vm.OrderFilter = chip.Filter;
    }

    private void ClosePanel_Click(object sender, RoutedEventArgs e) => _vm.ClosePanel();
    private void StatusReported_Click(object sender, RoutedEventArgs e) => SetStatus(WorkOrderStatus.Reported);
    private void StatusInProgress_Click(object sender, RoutedEventArgs e) => SetStatus(WorkOrderStatus.InProgress);
    private void StatusWaiting_Click(object sender, RoutedEventArgs e) => SetStatus(WorkOrderStatus.Waiting);
    private void StatusDone_Click(object sender, RoutedEventArgs e) => SetStatus(WorkOrderStatus.Done);

    /// <summary>Changes the status of the order in the panel.</summary>
    internal void SetStatus(WorkOrderStatus status)
    {
        if (_vm.PanelOrder?.Order is { } o) Try(() => TellAboutNext(o, _vm.SetStatus(o, status)));
    }

    private void TellAboutNext(WorkOrder done, WorkOrder? next)
    {
        if (next is not null)
            Ui.Show(this, $"Work order {done.Number} is done. The next one, {next.Number}, was created for {Look.Date(next.DueDate)}.",
                "Recurring order", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void PanelDocument_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DocumentInfo d }) DocumentUi.Open(this, _vm, d);
    }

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
        if (SelectedOrderRow is { CanShowInModel: true } r) ShowOrderInModel(r.Order);
        else Ui.Show(this, "The selected order is not linked to any model element.", "Model", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>Opens the order form. <paramref name="original"/> is the saved order (or a new one).</summary>
    /// <returns>False when the form was cancelled.</returns>
    internal bool EditOrder(WorkOrder original, WorkOrder? draft = null)
    {
        if (_vm.Db is null) return false;
        var dlg = new WorkOrderDialog(original, draft, _vm) { Owner = this };
        if (dlg.ShowDialog() != true) return false;
        try
        {
            switch (dlg.Outcome)
            {
                case WorkOrderDialogResult.Saved:
                    TellAboutNext(dlg.Result, _vm.SaveOrder(dlg.Result));
                    break;
                case WorkOrderDialogResult.Deleted:
                    _vm.DeleteOrder(original);
                    break;
                case WorkOrderDialogResult.ShowInModel:
                    ShowOrderInModel(dlg.Result);
                    break;
                case WorkOrderDialogResult.PickElements:
                    PickElements(original, dlg.Result);
                    break;
                case WorkOrderDialogResult.PickPlace:
                    PickPlace(original, dlg.Result);
                    break;
            }
        }
        catch (Exception ex)
        {
            Ui.Show(this, ex.Message, "Work order", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        return true;
    }

    /// <summary>Switches to the floor plan and the model to choose where the work is.</summary>
    private async void PickPlace(WorkOrder original, WorkOrder draft)
    {
        Tabs.SelectedItem = ModelTab;
        await ModelView.EnsureLoadedAsync();
        if (ModelView.StartOrderForm(original, draft, choosePlace: true)) return;
        Ui.Show(this, "No model is loaded, so a place cannot be chosen.", "Work order", MessageBoxButton.OK, MessageBoxImage.Information);
        EditOrder(original, draft);
    }

    private async void ShowOrderInModel(WorkOrder order, string? element = null)
    {
        Tabs.SelectedItem = ModelTab;
        await ModelView.EnsureLoadedAsync();
        ModelView.ShowOrder(order, element);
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

    private void PersonRow_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGridRow row) row.IsSelected = true;
    }

    private void PersonMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (SelectedPerson is null) ((ContextMenu)sender).IsOpen = false;
    }

    private void CopyText_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBlock { Text.Length: > 0 } t) return;
        try { Clipboard.SetText(t.Text); }
        catch (System.Runtime.InteropServices.ExternalException) { return; } // another program holds the clipboard
        var tip = new ToolTip { Content = "Copied", PlacementTarget = t, Placement = PlacementMode.Bottom, IsOpen = true };
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        timer.Tick += (_, _) => { timer.Stop(); tip.IsOpen = false; };
        timer.Start();
    }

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
