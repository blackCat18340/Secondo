using System.Windows.Media.Imaging;

namespace Secondo.App;

internal sealed class MediaLibraryItem : INotifyPropertyChanged
{
    private const int ThumbnailWidth = 192;

    private const int PictureWidth = 2560;

    private BitmapImage? _picture;

    private bool _isSelected;

    internal MediaLibraryItem(string path)
    {
        Path = path;
        var file = new FileInfo(path);
        FileName = file.Name;
        DisplayName = MediaLibraryStore.DisplayName(path);
        SizeText = string.Create(
            CultureInfo.CurrentCulture,
            $"{file.Length / 1024d / 1024d:F1} MB");
        IsVideo = MediaLibraryStore.IsVideo(path);
        Thumbnail = IsVideo ? null : Load(path, ThumbnailWidth);
        AspectRatio = Thumbnail is { PixelHeight: > 0 }
            ? Thumbnail.PixelWidth / (double)Thumbnail.PixelHeight
            : 16d / 9d;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Path { get; }

    public string FileName { get; }

    public string DisplayName { get; }

    public string SizeText { get; }

    public bool IsVideo { get; }

    public BitmapImage? Thumbnail { get; }

    public BitmapImage? Picture => IsVideo ? null : _picture ??= Load(Path, PictureWidth) ?? Thumbnail;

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
