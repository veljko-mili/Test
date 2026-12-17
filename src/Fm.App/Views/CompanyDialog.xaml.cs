using System.Windows;
using System.Windows.Input;
using Fm.Core;

namespace Fm.App.Views;

public partial class CompanyDialog : Window
{
    /// <summary>The edited copy of the company.</summary>
    public Company Result { get; }

    public CompanyDialog(Company company)
    {
        InitializeComponent();
        Result = company.Clone();
        DataContext = Result;
        HeaderText.Text = company.Id == 0 ? "New company" : company.Name;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Keyboard.FocusedElement is FrameworkElement fe) fe.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        if (string.IsNullOrWhiteSpace(Result.Name))
        {
            Ui.Show(this, "Enter the company name.", "Company", MessageBoxButton.OK, MessageBoxImage.Warning);
            NameBox.Focus();
            return;
        }
        DialogResult = true;
    }
}
