using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Fm.App;

/// <summary>Small additions to the standard controls, used by the styles in Theme.xaml.</summary>
public static class Look
{
    /// <summary>Grey text in an empty text box ("Search orders…").</summary>
    public static readonly DependencyProperty HintProperty = DependencyProperty.RegisterAttached(
        "Hint", typeof(string), typeof(Look), new PropertyMetadata(""));
    public static string GetHint(DependencyObject d) => (string)d.GetValue(HintProperty);
    public static void SetHint(DependencyObject d, string value) => d.SetValue(HintProperty, value);

    /// <summary>The line icon of a toolbar button (20 × 20).</summary>
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon", typeof(Geometry), typeof(Look), new PropertyMetadata(null));
    public static Geometry? GetIcon(DependencyObject d) => (Geometry?)d.GetValue(IconProperty);
    public static void SetIcon(DependencyObject d, Geometry? value) => d.SetValue(IconProperty, value);

    /// <summary>The chosen one of several buttons (filter, status, Level / Category).</summary>
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached(
        "IsActive", typeof(bool), typeof(Look), new PropertyMetadata(false));
    public static bool GetIsActive(DependencyObject d) => (bool)d.GetValue(IsActiveProperty);
    public static void SetIsActive(DependencyObject d, bool value) => d.SetValue(IsActiveProperty, value);

    /// <summary>Set on a toolbar: its buttons show only the icons.</summary>
    public static readonly DependencyProperty CompactProperty = DependencyProperty.RegisterAttached(
        "Compact", typeof(bool), typeof(Look), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));
    public static bool GetCompact(DependencyObject d) => (bool)d.GetValue(CompactProperty);
    public static void SetCompact(DependencyObject d, bool value) => d.SetValue(CompactProperty, value);

    /// <summary>A table that is shown in full on a scrolling page: the mouse wheel scrolls the page, not the table.</summary>
    public static readonly DependencyProperty PassWheelProperty = DependencyProperty.RegisterAttached(
        "PassWheel", typeof(bool), typeof(Look), new PropertyMetadata(false, (d, e) =>
        {
            if (d is not UIElement el) return;
            if ((bool)e.NewValue) el.PreviewMouseWheel += OnWheel; else el.PreviewMouseWheel -= OnWheel;
        }));
    public static bool GetPassWheel(DependencyObject d) => (bool)d.GetValue(PassWheelProperty);
    public static void SetPassWheel(DependencyObject d, bool value) => d.SetValue(PassWheelProperty, value);

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || VisualTreeHelper.GetParent((DependencyObject)sender) is not UIElement parent) return;
        e.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = sender });
    }

    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    /// <summary>"22 Dec 2026", the same on every computer.</summary>
    public static string Date(DateTime? d) => d?.ToString("d MMM yyyy", English) ?? "";
    public static string ShortDate(DateTime d) => d.ToString("d MMM", English);

    /// <summary>"Today 10:41", "Yesterday 15:20", "3 Oct 2026".</summary>
    public static string When(DateTime d, DateTime now) =>
        d.Date == now.Date ? $"Today {d:HH:mm}" : d.Date == now.Date.AddDays(-1) ? $"Yesterday {d:HH:mm}" : Date(d);

    /// <summary>"TP" for "Thermo Plus", "ME" for "Mark Evans", "CO" for "CoolAir".</summary>
    public static string Initials(string name)
    {
        var words = name.Split(new[] { ' ', '-', '.', ',' }, StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).ToList();
        var text = words.Count switch { 0 => "?", 1 => words[0][..Math.Min(2, words[0].Length)], _ => $"{words[0][0]}{words[1][0]}" };
        return text.ToUpperInvariant();
    }

    /// <summary>Opens the context menu of a button right below it ("•••", File).</summary>
    public static void OpenMenu(object sender)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } el) return;
        menu.PlacementTarget = el;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    public static string Count(int n, string one, string? many = null) => n == 1 ? $"1 {one}" : $"{n} {many ?? one + "s"}";
}

