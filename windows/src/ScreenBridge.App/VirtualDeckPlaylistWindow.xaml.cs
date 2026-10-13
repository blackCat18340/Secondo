using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using ScreenBridge.Host.Input;

namespace ScreenBridge.App;

/// <summary>
/// Picks one of the account's playlists for a key. Spotify already knows
/// what someone has, and sends the cover and the size with the listing, so
/// the rows look like the rows in Spotify rather than a list of words.
/// </summary>
public partial class VirtualDeckPlaylistWindow : Window
{
    private readonly Row[] _all;

    internal VirtualDeckPlaylistWindow(
        IReadOnlyList<SpotifyClient.SpotifyPlaylist> playlists)
    {
        _all = playlists.Select(Row.From).ToArray();
        InitializeComponent();
        ConfigureWindow();
        PlaylistList.ItemsSource = _all;
        PlaylistList.SelectedIndex = _all.Length > 0 ? 0 : -1;
        UpdateState();
    }

    /// <summary>
    /// The same list, for anything else worth choosing from: a Home
    /// Assistant entity, a Hue light. Typing an id from memory is the same
    /// mistake as pasting a link.
    /// </summary>
    internal VirtualDeckPlaylistWindow(
        string title,
        IReadOnlyList<(string Name, string Detail, string Glyph, string Value)> rows,
        bool valuesArePictures = false)
    {
        _all = rows
            .Select(row => new Row(
                row.Name,
                row.Detail,
                row.Glyph,
                valuesArePictures ? Row.Picture(row.Value) : null,
                null,
                row.Value))
            .ToArray();
        InitializeComponent();
        Title = title;
        HeadingText.Text = title;
        ConfigureWindow();
        PlaylistList.ItemsSource = _all;
        PlaylistList.SelectedIndex = _all.Length > 0 ? 0 : -1;
        UpdateState();
    }

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        DarkWindowChrome.Apply(this);
    }

    private void ConfigureWindow()
    {
        HeadingText.Text = string.IsNullOrWhiteSpace(HeadingText.Text)
            ? LocalizationManager.Text("選擇項目", "Choose an item")
            : HeadingText.Text;
        HeadingSubText.Text = LocalizationManager.Text(
            "搜尋後選取一個項目",
            "Search, then select one item");
        EmptyStateText.Text = LocalizationManager.Text(
            "找不到符合的項目",
            "No matching items");
        SelectionHintText.Text = LocalizationManager.Text(
            "雙擊即可選取",
            "Double-click to select");
        Loaded += (_, _) => SearchBox.Focus();
    }

    internal SpotifyClient.SpotifyPlaylist? Chosen { get; private set; }

    /// <summary>What was picked, when the list was not of playlists.</summary>
    internal string? ChosenValue { get; private set; }

    /// <summary>One row, with the cover fetched by WPF as it scrolls into view.</summary>
    internal sealed record Row(
        string Name,
        string Detail,
        string Glyph,
        BitmapImage? Cover,
        SpotifyClient.SpotifyPlaylist? Source,
        string? Value = null)
    {
        internal static Row From(SpotifyClient.SpotifyPlaylist item)
        {
            bool album = item.Kind.Equals(
                "album",
                StringComparison.OrdinalIgnoreCase);
            string detail = album
                ? LocalizationManager.Text("專輯", "Album")
                : LocalizationManager.Text("播放清單", "Playlist");
            if (!album && item.Count > 0)
            {
                detail += "  ·  " + LocalizationManager.Text(
                    $"{item.Count} 首",
                    item.Count == 1 ? "1 song" : $"{item.Count} songs");
            }
            if (item.Owner.Length > 0)
            {
                detail += "  ·  " + item.Owner;
            }
            return new Row(
                item.Name,
                detail,
                album ? "" : "",
                Fetch(item.ImageUrl),
                item);
        }

        /// <summary>A picture already on disk, shown at row size.</summary>
        internal static BitmapImage? Picture(string path)
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 96;
                image.UriSource = new Uri(path);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception error) when (
                error is NotSupportedException or UriFormatException
                    or System.IO.IOException)
            {
                return null;
            }
        }

        private static BitmapImage? Fetch(string url)
        {
            if (url.Length == 0
                || !Uri.TryCreate(url, UriKind.Absolute, out Uri? address))
            {
                return null;
            }
            try
            {
                // WPF fetches and caches this itself, off the UI thread.
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnDemand;
                image.DecodePixelWidth = 96;
                image.UriSource = address;
                image.EndInit();
                return image;
            }
            catch (Exception error) when (
                error is NotSupportedException or UriFormatException)
            {
                return null;
            }
        }
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        string search = SearchBox.Text.Trim();
        bool empty = SearchBox.Text.Length == 0;
        SearchHint.Visibility = empty
            ? Visibility.Visible
            : Visibility.Collapsed;
        ClearSearchButton.Visibility = empty
            ? Visibility.Collapsed
            : Visibility.Visible;
        PlaylistList.ItemsSource = search.Length == 0
            ? _all
            : _all.Where(item => item.Name.Contains(
                    search,
                    StringComparison.CurrentCultureIgnoreCase)
                || item.Detail.Contains(
                    search,
                    StringComparison.CurrentCultureIgnoreCase)).ToArray();
        if (PlaylistList.Items.Count > 0)
        {
            PlaylistList.SelectedIndex = 0;
        }
        UpdateState();
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void PlaylistList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        UpdateState();
    }

    private void UpdateState()
    {
        if (PlaylistList == null)
        {
            return;
        }
        int count = PlaylistList.Items.Count;
        ResultCountText.Text = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            LocalizationManager.Text("{0} 個結果", "{0} results"),
            count);
        EmptyState.Visibility = count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        AcceptButton.IsEnabled = PlaylistList.SelectedItem != null;
    }

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        _ = sender;
        _ = e;
        Accept();
    }

    private void Accept_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        Accept();
    }

    private void Accept()
    {
        if (PlaylistList.SelectedItem is not Row chosen)
        {
            return;
        }
        Chosen = chosen.Source;
        ChosenValue = chosen.Value ?? chosen.Source?.Uri;
        DialogResult = true;
    }
}
