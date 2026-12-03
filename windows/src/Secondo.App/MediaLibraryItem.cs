using System.Windows.Media.Imaging;

namespace Secondo.App;

internal sealed class MediaLibraryItem : INotifyPropertyChanged
{
    private const int ThumbnailWidth = 192;

    /// <summary>Wide enough for the long edge of any panel the canvas lays out.</summary>
    private const int PictureWidth = 2560;

    private BitmapImage? _picture;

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
        Thumbnail = IsVideo ? null : Load(path, ThumbnailWidth);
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

    /// <summary>
    /// The picture sharp enough to fill the canvas, decoded the first time a
    /// layer draws it: the library list only ever needs the thumbnail.
    /// </summary>
    public BitmapImage? Picture => IsVideo ? null : _picture ??= Load(Path, PictureWidth) ?? Thumbnail;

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

    private static BitmapImage? Load(string path, int maximumWidth)
    {
        try
        {
            // Decoding to a width the file doesn't have would scale it up.
            int width;
            using (FileStream file = File.OpenRead(path))
            {
                width = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None)
                    .Frames[0].PixelWidth;
            }
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.DecodePixelWidth = Math.Min(width, maximumWidth);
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