/// <summary>Dates as "22 Dec 2026". When typed, also the usual way on this computer ("22.12.2026").</summary>
public sealed class DateConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Look.Date(value as DateTime?);

    public object? ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var text = (value as string ?? "").Trim();
        if (text.Length == 0) return null;
        foreach (var c in new[] { CultureInfo.CurrentCulture, CultureInfo.GetCultureInfo("en-US") })
            if (DateTime.TryParse(text, c, DateTimeStyles.None, out var d)) return d.Date;
        return Binding.DoNothing;
    }
}

/// <summary>Visible when there is something to show (a text that is not empty, a number other than 0, true, an object).</summary>
public sealed class AnyToVisibilityConverter : IValueConverter
{
    public bool Inverse { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool any = value switch { null => false, string s => s.Length > 0, int n => n != 0, bool b => b, _ => true };
        return any != Inverse ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>The indent of a tree row (the row itself is as wide as the tree).</summary>
public sealed class TreeIndentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        int depth = 0;
        for (var i = value as TreeViewItem; i is not null; i = ItemsControl.ItemsControlFromItemContainer(i) as TreeViewItem) depth++;
        return new Thickness(8 + Math.Max(0, depth - 1) * 18, 0, 0, 0);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Cards in rows: as many columns as fit, all equally wide.</summary>
public sealed class CardsPanel : Panel
{
    public double MinCardWidth { get; set; } = 290;
    public double Gap { get; set; } = 18;

    private (int Columns, double Width) Layout(double available)
    {
        if (double.IsInfinity(available)) return (Math.Max(1, InternalChildren.Count), MinCardWidth);
        int n = Math.Max(1, (int)((available + Gap) / (MinCardWidth + Gap)));
        return (n, Math.Max(0, (available - (n - 1) * Gap) / n));
    }

    private double RowHeight(int first, int columns)
    {
        double h = 0;
        for (int i = first; i < Math.Min(first + columns, InternalChildren.Count); i++) h = Math.Max(h, InternalChildren[i].DesiredSize.Height);
        return h;
    }

    protected override Size MeasureOverride(Size available)
    {
        var (columns, width) = Layout(available.Width);
        foreach (UIElement c in InternalChildren) c.Measure(new Size(width, double.PositiveInfinity));
        double height = 0;
        for (int i = 0; i < InternalChildren.Count; i += columns) height += RowHeight(i, columns) + Gap;
        return new Size(columns * width + (columns - 1) * Gap, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (columns, width) = Layout(final.Width);
        double y = 0;
        for (int i = 0; i < InternalChildren.Count; i += columns)
        {
            double h = RowHeight(i, columns);
            for (int k = i; k < Math.Min(i + columns, InternalChildren.Count); k++)
                InternalChildren[k].Arrange(new Rect((k - i) * (width + Gap), y, width, h));
            y += h + Gap;
        }
        return final;
    }
}

/// <summary>A table as high as its rows with an area right below it; a long table leaves room for that area.</summary>
public sealed class TableWithFooterPanel : Panel
{
    protected override Size MeasureOverride(Size available)
    {
        if (InternalChildren.Count != 2) return default;
        var (table, footer) = (InternalChildren[0], InternalChildren[1]);
        footer.Measure(available);
        table.Measure(new Size(available.Width, Math.Max(0, available.Height - footer.DesiredSize.Height)));
        return new Size(Math.Max(table.DesiredSize.Width, footer.DesiredSize.Width), table.DesiredSize.Height + footer.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (InternalChildren.Count != 2) return final;
        var (table, footer) = (InternalChildren[0], InternalChildren[1]);
        var h = Math.Min(table.DesiredSize.Height, Math.Max(0, final.Height - footer.DesiredSize.Height));
        table.Arrange(new Rect(0, 0, final.Width, h));
        footer.Arrange(new Rect(0, h, final.Width, footer.DesiredSize.Height));
        return final;
    }
}
