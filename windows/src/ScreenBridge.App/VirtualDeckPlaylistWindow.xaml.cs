using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
    private Row? _selected;
    private bool _filtering;
    private readonly CancellationTokenSource _coversLifetime = new();
    private readonly SemaphoreSlim _coversGate = new(3, 3);
    internal Func<string, CancellationToken, Task<string>> CoverReader { get; set; } = SpotifyClient.CoverAsync;

    internal VirtualDeckPlaylistWindow(
        IReadOnlyList<SpotifyClient.SpotifyPlaylist> playlists,
        string? current = null)
    {
        _all = playlists.Select(Row.From).ToArray();
        InitializeComponent();
        ConfigureWindow();
        PlaylistList.ItemsSource = _all;
        Select(current);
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
        bool valuesArePictures = false,
        string? current = null)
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
        Select(current);
        UpdateState();
    }

    /// <summary>
    /// Opens on what the key is already set to, and on nothing when it is
    /// set to nothing.
    /// </summary>
    /// <remarks>
    /// This used to tick the first row whatever the key held, so a dialog
    /// opened to change one playlist reported a different one as the choice,
    /// and pressing Enter or OK quietly replaced it.
    /// </remarks>
    private void Select(string? current)
    {
        string wanted = current?.Trim() ?? string.Empty;
        if (_all.Any(row => row.Source != null)) wanted = SpotifyClient.PlayableUri(wanted) ?? wanted;
        Row? chosen = wanted.Length == 0 ? null : _all.FirstOrDefault(row =>
            string.Equals(row.Value ?? row.Source?.Uri, wanted, StringComparison.OrdinalIgnoreCase));
        PlaylistList.SelectedItem = chosen;
        _selected = chosen;
        if (chosen != null) Loaded += (_, _) => PlaylistList.ScrollIntoView(chosen);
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
        Closed += (_, _) => _coversLifetime.Cancel();
    }

    internal SpotifyClient.SpotifyPlaylist? Chosen { get; private set; }

    /// <summary>What was picked, when the list was not of playlists.</summary>
    internal string? ChosenValue { get; private set; }

    /// <summary>
    /// One row. Its cover is fetched the first time the row is drawn, so a
    /// list of seventy playlists costs the covers of the eight on screen.
    /// </summary>
    /// <remarks>
    /// The account's playlists are read over the client protocol now, and
    /// that listing carries no artwork, so every row showed the same grey
    /// list glyph. The cover comes from the published oEmbed answer the deck
    /// keys already use: no token, no Web API quota, and kept on disk, so the
    /// second time this dialog opens the covers are there at once.
    /// </remarks>
    internal sealed class Row : INotifyPropertyChanged
    {
        private BitmapImage? _cover;
        private Task? _loading;

        internal Row(string name, string detail, string glyph, BitmapImage? cover,
            SpotifyClient.SpotifyPlaylist? source, string? value = null)
        {
            Name = name;
            Detail = detail;
            Glyph = glyph;
            _cover = cover;
            Source = source;
            Value = value;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Name { get; }

        public string Detail { get; }

        public string Glyph { get; }

        internal SpotifyClient.SpotifyPlaylist? Source { get; }

        internal string? Value { get; }

        public BitmapImage? Cover => _cover;

        internal Task EnsureCoverAsync(Func<string, CancellationToken, Task<string>> read, CancellationToken cancellationToken)
        {
            if (_cover != null || Source is not { Uri.Length: > 0 }) return Task.CompletedTask;
            return _loading ??= FillAsync(read, cancellationToken);
        }

        private async Task FillAsync(Func<string, CancellationToken, Task<string>> read, CancellationToken cancellationToken)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (attempt > 0) await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
                    string art = await read(Source!.Uri, cancellationToken);
                    if (art.Length == 0 || VirtualDeckOverlayWindow.StateImage(art) is not { } picture) continue;
                    _cover = picture;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Cover)));
                    return;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
                catch (Exception error) when (error is System.Net.Http.HttpRequestException or TaskCanceledException
                    or InvalidOperationException or System.IO.IOException) { }
            }
        }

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

    private async void PlaylistCover_Loaded(object sender, RoutedEventArgs eventArgs)
    {
        if (sender is not FrameworkElement { DataContext: Row row }) return;
        CancellationToken token = _coversLifetime.Token;
        try
        {
            await _coversGate.WaitAsync(token);
            try { await row.EnsureCoverAsync(CoverReader, token); }
            finally { _coversGate.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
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
        _filtering = true;
        try
        {
            PlaylistList.ItemsSource = search.Length == 0
                ? _all
                : _all.Where(item => item.Name.Contains(
                        search,
                        StringComparison.CurrentCultureIgnoreCase)
                    || item.Detail.Contains(
                        search,
                        StringComparison.CurrentCultureIgnoreCase)).ToArray();
            PlaylistList.SelectedItem = PlaylistList.Items.Contains(_selected) ? _selected : null;
        }
        finally { _filtering = false; }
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
        if (!_filtering && PlaylistList.SelectedItem is Row selected) _selected = selected;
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
