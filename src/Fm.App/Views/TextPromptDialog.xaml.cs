using System.Windows;

namespace Fm.App.Views;

/// <summary>Asks for one text value, with suggestions.</summary>
public partial class TextPromptDialog : Window
{
    public string Value => ValueBox.Text.Trim();

    public TextPromptDialog(string title, string label, string value, IEnumerable<string>? suggestions = null)
    {
        InitializeComponent();
        Title = title;
        LabelText.Text = label;
        ValueBox.ItemsSource = suggestions?.ToList();
        ValueBox.Text = value;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (Value.Length == 0) return;
        DialogResult = true;
    }
}
