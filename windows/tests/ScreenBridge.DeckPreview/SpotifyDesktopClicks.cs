using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenBridge.App;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct PointerPoint { internal int X, Y; }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointerPoint point);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr info);
    private static void TestSpotifyDesktopClicks(string output)
    {
        Directory.CreateDirectory(output);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        using var api = new DesktopSpotifyApi();
        using var fixtureHttp = new HttpClient(api);
        HttpClient previousHttp = SpotifyClient.Http;
        TimeSpan previousAge = SpotifyClient.BackgroundReadMaxAge;
        string? previousUsageDirectory = SpotifyUsage.DirectoryPath;
        string? previousDiskDirectory = SpotifyDiskCache.DirectoryPath;
        string oldApi = SpotifyClient.ApiBase, oldStore = SpotifyStore.TargetName;
        ISpotifyDesktopApp oldDesktop = SpotifyClient.DesktopApp;
        ISpotifyLocalMedia oldLocal = SpotifyClient.LocalMedia;
        VirtualDeckOverlayWindow? deck = null;
        var results = new List<string>();
        try
        {
            SpotifyClient.ApiBase = api.Root + "v1/";
            SpotifyClient.Http = fixtureHttp;
            SpotifyUsage.DirectoryPath = null;
            SpotifyDiskCache.DirectoryPath = null;
            if (Scenario.StartsWith("spotify-follow", StringComparison.Ordinal))
                SpotifyClient.BackgroundReadMaxAge = TimeSpan.FromMilliseconds(250);
            SpotifyClient.DesktopApp = new DesktopSpotifyApp();
            SpotifyClient.LocalMedia = new NoLocalMedia();
            SpotifyStore.TargetName = "ScreenBridge/VirtualDeck/SpotifyDesktopClicks/" + Guid.NewGuid().ToString("N");
            SpotifyStore.Save(new SpotifySettings
            {
                ClientId = "0123456789abcdef0123456789abcdef",
                AccessToken = "fixture", RefreshToken = "fixture", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
            });
            VirtualDeckButton Playlist(string uri, int column) => new()
            {
                Column = column, Action = "spotify", Value = "play", Icon = "spotifylist", Title = uri,
                Actions = [new() { Type = "spotify", Value = "play", Settings = new() { ["uri"] = uri } }],
            };
            var first = Playlist("spotify:playlist:first", 0);
            var second = Playlist("spotify:playlist:second", 1);
            var tracks = new VirtualDeckButton
            {
                Column = 2, ColumnSpan = 3, RowSpan = 2, Control = VirtualDeckButton.TrackListControl,
                Action = "spotify", Value = "trackList", Actions = [new() { Type = "spotify", Value = "trackList" }],
            };
            var nowPlaying = new VirtualDeckButton { Row = 1, ColumnSpan = 2, Action = "spotify", Value = "nowPlaying",
                Actions = [new() { Type = "spotify", Value = "nowPlaying" }] };
            var page = new VirtualDeckPage { Name = "Spotify", Buttons = [first, second, tracks, nowPlaying] };
            deck = new VirtualDeckOverlayWindow(new VirtualDeckLayout { Columns = 5, Rows = 2, Pages = [page] });
            foreach (string timerName in new[] { "_profileTimer" })
                ((DispatcherTimer)typeof(VirtualDeckOverlayWindow).GetField(timerName, flags)!.GetValue(deck)!).Stop();
            deck.Left = -4000; deck.Top = -4000; deck.Show(); Pump();
            var views = (Dictionary<string, Button>)typeof(VirtualDeckOverlayWindow).GetField("_keyViews", flags)!.GetValue(deck)!;
            var states = (Dictionary<string, VirtualDeckState>)typeof(VirtualDeckOverlayWindow).GetField("_states", flags)!.GetValue(deck)!;
            var toggles = (Dictionary<string, bool>)typeof(VirtualDeckOverlayWindow).GetField("_toggleStates", flags)!.GetValue(deck)!;
            Until(() => states.TryGetValue(tracks.Id, out var list) && list.TrackList?.Rows.Count > 0);
            Check("initial track list follows the current playlist", states[tracks.Id].TrackList!.Rows[0].Title == "first song");

            typeof(VirtualDeckOverlayWindow).GetField("_holdConsumed", flags)!.SetValue(deck, true);
            toggles[second.Id] = false;
            var acceptance = Stopwatch.StartNew();
            var mouseDown = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
            views[second.Id].RaiseEvent(mouseDown);
            views[second.Id].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(() => api.PlayRequests == 1);
            Check("one normal click after a long press executes exactly once", api.PlayRequests == 1);
            Until(() => states.TryGetValue(second.Id, out var state) && state.Active);
            Check("accepted playback clears a conflicting pending toggle", !toggles.ContainsKey(second.Id));
            Check("playlist acceptance does not wait for artwork", acceptance.Elapsed < TimeSpan.FromSeconds(1));
            Until(() => states[tracks.Id].TrackList?.Rows.FirstOrDefault()?.Title == "second song");
            Check("the list switches without a timer tick", states[tracks.Id].TrackList!.Rows[0].Title == "second song");
            Until(() => !states[first.Id].Active);
            Check("the old playlist key becomes inactive", !states[first.Id].Active);
            Check("the selected playlist key becomes active", states[second.Id].Active);
            Check("now-playing metadata is updated before its slow artwork", states[nowPlaying.Id].Title == "second song"
                && states[nowPlaying.Id].IconData.Length == 0);
            SaveAuditBitmap(Path.Combine(output, "playlist-switched.png"), CaptureAuditElement(deck, (int)deck.ActualWidth, (int)deck.ActualHeight));

            bool isolateSlowRead = Scenario.EndsWith("-isolated", StringComparison.Ordinal);
            if (!isolateSlowRead)
            {
                api.BlockNextPlayerRead();
                SpotifyClient.NotifyPlaybackChanged();
                Until(() => api.PlayerReadBlocked);
            }
            views[first.Id].RaiseEvent(mouseDown);
            views[first.Id].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(() => api.PlayRequests == 2);
            api.ReleasePlayerRead();
            Until(() => states[tracks.Id].TrackList?.Rows.FirstOrDefault()?.Title == "first song");
            Check(isolateSlowRead ? "a normal playlist switch updates Tracks"
                : "an old in-flight poll cannot restore the previous playlist",
                states[tracks.Id].TrackList!.Rows[0].Title == "first song");
            if (isolateSlowRead) results.Add("NOT RUN slow-read race; tested separately by the original non-isolated scenario.");

            long beforePause = states[first.Id].Sequence;
            views[first.Id].RaiseEvent(mouseDown);
            views[first.Id].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(() => api.PauseRequests == 1);
            Until(() => !api.Playing && states.TryGetValue(first.Id, out var state)
                && state.Sequence > beforePause && state.StateKnown && state.Active);
            Check("pressing the current playlist pauses without restarting", api.PlayRequests == 2 && api.PauseRequests == 1);
            Check("pausing retains the current playlist indicator", states[first.Id].Active);
            views[first.Id].RaiseEvent(mouseDown);
            views[first.Id].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(() => api.PlayRequests == 3 && api.Playing);
            Check("pressing the paused playlist resumes", api.PlayRequests == 3 && api.Playing);

            if (Scenario.StartsWith("spotify-follow", StringComparison.Ordinal))
            {
                api.Context = "spotify:playlist:external";
                var changedAt = Stopwatch.StartNew();
                Until(() => states[tracks.Id].TrackList?.Rows.FirstOrDefault()?.Title == "external song");
                Check("a playlist absent from all keys replaces the desktop list without a deck command",
                    states[tracks.Id].TrackList!.Rows.Count == 1 && api.PlayRequests == 3);
                Until(() => !states[first.Id].Active && !states[second.Id].Active);
                Check("external playback does not leave the old playlist buttons ON", !states[first.Id].Active && !states[second.Id].Active);
                results.Add($"INFO external cloud-only fixture refresh: {changedAt.Elapsed.TotalMilliseconds:F0} ms");
                SaveAuditBitmap(Path.Combine(output, "external-playlist.png"), CaptureAuditElement(deck, (int)deck.ActualWidth, (int)deck.ActualHeight));
                File.WriteAllLines(Path.Combine(output, "result.txt"), results);
                return;
            }

            // Drive the actual WPF event route with a real pointer, not just
            // ExecuteLevelAsync: rebuilding the track during MouseMove used
            // to detach the captured geometry and send zero on MouseUp.
            deck.Left = SystemParameters.WorkArea.Left + 80;
            deck.Top = SystemParameters.WorkArea.Top + 80;
            deck.Width = 900; deck.Height = 450;
            deck.Activate(); Pump();
            SpotifyClient.RequestObserverRefresh();
            Until(() => states.TryGetValue(nowPlaying.Id, out var musicState) && musicState.Progress >= 0);
            Button music = views[nowPlaying.Id];
            var findTrack = typeof(VirtualDeckOverlayWindow).GetMethod("Tagged", BindingFlags.Static | BindingFlags.NonPublic)!;
            FrameworkElement track = (FrameworkElement)findTrack.Invoke(null, [music, "progress"])!;
            Check("music progress track has a usable hit area", track.ActualWidth > 100 && track.ActualHeight > 12);
            GetCursorPos(out PointerPoint original);
            int pauses = api.PauseRequests, plays = api.PlayRequests;
            bool nativePointer = Scenario.StartsWith("spotify-clicks", StringComparison.Ordinal);
            Point simulated = new();
            try
            {
                Move(.2);
                if (nativePointer) mouse_event(2, 0, 0, 0, UIntPtr.Zero);
                else typeof(VirtualDeckOverlayWindow).GetMethod("BeginScrub", flags)!.Invoke(deck, [music, nowPlaying, simulated]);
                Pump();
                Check("pointer press captures the progress control", typeof(VirtualDeckOverlayWindow)
                    .GetField("_scrubbing", flags)!.GetValue(deck) != null);
                Move(.5);
                var arriving = JsonSerializer.Deserialize<VirtualDeckState>(JsonSerializer.Serialize(states[nowPlaying.Id]))!;
                arriving.IconData = Cover();
                typeof(VirtualDeckOverlayWindow).GetMethod("ApplyState", flags)!.Invoke(deck, [arriving]);
                Pump(); Move(.75);
                Check("drag keeps the original progress element attached", ReferenceEquals(track, findTrack.Invoke(null, [music, "progress"])));
                Check("drag preview follows input without an API request or canonical-state mutation",
                    track.DataContext is double preview && preview > .70 && states[nowPlaying.Id].Progress < .70 && api.SeekRequests == 0);
                if (nativePointer) mouse_event(4, 0, 0, 0, UIntPtr.Zero);
                else _ = (Task)typeof(VirtualDeckOverlayWindow).GetMethod("FinishScrubAsync", flags)!.Invoke(deck, [music, nowPlaying, simulated])!;
                Pump();
                Until(() => api.SeekRequests == 1);
                Check("release sends the requested seek instead of zero (actual " + api.LastSeekMs + " ms)", Math.Abs(api.LastSeekMs - 15000) < 250);
                SpotifyClient.RequestObserverRefresh();
                Check("stale zero progress does not overwrite the seek preview", track.DataContext is double held && held > .70);
                Until(() => api.StaleSeekReads == 0);
                SpotifyClient.RequestObserverRefresh();
                Until(() => states[nowPlaying.Id] is { Progress: > .70, Quality: "confirmed" });
                Check("confirmed playback retains the requested position", states[nowPlaying.Id].Progress > .70);
                Check("scrubbing never triggers play or pause", api.PauseRequests == pauses && api.PlayRequests == plays);
                deck.Width += 40; Pump();
                var metrics = (ValueTuple<string, double, double>)((Grid)music.Content).Tag;
                double cell = (double)typeof(VirtualDeckOverlayWindow).GetField("_cellSize", flags)!.GetValue(deck)!;
                FrameworkElement resized = (FrameworkElement)findTrack.Invoke(null, [music, "progress"])!;
                Check("resize uses current playback metrics and does not reset progress", Math.Abs(metrics.Item2 - cell) < .01
                    && resized.DataContext is double progress && progress > .70);
                SaveAuditBitmap(Path.Combine(output, "seek-confirmed.png"), CaptureAuditElement(deck, (int)deck.ActualWidth, (int)deck.ActualHeight));
            }
            finally { if (nativePointer) { mouse_event(4, 0, 0, 0, UIntPtr.Zero); SetCursorPos(original.X, original.Y); } }
            void Move(double fraction)
            {
                if (!nativePointer)
                {
                    simulated = track.TranslatePoint(new Point(track.ActualWidth * fraction, track.ActualHeight / 2), music);
                    if (typeof(VirtualDeckOverlayWindow).GetField("_scrubbing", flags)!.GetValue(deck) != null)
                        typeof(VirtualDeckOverlayWindow).GetMethod("Scrub", flags)!.Invoke(deck, [music, simulated]);
                    Pump();
                    return;
                }
                Point point = track.PointToScreen(new Point(track.ActualWidth * fraction, track.ActualHeight / 2));
                if (!SetCursorPos((int)point.X, (int)point.Y) || !GetCursorPos(out PointerPoint moved)
                    || Math.Abs(moved.X - point.X) > 2 || Math.Abs(moved.Y - point.Y) > 2)
                {
                    File.WriteAllLines(Path.Combine(output, "result.txt"), results.Append("BLOCKED OS pointer movement did not reach the WPF test window."));
                    throw new UiTestBlockedException("OS pointer movement did not reach the WPF test window.");
                }
                Pump(); Thread.Sleep(30); Pump();
            }

            File.WriteAllLines(Path.Combine(output, "result.txt"), results);
        }
        catch (Exception error)
        {
            results.Add((error is UiTestBlockedException ? "BLOCKED " : "FAIL ") + error.Message);
            results.Add($"INFO fixture requests: play={api.PlayRequests}; pause={api.PauseRequests}; "
                + $"seek={api.SeekRequests}; playerReadBlocked={api.PlayerReadBlocked}");
            File.WriteAllLines(Path.Combine(output, "result.txt"), results);
            throw;
        }
        finally
        {
            api.ReleasePlayerRead();
            deck?.Shutdown();
            SpotifyStore.Clear();
            SpotifyStore.TargetName = oldStore;
            SpotifyClient.ApiBase = oldApi;
            SpotifyClient.DesktopApp = oldDesktop;
            SpotifyClient.LocalMedia = oldLocal;
            SpotifyClient.Http = previousHttp;
            SpotifyClient.BackgroundReadMaxAge = previousAge;
            SpotifyUsage.DirectoryPath = previousUsageDirectory;
            SpotifyDiskCache.DirectoryPath = previousDiskDirectory;
            SpotifyUsage.Reset();
        }

        void Check(string label, bool passed)
        {
            if (!passed) throw new InvalidOperationException(label);
            results.Add("PASS " + label);
        }
        static void Until(Func<bool> condition)
        {
            var timeout = Stopwatch.StartNew();
            while (!condition())
            {
                if (timeout.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("Desktop Spotify click did not complete.");
                Pump(); Thread.Sleep(5);
            }
        }
    }

    private sealed class UiTestBlockedException(string message) : Exception(message);

    private sealed class DesktopSpotifyApp : ISpotifyDesktopApp
    {
        public string DeviceName => "Fixture PC";
        public bool IsRunning => true;
        public void Start() { }
    }

    private sealed class DesktopSpotifyApi : HttpMessageHandler
    {
        private TaskCompletionSource? _playerRelease;
        public string Root { get; } = "http://127.0.0.1:28201/";
        public string Context = "spotify:playlist:first";
        public bool Playing = true;
        public int PlayRequests, PauseRequests, ArtRequests;
        public int SeekRequests, LastSeekMs, ProgressMs = 200, StaleSeekReads;
        public bool PlayerReadBlocked;
        public bool RejectPlay;
        public void BlockNextPlayerRead() { PlayerReadBlocked = false; _playerRelease = new(TaskCreationOptions.RunContinuationsAsynchronously); }
        public void ReleasePlayerRead() { _playerRelease?.TrySetResult(); }
        protected override void Dispose(bool disposing) { ReleasePlayerRead(); base.Dispose(disposing); }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string path = request.RequestUri!.AbsolutePath;
            string body = "{}";
            int status = 200;
            if (request.Method == HttpMethod.Get && path == "/v1/me/player/devices")
                body = "{\"devices\":[{\"id\":\"pc\",\"type\":\"computer\",\"name\":\"Fixture PC\",\"is_active\":true}]}";
            else if (request.Method == HttpMethod.Get && path == "/v1/me/player")
            {
                body = JsonSerializer.Serialize(new { is_playing = Playing, context = new { uri = Context },
                    progress_ms = StaleSeekReads > 0 ? 0 : ProgressMs,
                    device = new { id = "pc", type = "computer", name = "Fixture PC" },
                    item = new { id = Context.Split(':')[2], uri = "spotify:track:" + Context.Split(':')[2],
                        name = Context.Split(':')[2] + " song", duration_ms = 20000,
                        album = new { images = new[] { new { url = Root + "art/" + Context.Split(':')[2], width = 300 } } } } });
                if (StaleSeekReads > 0) Interlocked.Decrement(ref StaleSeekReads);
                if (_playerRelease is { } release && !PlayerReadBlocked)
                {
                    PlayerReadBlocked = true;
                    await release.Task.WaitAsync(ct);
                    _playerRelease = null;
                }
            }
            else if (request.Method == HttpMethod.Put && path == "/v1/me/player/play")
            {
                if (RejectPlay)
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    { Content = new StringContent("{\"error\":{\"message\":\"Fixture unavailable\"}}"), RequestMessage = request };
                string value = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
                if (value.Length > 0)
                {
                    using var document = JsonDocument.Parse(value);
                    Context = document.RootElement.GetProperty("context_uri").GetString()!;
                }
                Playing = true; Interlocked.Increment(ref PlayRequests); status = 204;
            }
            else if (request.Method == HttpMethod.Put && path == "/v1/me/player/pause")
            { Playing = false; Interlocked.Increment(ref PauseRequests); status = 204; }
            else if (request.Method == HttpMethod.Put && path == "/v1/me/player/seek")
            {
                string position = request.RequestUri.Query.TrimStart('?').Split('&').First(part => part.StartsWith("position_ms=", StringComparison.Ordinal)).Split('=')[1];
                LastSeekMs = ProgressMs = int.Parse(position);
                StaleSeekReads = 2; Interlocked.Increment(ref SeekRequests); status = 204;
            }
            else if (path.Contains("/items", StringComparison.Ordinal))
            {
                string playlist = path.Split('/')[3];
                body = JsonSerializer.Serialize(new { items = new[] { new { item = new { uri = "spotify:track:" + playlist,
                    name = playlist + " song", artists = Array.Empty<object>() } } }, next = (string?)null });
            }
            else if (path.StartsWith("/art/", StringComparison.Ordinal))
            { Interlocked.Increment(ref ArtRequests); await Task.Delay(1500, ct); body = "image"; }
            return new HttpResponseMessage((HttpStatusCode)status)
            { Content = new StringContent(status == 204 ? "" : body, Encoding.UTF8, "application/json"), RequestMessage = request };
        }
    }
}
