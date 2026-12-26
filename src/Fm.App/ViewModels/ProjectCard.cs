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
    public string LastOpenedText => LastOpened == default ? "" : "Last opened: " + Look.When(LastOpened, DateTime.Now);
    public bool Exists { get; }
    public bool Missing => !Exists;
    public bool Pinned { get; }
    public string PinText => Pinned ? "Unpin" : "Pin";
    public int OpenOrders { get; private set; }
    public string UrgentText => Urgent > 0 ? $"{Urgent} urgent" : "";
    public string OverdueText => Overdue > 0 ? $"{Overdue} overdue" : "";
    [ObservableProperty] private bool _hasOwnPicture;

    [ObservableProperty] private string _ordersText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UrgentText))] private int _urgent;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(OverdueText))] private int _overdue;
    [ObservableProperty] private ImageSource? _thumbnail;
    [ObservableProperty] private bool _loaded;

    /// <summary>The picture saved by the 3D view, next to the project's model.</summary>
    public static string ThumbnailPath(string projectFile) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(projectFile) ?? "", "Models", "preview.png");

    public static readonly string[] PictureTypes = { ".jpg", ".jpeg", ".png", ".bmp" };

    /// <summary>The user's own picture of the project, next to the project file ("Office.picture.jpg"); null when there is none.</summary>
    public static string? OwnPicture(string projectFile) =>
        PictureTypes.Select(t => OwnPicturePath(projectFile, t)).FirstOrDefault(File.Exists);

    private static string OwnPicturePath(string projectFile, string type) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(projectFile) ?? "", System.IO.Path.GetFileNameWithoutExtension(projectFile) + ".picture" + type);

    /// <summary>Copies a picture into the project's folder and uses it on the card.</summary>
    public static void SetOwnPicture(string projectFile, string picture)
    {
        var type = System.IO.Path.GetExtension(picture).ToLowerInvariant();
        if (!PictureTypes.Contains(type)) throw new InvalidOperationException("Choose a JPG, PNG or BMP picture.");
        if (Load(picture) is null) throw new InvalidOperationException("This file is not a picture that can be shown.");
        var target = OwnPicturePath(projectFile, type);
        if (!string.Equals(System.IO.Path.GetFullPath(picture), target, StringComparison.OrdinalIgnoreCase)) File.Copy(picture, target, overwrite: true);
        foreach (var t in PictureTypes.Where(t => t != type)) File.Delete(OwnPicturePath(projectFile, t));
    }

    /// <summary>Goes back to the picture of the model (deletes the copy, not the user's original).</summary>
    public static void RemoveOwnPicture(string projectFile)
    {
        foreach (var t in PictureTypes) File.Delete(OwnPicturePath(projectFile, t));
    }

    private static BitmapImage? Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad; // do not keep the file locked
            img.CreateOptions = BitmapCreateOptions.IgnoreImageCache; // it may have been replaced
            img.DecodePixelWidth = 720;
            img.UriSource = new Uri(file);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Reads the counts and the picture (call from a background thread), then shows them.</summary>
    public void LoadDetails(DateTime today, Action<Action> onUi)
    {
        if (!Exists) return;
        var peek = ProjectPeek.Read(Path, today);
        var own = OwnPicture(Path);
        var img = (own is null ? null : Load(own)) ?? Load(ThumbnailPath(Path));
        onUi(() =>
        {
            if (peek is not null)
            {
                OpenOrders = peek.OpenOrders;
                OrdersText = Look.Count(peek.OpenOrders, "open order");
                Urgent = peek.UrgentOrders;
                Overdue = peek.OverdueOrders;
            }
            else OrdersText = "Could not be read";
            Thumbnail = img;
            HasOwnPicture = own is not null;
            Loaded = true;
        });
    }
}

/// <summary>The dashed tile after the project cards.</summary>
public sealed class NewProjectTile { }
