using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Fm.App.Views;

/// <summary>
/// One line of text that is shortened in the middle when there is no room ("EG_LightingFix…Flead D 210lm 2W"): names of
/// elements of one kind differ at their end.
/// </summary>
public sealed class MiddleText : FrameworkElement
{
    private const FrameworkPropertyMetadataOptions Affects = FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender;

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(MiddleText), new FrameworkPropertyMetadata("", Affects));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    // The look comes from around it, as for a TextBlock
    private const FrameworkPropertyMetadataOptions Inherited = Affects | FrameworkPropertyMetadataOptions.Inherits;
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(MiddleText), new FrameworkPropertyMetadata(Brushes.Black, Inherited));
    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(MiddleText), new FrameworkPropertyMetadata(13.0, Inherited));
    public static readonly DependencyProperty FontWeightProperty = TextElement.FontWeightProperty.AddOwner(typeof(MiddleText), new FrameworkPropertyMetadata(FontWeights.Normal, Inherited));
    public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(typeof(MiddleText), new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, Inherited));

    private FormattedText Format(string text) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface((FontFamily)GetValue(FontFamilyProperty), FontStyles.Normal, (FontWeight)GetValue(FontWeightProperty), FontStretches.Normal),
        (double)GetValue(FontSizeProperty), (Brush)GetValue(ForegroundProperty), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override Size MeasureOverride(Size available)
    {
        var t = Format(string.IsNullOrEmpty(Text) ? " " : Text);
        return new Size(Math.Min(t.WidthIncludingTrailingWhitespace, available.Width), t.Height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (string.IsNullOrEmpty(Text) || ActualWidth < 4) return;
        dc.DrawText(Format(Shorten(Text, s => Format(s).Width <= ActualWidth + 0.5)), new Point(0, 0));
    }

    /// <summary>The longest text that fits, with "…" in the middle.</summary>
    internal static string Shorten(string text, Func<string, bool> fits)
    {
        if (fits(text)) return text;
        string Cut(int keep) => text[..((keep + 1) / 2)].TrimEnd() + "…" + text[^(keep / 2)..].TrimStart();
        int lo = 1, hi = text.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (fits(Cut(mid))) lo = mid; else hi = mid - 1;
        }
        return Cut(lo);
    }
}

/// <summary>A value in a row of <see cref="ElementList"/>.</summary>
public sealed record Cell(string Text, double Weight);

/// <summary>Puts the cells of a row beside each other, each as wide as its weight: so the rows stand in columns.</summary>
public sealed class CellsPanel : Panel
{
    private const double Gap = 10;

    private double[] Widths(double all)
    {
        var weights = InternalChildren.Cast<FrameworkElement>().Select(c => (c.DataContext as Cell)?.Weight ?? 1).ToArray();
        var room = Math.Max(0, all - Gap * Math.Max(0, weights.Length - 1));
        return weights.Select(w => room * w / Math.Max(weights.Sum(), 0.001)).ToArray();
    }

    protected override Size MeasureOverride(Size available)
    {
        var w = Widths(double.IsInfinity(available.Width) ? 400 : available.Width);
        double h = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            InternalChildren[i].Measure(new Size(w[i], available.Height));
            h = Math.Max(h, InternalChildren[i].DesiredSize.Height);
        }
        return new Size(double.IsInfinity(available.Width) ? 400 : available.Width, h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var w = Widths(final.Width);
        double x = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            InternalChildren[i].Arrange(new Rect(x, 0, w[i], final.Height));
            x += w[i] + Gap;
        }
        return final;
    }
}
