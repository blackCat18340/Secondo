using ScreenBridge.Host.Input;
using System.Windows.Automation;
using System.Windows.Media.Imaging;

namespace ScreenBridge.App;

public partial class VirtualDeckEditor
{
    private readonly CancellationTokenSource _spotifyTargetLifetime = new();
    private readonly Dictionary<string, Task<string>> _spotifyTargetNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BitmapImage> _spotifyPreviewCovers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task> _spotifyPreviewCoverLoads = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _spotifyPreviewCoverGate = new(3);

    internal Func<string, CancellationToken, Task<string>> SpotifyTargetNameReader { get; set; }
        = SpotifyClient.TargetNameAsync;

    internal Func<string, CancellationToken, Task<string>> SpotifyPreviewCoverReader { get; set; }
        = SpotifyClient.CoverAsync;

    private void BuildSpotifyDisplayPreview(Grid face, VirtualDeckButton button, Color accent)
    {
        bool playlist = IsPlaylistAction(button);
        var state = DisplayPreview(playlist);
        BitmapImage? image = null;
        if (playlist && button.Actions.FirstOrDefault(IsSpotifyTarget) is { } action)
        {
            string uri = SpotifyTargetUri(action);
            if (Setting(action, "targetNameUri").Equals(uri, StringComparison.OrdinalIgnoreCase)
                && Setting(action, "targetName") is { Length: > 0 } name) state.Title = name;
            _spotifyPreviewCovers.TryGetValue(uri, out image);
            if (image == null && IsLoaded && SpotifyClient.PlayableUri(uri) != null
                && !_spotifyTargetLifetime.IsCancellationRequested
                && !_spotifyPreviewCoverLoads.ContainsKey(uri))
                _spotifyPreviewCoverLoads[uri] = LoadSpotifyPreviewCoverAsync(uri);
        }
        VirtualDeckDisplayKey.Build(face, button, state, image, new SolidColorBrush(accent),
            GetDeckGridMetrics().CellSize, VirtualDeckGlyphs.For(button.Icon), _layout.KeyScale);
    }

