using ScreenBridge.Host.Input;

namespace ScreenBridge.App;

public partial class VirtualDeckEditor
{
    private readonly Dictionary<string, VirtualDeckTrackListState> _trackListPreviews = new();
    private readonly Dictionary<string, DateTime> _trackListPreviewReads = new();
    private readonly HashSet<string> _trackListPreviewPending = new();
    private readonly CancellationTokenSource _trackListPreviewLifetime = new();
    private readonly System.Windows.Threading.DispatcherTimer _trackListPreviewTimer = new()
        { Interval = TimeSpan.FromSeconds(2) };

    private void InitializeTrackListPreview()
    {
        _trackListPreviewTimer.Tick += (_, _) =>
        {
            if (_page == null) return;
            foreach (VirtualDeckButton key in _page.Buttons.Where(key => key.Control == VirtualDeckButton.TrackListControl).ToArray())
                _ = RefreshTrackListPreviewAsync(key);
        };
        Loaded += (_, _) => _trackListPreviewTimer.Start();
        Closed += (_, _) => { _trackListPreviewTimer.Stop(); _trackListPreviewLifetime.Cancel(); };
    }

    private void UpdateTrackListEditor()
    {
        if (TrackListSettingsPanel == null) return;
        bool list = _selected?.Control == VirtualDeckButton.TrackListControl;
        TrackListSettingsPanel.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
        // The add rows live inside the list now, so hiding the list hides
        // them with it.
        ActionListRow.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
        BehaviourInspectorExpander.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
        if (!list || _selected == null) return;
        ActionsInspectorExpander.Visibility = Visibility.Visible;
        ActionModeRow.Visibility = AdvancedActionExpander.Visibility = Visibility.Collapsed;
        bool previous = _updatingInspector;
        _updatingInspector = true;
        try
        {
            if (VirtualDeckTrackListOptions.Action(_selected) is VirtualDeckAction action)
            {
                action.Settings.Remove("source"); action.Settings.Remove("uri"); action.Settings.Remove("playlistName");
            }
            TrackListFontSizeTextBox.Text = VirtualDeckTrackListOptions.FontSize(_selected).ToString(CultureInfo.InvariantCulture);
            TrackListCoverSizeTextBox.Text = VirtualDeckTrackListOptions.CoverSize(_selected).ToString(CultureInfo.InvariantCulture);
            TrackListArtistCheckBox.IsChecked = VirtualDeckTrackListOptions.ShowArtist(_selected);
        }
        finally { _updatingInspector = previous; }
        _ = RefreshTrackListPreviewAsync(_selected);
    }

    private async Task RefreshTrackListPreviewAsync(VirtualDeckButton key)
    {
        if (!IsLoaded || !SpotifyClient.IsConnected || SpotifyClient.NeedsReconnect || _trackListPreviewPending.Contains(key.Id)) return;
        if (_trackListPreviewReads.TryGetValue(key.Id, out DateTime last) && (DateTime.UtcNow - last).TotalSeconds < 2) return;
        _trackListPreviewReads[key.Id] = DateTime.UtcNow;
        _trackListPreviewPending.Add(key.Id);
        try
        {
            VirtualDeckState state = await SpotifyClient.ReadTrackListAsync(key, _trackListPreviewLifetime.Token);
            if (state.TrackList != null && IsLoaded)
            {
                string before = System.Text.Json.JsonSerializer.Serialize(_trackListPreviews.GetValueOrDefault(key.Id));
                _trackListPreviews[key.Id] = state.TrackList;
                if (_page?.Buttons.Contains(key) == true && before != System.Text.Json.JsonSerializer.Serialize(state.TrackList))
                    UpdateTrackListFace(key);
            }
        }
        catch (OperationCanceledException) { }
        finally { _trackListPreviewPending.Remove(key.Id); }
    }

    /// <summary>
    /// Show a freshly read track list on the key that asked for it.
    /// </summary>
    /// <remarks>
    /// This used to call <c>RenderDeck</c>, which clears the canvas and
    /// builds every key again. A background preview read finishing is not a
    /// layout change, and rebuilding the canvas threw away the very element
    /// the pointer was holding: a list landing mid-drag ended the drag, and
    /// a cover arriving onto a key whose container had just been replaced
    /// landed on an element no longer in the tree. The face updates itself
    /// in place, which is what the desktop deck already does with it.
    /// </remarks>
    private void UpdateTrackListFace(VirtualDeckButton key)
    {
        foreach (Border view in DeckCanvas.Children.OfType<Border>())
        {
            if (view.Tag is not VirtualDeckButton tagged || tagged.Id != key.Id) continue;
            if (Descendant<VirtualDeckTrackListFace>(view) is { } face)
                face.Update(key, TrackListPreviewState(key), GetDeckGridMetrics().CellSize);
        }
    }

    private static T? Descendant<T>(DependencyObject root) where T : DependencyObject
    {
        int children = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < children; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) return match;
            if (Descendant<T>(child) is { } found) return found;
        }
        return null;
    }

    private VirtualDeckTrackListState TrackListPreviewState(VirtualDeckButton key)
    {
        return _trackListPreviews.GetValueOrDefault(key.Id) ?? new()
            { Message = SpotifyClient.IsConnected ? "loading" : "disconnected" };
    }

    private void TrackListAppearance_KeyDown(object sender, KeyEventArgs e)
    { if (e.Key == Key.Enter) { TrackListAppearance_Changed(sender, e); e.Handled = true; } }

    private void TrackListAppearance_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector || _selected?.Control != VirtualDeckButton.TrackListControl
            || VirtualDeckTrackListOptions.Action(_selected) is not VirtualDeckAction action) return;
        if (int.TryParse(TrackListFontSizeTextBox.Text, out int font)) action.Settings["fontSize"] = Math.Clamp(font, 10, 36).ToString(CultureInfo.InvariantCulture);
        if (int.TryParse(TrackListCoverSizeTextBox.Text, out int cover)) action.Settings["coverSize"] = Math.Clamp(cover, 24, 80).ToString(CultureInfo.InvariantCulture);
        action.Settings["showArtist"] = TrackListArtistCheckBox.IsChecked == true ? "true" : "false";
        UpdateTrackListEditor(); SyncLegacyAction(); RenderDeck();
    }
}
