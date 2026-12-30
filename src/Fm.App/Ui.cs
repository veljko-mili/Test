using System.Windows;

namespace Fm.App;

/// <summary>Messages to the user. In automated tests they are not shown (so the test does not hang); they throw instead.</summary>
internal static class Ui
{
    internal static bool TestMode { get; set; }

    public static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton buttons, MessageBoxImage icon, MessageBoxResult byDefault = MessageBoxResult.None)
    {
        if (TestMode)
        {
            if (icon == MessageBoxImage.Question) return MessageBoxResult.Yes;
            if (icon == MessageBoxImage.Information) return MessageBoxResult.OK;
            throw new InvalidOperationException($"[{caption}] {text}");
        }
        return owner is null
            ? MessageBox.Show(text, caption, buttons, icon, byDefault)
            : MessageBox.Show(owner, text, caption, buttons, icon, byDefault);
    }

    public static MessageBoxResult Show(string text, string caption, MessageBoxButton buttons, MessageBoxImage icon) =>
        Show(null, text, caption, buttons, icon);
}
