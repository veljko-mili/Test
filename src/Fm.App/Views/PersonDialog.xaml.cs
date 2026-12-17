using System.Windows;
using System.Windows.Input;
using Fm.Core;

namespace Fm.App.Views;

public partial class PersonDialog : Window
{
    /// <summary>The edited copy of the person.</summary>
    public Person Result { get; }

    public PersonDialog(Person person, IReadOnlyList<Company> companies)
    {
        InitializeComponent();
        Result = person.Clone();
        CompanyBox.ItemsSource = companies;
        DataContext = Result;
        HeaderText.Text = person.Id == 0 ? "New person" : person.Name;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Keyboard.FocusedElement is FrameworkElement fe) fe.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        if (string.IsNullOrWhiteSpace(Result.Name))
        {
            Ui.Show(this, "Enter the person's name.", "Person", MessageBoxButton.OK, MessageBoxImage.Warning);
            NameBox.Focus();
            return;
        }
        DialogResult = true;
    }
}
