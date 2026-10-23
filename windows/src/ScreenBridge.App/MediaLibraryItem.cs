using System.Windows.Media.Imaging;

namespace ScreenBridge.App;

internal sealed class MediaLibraryItem : INotifyPropertyChanged
{
    private const int ThumbnailWidth = 192;

    private bool _isSelected;

    internal MediaLibraryItem(string path)
    {
        Path = path;
        var file = new FileInfo(path);
        FileName = file.Name;
        // What the person called it, not the hash the library filed it under.
        DisplayName = MediaLibraryStore.DisplayName(path);
        SizeText = string.Create(
            CultureInfo.CurrentCulture,
            $"{file.Length / 1024d / 1024d:F1} MB");
        IsVideo = MediaLibraryStore.IsVideo(path);
        Thumbnail = IsVideo ? null : LoadThumbnail(path);
        // The editor sizes a layer by width and derives its height from this,
        // so a sticker keeps its shape when the canvas turns. A video has no
        // thumbnail to measure, so assume the usual 16:9 until it plays.
        AspectRatio = Thumbnail is { PixelHeight: > 0 }
            ? Thumbnail.PixelWidth / (double)Thumbnail.PixelHeight
            : 16d / 9d;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Path { get; }

    public string FileName { get; }

    /// <summary>The name this file was imported under.</summary>
    public string DisplayName { get; }

    public string SizeText { get; }

    public bool IsVideo { get; }

    public BitmapImage? Thumbnail { get; }

    /// <summary>Source width divided by height.</summary>
    public double AspectRatio { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }
            _isSelected = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    private static BitmapImage? LoadThumbnail(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.DecodePixelWidth = ThumbnailWidth;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception error) when (
            error is NotSupportedException
                or IOException
                or UriFormatException
                or ArgumentException)
        {
            return null;
        }
    }
}
