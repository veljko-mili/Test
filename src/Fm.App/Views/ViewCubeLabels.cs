using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using HelixToolkit.Wpf;

namespace Fm.App.Views;

/// <summary>
/// Whole words (TOP, FRONT, …) on the sides of the view cube. Helix writes the text with a fixed size that only fits
/// one letter, and makes a side's look again on every hover; each time, the word is put in again, shrunk to fit the side.
/// </summary>
internal static class ViewCubeLabels
{
    private static readonly DependencyPropertyDescriptor MaterialDescriptor =
        DependencyPropertyDescriptor.FromProperty(GeometryModel3D.MaterialProperty, typeof(GeometryModel3D));

    /// <summary>The materials made here, by word and colour (also: putting one in does not start again).</summary>
    private static readonly Dictionary<string, Material> Made = new();
    private static readonly HashSet<Material> Ours = new();
    private static readonly HashSet<GeometryModel3D> Watched = new();

    /// <summary>How many sides show a whole word (for tests).</summary>
    internal static int Fitted(DependencyObject root) =>
        Faces(root).Count(f => f.Material is { } m && Ours.Contains(m));

    public static void Attach(HelixViewport3D viewport)
    {
        foreach (var face in Faces(viewport))
        {
            Refit(face);
            if (Watched.Add(face)) MaterialDescriptor.AddValueChanged(face, (s, _) => Refit((GeometryModel3D)s!));
        }
    }

    private static IEnumerable<GeometryModel3D> Faces(DependencyObject root)
    {
        foreach (var cube in Find<ViewCubeVisual3D>(root))
            foreach (var child in cube.Children)
                if (child is ModelUIElement3D { Model: GeometryModel3D gm } && (TextOf(gm.Material) is not null || gm.Material is { } m && Ours.Contains(m)))
                    yield return gm;
    }

    /// <summary>Helix's look of a side: a small grid with its colour and one text block.</summary>
    private static (Brush? Background, TextBlock Text)? TextOf(Material? m) =>
        m is DiffuseMaterial { Brush: VisualBrush { Visual: Grid grid } } && grid.Children.Count == 1 && grid.Children[0] is TextBlock tb
            ? (grid.Background, tb) : null;

    private static void Refit(GeometryModel3D face)
    {
        if (face.Material is not { } m || Ours.Contains(m) || TextOf(m) is not { } look || string.IsNullOrEmpty(look.Text.Text)) return;
        var key = $"{look.Text.Text}|{look.Background}|{look.Text.Foreground}";
        if (Made.TryGetValue(key, out var made)) { face.Material = made; return; }
        var grid = new Grid { Width = 100, Height = 100, Background = look.Background };
        grid.Children.Add(new Viewbox
        {
            Stretch = Stretch.Uniform,
            Margin = new Thickness(6, 24, 6, 24),
            Child = new TextBlock { Text = look.Text.Text, FontWeight = FontWeights.Bold, Foreground = look.Text.Foreground },
        });
        grid.Measure(new Size(100, 100));
        grid.Arrange(new Rect(0, 0, 100, 100));
        // A picture of the side (a brush that draws the grid itself cannot be frozen)
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(200, 200, 192, 192, PixelFormats.Pbgra32);
        bmp.Render(grid);
        bmp.Freeze();
        var ours = new DiffuseMaterial(new ImageBrush(bmp));
        ours.Freeze();
        Ours.Add(ours);
        Made[key] = ours;
        face.Material = ours;
    }

    private static IEnumerable<T> Find<T>(DependencyObject root) where T : class
    {
        if (root is T t) yield return t;
        int n;
        try { n = VisualTreeHelper.GetChildrenCount(root); }
        catch (InvalidOperationException) { yield break; }
        for (int i = 0; i < n; i++)
            foreach (var x in Find<T>(VisualTreeHelper.GetChild(root, i)))
                yield return x;
    }
}
