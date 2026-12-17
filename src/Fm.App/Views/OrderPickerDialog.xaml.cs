using System.Windows;
using System.Windows.Input;
using Fm.App.ViewModels;
using Fm.Core;

namespace Fm.App.Views;

/// <summary>Chooses an existing work order (to link the selected elements to it).</summary>
public partial class OrderPickerDialog : Window
{
    private readonly IReadOnlyList<WorkOrder> _orders;

    public WorkOrder? Result { get; private set; }

    public OrderPickerDialog(IReadOnlyList<WorkOrder> orders, string header)
    {
        InitializeComponent();
        _orders = orders;
        HeaderText.Text = header;
        Apply();
    }

    private void Apply()
    {
        var today = MainViewModel.Today;
        var showDone = ShowDoneBox.IsChecked == true;
        List.ItemsSource = Dashboard.Sort(_orders.Where(o => (showDone || o.IsOpen) && Dashboard.Matches(o, SearchBox.Text)), today)
            .Select(o => new WorkOrderRow(o, today)).ToList();
        if (List.Items.Count > 0) List.SelectedIndex = 0;
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) Apply();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not WorkOrderRow r) return;
        Result = r.Order;
        DialogResult = true;
    }

    private void List_DoubleClick(object sender, MouseButtonEventArgs e) => Ok_Click(sender, e);
}