    private async Task LoadSpotifyPreviewCoverAsync(string uri)
    {
        // Let the key finish rendering before a memory-cache hit updates it.
        await Task.Yield();
        var ct = _spotifyTargetLifetime.Token;
        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (attempt > 0) await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
                BitmapImage? image = null;
                await _spotifyPreviewCoverGate.WaitAsync(ct);
                try { image = VirtualDeckOverlayWindow.StateImage(await SpotifyPreviewCoverReader(uri, ct)); }
                catch (Exception error) when (error is HttpRequestException or IOException
                    or InvalidOperationException or TimeoutException or FormatException or NotSupportedException) { }
                finally { _spotifyPreviewCoverGate.Release(); }
                ct.ThrowIfCancellationRequested();
                if (image == null) continue;
                _spotifyPreviewCovers[uri] = image;
                UpdateSpotifyPreviewFaces(uri);
                if (SelectedAction() is { } selected && SpotifyTargetUri(selected).Equals(uri, StringComparison.OrdinalIgnoreCase)) UpdateSelectedSpotifyCover();
                return;
            }
        }
        catch (OperationCanceledException) { }
    }

    private void UpdateSpotifyPreviewFaces(string uri)
    {
        if (!IsLoaded || _spotifyTargetLifetime.IsCancellationRequested) return;
        // Preserve the outer key and its drag/click handlers when art arrives.
        foreach (var view in DeckCanvas.Children.OfType<Border>())
        {
            if (view.Tag is not VirtualDeckButton button
                || button.Actions.FirstOrDefault(IsSpotifyTarget) is not { } action
                || !SpotifyTargetUri(action).Equals(uri, StringComparison.OrdinalIgnoreCase)
                || view.Child is not Grid content || content.Children.Count == 0
                || content.Children[0] is not Grid face) continue;
            face.Children.Clear();
            BuildSpotifyDisplayPreview(face, button, PreviewControlAccent(button));
        }
    }

    private static bool IsSpotifyTarget(VirtualDeckAction action) =>
        action.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase)
        && action.Value.Equals("play", StringComparison.OrdinalIgnoreCase);

    private static string SpotifyTargetUri(VirtualDeckAction action) =>
        SpotifyClient.PlayableUri(Setting(action, "uri")) ?? Setting(action, "uri").Trim();

    private void RefreshSpotifyTarget(VirtualDeckAction action)
    {
        string uri = SpotifyTargetUri(action);
        string name = Setting(action, "targetNameUri").Equals(uri, StringComparison.OrdinalIgnoreCase)
            ? Setting(action, "targetName") : "";
        var listed = _spotifyLibrary?.FirstOrDefault(item => item.Uri.Equals(uri, StringComparison.OrdinalIgnoreCase));
        if (listed is { Name.Length: > 0 })
        {
            name = listed.Name;
            RememberSpotifyTargetName(action, uri, name);
            UpdateSpotifyPreviewFaces(uri);
        }
        // Old settings still work while the name is being resolved. The
        // lookup does not block editing or ask the playback API.
        ShowSpotifyTargetName(name.Length > 0 ? name
            : uri.Length == 0 ? LocalizationManager.Text("選擇播放清單", "Choose a playlist")
            : uri.StartsWith("spotify:album:", StringComparison.OrdinalIgnoreCase) ? LocalizationManager.Text("專輯", "Album")
            : uri.StartsWith("spotify:track:", StringComparison.OrdinalIgnoreCase) ? LocalizationManager.Text("歌曲", "Track")
            : LocalizationManager.Text("播放清單", "Playlist"));
        if (name.Length == 0 && uri.Length > 0 && !_spotifyTargetLifetime.IsCancellationRequested)
            _ = ResolveSpotifyTargetNameAsync(action, uri);
    }

    private void ShowSpotifyTargetName(string name)
    {
        SpotifyTargetNameText.Text = name;
        UpdateSelectedSpotifyCover();
        SpotifyPickButton.ToolTip = name;
        AutomationProperties.SetName(SpotifyPickButton, name);
    }

    private async Task ResolveSpotifyTargetNameAsync(VirtualDeckAction action, string uri)
    {
        try
        {
            if (!_spotifyTargetNames.TryGetValue(uri, out var pending))
            {
                pending = SpotifyTargetNameReader(uri, _spotifyTargetLifetime.Token);
                _spotifyTargetNames[uri] = pending;
            }
            string name = await pending;
            if (_spotifyTargetLifetime.IsCancellationRequested || name.Length == 0
                || !IsSpotifyTarget(action)
                || !SpotifyTargetUri(action).Equals(uri, StringComparison.OrdinalIgnoreCase)
                || Setting(action, "targetNameUri").Equals(uri, StringComparison.OrdinalIgnoreCase)
                    && Setting(action, "targetName").Length > 0) return;
            RememberSpotifyTargetName(action, uri, name);
            if (ReferenceEquals(SelectedAction(), action)
                && SpotifyTargetPanel.Visibility == Visibility.Visible)
            {
                ShowSpotifyTargetName(name);
                SyncLegacyAction();
            }
            UpdateSpotifyPreviewFaces(uri);
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException
            or IOException or InvalidOperationException or TimeoutException)
        {
            // A name lookup must not prevent configuring or playing a key.
        }
    }

    private static void RememberSpotifyTargetName(VirtualDeckAction action, string uri, string name)
    {
        action.Settings["targetName"] = name;
        action.Settings["targetNameUri"] = uri;
    }

    private void SetSpotifyTarget(VirtualDeckAction action, string uri, string name = "")
    {
        action.Settings["uri"] = SpotifyClient.PlayableUri(uri) ?? uri.Trim();
        action.Settings.Remove("targetName");
        action.Settings.Remove("targetNameUri");
        if (name.Length > 0) RememberSpotifyTargetName(action, SpotifyTargetUri(action), name);
        bool previous = _updatingInspector;
        _updatingInspector = true;
        try { ActionValue2TextBox.Text = action.Settings["uri"]; }
        finally { _updatingInspector = previous; }
        RefreshSpotifyTarget(action);
        SyncLegacyAction();
        RenderDeck();
    }

    private void SpotifyLink_Click(object sender, RoutedEventArgs eventArgs)
    {
        if (SelectedAction() is not { } action || !IsSpotifyTarget(action)) return;
        var prompt = new TextPromptDialog(LocalizationManager.Text("Spotify 連結", "Spotify link"),
            LocalizationManager.Text("播放清單、專輯或歌曲連結", "Playlist, album or track link"),
            Setting(action, "uri")) { Owner = this };
        if (prompt.ShowDialog() != true) return;
        if (SpotifyClient.PlayableUri(prompt.Value) is not { } uri)
        {
            MessageBox.Show(this, LocalizationManager.Text("請使用有效的 Spotify 連結。", "Use a valid Spotify link."),
                "Spotify", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        SetSpotifyTarget(action, uri);
    }

    private VirtualDeckPlaylistWindow.Row[] _inlineSpotifyRows = [];
    private bool _updatingInlineSpotify;
    private readonly Dictionary<string, VirtualDeckPlaylistWindow.Row> _inlineSpotifyCache = new(StringComparer.OrdinalIgnoreCase);

    private void UpdateSelectedSpotifyCover()
    {
        if (SelectedAction() is not { } action || !IsSpotifyTarget(action)) return;
        string uri = SpotifyTargetUri(action);
        SpotifyTargetCover.Source = _spotifyPreviewCovers.GetValueOrDefault(uri);
        var listed = _spotifyLibrary?.FirstOrDefault(item => item.Uri.Equals(uri, StringComparison.OrdinalIgnoreCase));
        if (SpotifyTargetCover.Source == null && listed != null) SpotifyTargetCover.Source = VirtualDeckPlaylistWindow.Row.From(listed).Cover;
        SpotifyTargetDetailText.Text = listed != null ? VirtualDeckPlaylistWindow.Row.From(listed).Detail
            : uri.StartsWith("spotify:album:", StringComparison.OrdinalIgnoreCase) ? LocalizationManager.Text("專輯", "Album")
            : uri.StartsWith("spotify:track:", StringComparison.OrdinalIgnoreCase) ? LocalizationManager.Text("歌曲", "Track")
            : uri.Length > 0 ? LocalizationManager.Text("播放清單", "Playlist") : LocalizationManager.Text("選取播放目標", "Choose what to play");
        if (SpotifyTargetCover.Source == null && uri.Length > 0 && IsLoaded && !_spotifyPreviewCoverLoads.ContainsKey(uri))
            _spotifyPreviewCoverLoads[uri] = LoadSpotifyPreviewCoverAsync(uri);
    }

    private void ShowInlineSpotifyPicker(VirtualDeckAction action)
    {
        _inlineSpotifyRows = (_spotifyLibrary ?? []).Select(item =>
        {
            if (!_inlineSpotifyCache.TryGetValue(item.Uri, out var row))
                _inlineSpotifyCache[item.Uri] = row = VirtualDeckPlaylistWindow.Row.From(item);
            return row;
        }).ToArray();
        SpotifyInlinePicker.Visibility = Visibility.Visible;
        _updatingInlineSpotify = true;
        SpotifyInlineSearch.Clear();
        SpotifyInlineList.ItemsSource = _inlineSpotifyRows;
        SpotifyInlineList.SelectedItem = _inlineSpotifyRows.FirstOrDefault(row => row.Source?.Uri.Equals(SpotifyTargetUri(action), StringComparison.OrdinalIgnoreCase) == true);
        if (SpotifyInlineList.SelectedItem != null) SpotifyInlineList.ScrollIntoView(SpotifyInlineList.SelectedItem);
        _updatingInlineSpotify = false;
        SpotifyInlineSearch.Focus();
    }

    private async void SpotifyInlineCover_Loaded(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: VirtualDeckPlaylistWindow.Row row }) await LoadInlineSpotifyCoverAsync(row);
    }

    private async Task LoadInlineSpotifyCoverAsync(VirtualDeckPlaylistWindow.Row row)
    {
        var ct = _spotifyTargetLifetime.Token;
        try
        {
            await _spotifyPreviewCoverGate.WaitAsync(ct);
            try { await row.EnsureCoverAsync(SpotifyPreviewCoverReader, ct); }
            finally { _spotifyPreviewCoverGate.Release(); }
        }
        catch (OperationCanceledException) { }
    }

    private void SpotifyInlineSearch_Changed(object sender, TextChangedEventArgs args)
    {
        if (_updatingInlineSpotify || SpotifyInlineList == null) return;
        string query = SpotifyInlineSearch.Text.Trim();
        var selected = SelectedAction();
        _updatingInlineSpotify = true;
        var rows = _inlineSpotifyRows.Where(row => row.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || row.Detail.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        SpotifyInlineList.ItemsSource = rows;
        SpotifyInlineList.SelectedItem = rows.FirstOrDefault(row => selected != null && row.Source?.Uri.Equals(SpotifyTargetUri(selected), StringComparison.OrdinalIgnoreCase) == true);
        _updatingInlineSpotify = false;
    }

    private void SpotifyInline_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_updatingInlineSpotify || SelectedAction() is not { } action || SpotifyInlineList.SelectedItem is not VirtualDeckPlaylistWindow.Row { Source: { } playlist }) return;
        if (SpotifyInlineList.SelectedItem is VirtualDeckPlaylistWindow.Row { Cover: BitmapImage image }) _spotifyPreviewCovers[playlist.Uri] = image;
        SetSpotifyTarget(action, playlist.Uri, playlist.Name);
        SpotifyInlinePicker.Visibility = Visibility.Collapsed;
    }
}

