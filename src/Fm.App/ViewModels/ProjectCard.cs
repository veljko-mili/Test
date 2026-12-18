using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Fm.Core;

namespace Fm.App.ViewModels;

/// <summary>A project on the start screen. The numbers are read in the background.</summary>
public sealed partial class ProjectCard : ObservableObject
{
    public ProjectCard(RecentProject p)
    {
        Path = p.Path;
        Pinned = p.Pinned;
        LastOpened = p.LastOpened;
        Exists = File.Exists(p.Path);
    }

    public string Path { get; }
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public DateTime LastOpened { get; }
    public string LastOpenedText => LastOpened == default ? "" : $"Last opened {LastOpened:g}";
    public bool Exists { get; }
    public bool Missing => !Exists;
    public bool Pinned { get; }
    public string PinGlyph => Pinned ? "★" : "☆";

    [ObservableProperty] private string _ordersText = "";
    [ObservableProperty] private int _urgent;
    [ObservableProperty] private int _overdue;
    [ObservableProperty] private ImageSource? _thumbnail;
    [ObservableProperty] private bool _loaded;

    /// <summary>The picture saved by the 3D view, next to the project's model.</summary>
    public static string ThumbnailPath(string projectFile) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(projectFile) ?? "", "Models", "preview.png");

    /// <summary>Reads the counts and the picture (call from a background thread), then shows them.</summary>
    public void LoadDetails(DateTime today, Action<Action> onUi)
    {
        if (!Exists) return;
        var peek = ProjectPeek.Read(Path, today);
        BitmapImage? img = null;
        var thumb = ThumbnailPath(Path);
        try
        {
            if (File.Exists(thumb))
            {
                img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad; // do not keep the file locked
                img.DecodePixelWidth = 480;
                img.UriSource = new Uri(thumb);
                img.EndInit();
                img.Freeze();
            }
        }
        catch (Exception) { img = null; }
        onUi(() =>
        {
            if (peek is not null)
            {
                OrdersText = peek.OpenOrders == 1 ? "1 open order" : $"{peek.OpenOrders} open orders";
                Urgent = peek.UrgentOrders;
                Overdue = peek.OverdueOrders;
            }
            else OrdersText = "Could not be read";
            Thumbnail = img;
            Loaded = true;
        });
    }
}
