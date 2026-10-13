using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using ScreenBridge.App;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint handle);
    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint handle);

    private static void TestSpotifyResponsiveness(string output)
    {
        Directory.CreateDirectory(output);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        using var api = new DesktopSpotifyApi();
        using var http = new HttpClient(api);
        var oldHttp = SpotifyClient.Http;
        var oldMedia = SpotifyClient.LocalMedia;
        var oldDesktop = SpotifyClient.DesktopApp;
        string oldApi = SpotifyClient.ApiBase, oldStore = SpotifyStore.TargetName;
        var oldUsage = SpotifyUsage.DirectoryPath;
        var oldDisk = SpotifyDiskCache.DirectoryPath;
        var oldAge = SpotifyClient.BackgroundReadMaxAge;
        VirtualDeckOverlayWindow? deck = null;
        var checks = new List<string>();
        var media = new UiBlockingSpotifyMedia(Environment.CurrentManagedThreadId);
        try
        {
            SpotifyUsage.DirectoryPath = null; SpotifyDiskCache.DirectoryPath = null;
            SpotifyClient.Http = http; SpotifyClient.ApiBase = api.Root + "v1/";
            SpotifyClient.LocalMedia = media; SpotifyClient.DesktopApp = new DesktopSpotifyApp();
            SpotifyClient.BackgroundReadMaxAge = TimeSpan.FromMinutes(1);
            SpotifyStore.TargetName = "ScreenBridge/Fixture/Responsiveness/" + Guid.NewGuid().ToString("N");
            SpotifyStore.Save(new SpotifySettings { ClientId = "0123456789abcdef0123456789abcdef",
                AccessToken = "fixture", RefreshToken = "fixture", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
                Scope = (string)typeof(SpotifyClient).GetField("Scopes", BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()! });
            var playlist = new VirtualDeckButton { Id = "playlist", Action = "spotify", Value = "play",
                Actions = [new() { Type = "spotify", Value = "play", Settings = new() { ["uri"] = "spotify:playlist:second" } }] };
            var volume = new VirtualDeckButton { Id = "volume", Column = 1, Control = "fader",
                Actions = [new() { Type = "spotify", Value = "volume" }] };
            deck = new VirtualDeckOverlayWindow(new VirtualDeckLayout { Columns = 2, Rows = 1,
                Profiles = [new() { Pages = [new() { Buttons = [playlist, volume] }, new() { Name = "Other" }] }] });
            ((DispatcherTimer)typeof(VirtualDeckOverlayWindow).GetField("_profileTimer", flags)!.GetValue(deck)!).Stop();
            deck.Left = -4000; deck.Top = -4000;
            var elapsed = Stopwatch.StartNew();
            deck.Show(); Pump();
            Check("opening a Spotify page never runs backend reads on the UI thread", media.UiReads == 0);
            checks.Add($"INFO opening elapsed {elapsed.Elapsed.TotalMilliseconds:F0} ms; synchronous backend UI reads {media.UiReads}");
            Until(() => ((Dictionary<string, VirtualDeckState>)typeof(VirtualDeckOverlayWindow)
                .GetField("_states", flags)!.GetValue(deck)!).ContainsKey(playlist.Id));

            var runKey = typeof(VirtualDeckOverlayWindow).GetMethod("RunKeyAsync", flags)!;
            elapsed.Restart();
            Task command = (Task)runKey.Invoke(deck, [playlist, "press"] )!;
            double returnMs = elapsed.Elapsed.TotalMilliseconds;
            Check("playlist input yields immediately instead of running synchronous Spotify work", returnMs < 200);
            Until(() => command.IsCompleted);
            Check("playlist action succeeds", command.IsCompletedSuccessfully);

            api.BlockNextPlayerRead(); SpotifyClient.NotifyPlaybackChanged();
            Until(() => api.PlayerReadBlocked);
            elapsed.Restart();
            typeof(VirtualDeckOverlayWindow).GetMethod("NextPageButton_Click", flags)!.Invoke(deck, [deck, new RoutedEventArgs()]);
            deck.Left += 20;
            Check("page navigation and window placement remain usable during a blocked player read",
                (int)typeof(VirtualDeckOverlayWindow).GetField("_pageIndex", flags)!.GetValue(deck)! == 1
                && elapsed.ElapsedMilliseconds < 200);
            deck.Close();
            Check("the close control can hide the deck while a player read is still blocked", !deck.IsVisible);
            deck.Show();
            api.ReleasePlayerRead();

            // Check the actual native owner state: ShowDialog can disable a
            // topmost deck even if the warning itself is not visible.
            api.RejectPlay = true;
            playlist.Actions[0].Settings["uri"] = "spotify:playlist:first";
            bool sawWarning = false, disabledOwner = false;
            nint deckHandle = new WindowInteropHelper(deck).Handle;
            bool nativeOwnerReadable = IsWindow(deckHandle) && IsWindowEnabled(deckHandle);
            FieldInfo showingDialog = typeof(Window).GetField("_showingAsDialog", flags)!;
            var noticeWatcher = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(10) };
            noticeWatcher.Tick += (_, _) =>
            {
                foreach (Window window in Application.Current.Windows.Cast<Window>().ToArray())
                {
                    if (window is not ScreenBridgeDialog || window.Owner != deck) continue;
                    sawWarning = true;
                    disabledOwner |= (bool)showingDialog.GetValue(window)!
                        || nativeOwnerReadable && !IsWindowEnabled(deckHandle);
                    window.Close();
                }
            };
            noticeWatcher.Start();
            try
            {
                command = (Task)runKey.Invoke(deck, [playlist, "press"])!;
                Until(() => command.IsCompleted && sawWarning);
                checks.Add($"INFO error task {command.Status}; owner disabled {disabledOwner}; native owner readable {nativeOwnerReadable}; exception {command.Exception?.GetBaseException().Message}");
                Check("a Spotify failure reports an error without disabling the deck", !disabledOwner && command.IsCompletedSuccessfully);
                if (!nativeOwnerReadable) checks.Add("BLOCKED native owner enablement inspection; verified WPF modal-loop state instead.");
            }
            finally { noticeWatcher.Stop(); }
            deck.Shutdown();
            Check("the deck can close after Spotify fails", !deck.IsVisible);
        }
        finally
        {
            api.ReleasePlayerRead();
            deck?.Shutdown();
            SpotifyStore.Clear(); SpotifyStore.TargetName = oldStore;
            SpotifyClient.Http = oldHttp; SpotifyClient.ApiBase = oldApi;
            SpotifyClient.LocalMedia = oldMedia; SpotifyClient.DesktopApp = oldDesktop;
            SpotifyClient.BackgroundReadMaxAge = oldAge;
            SpotifyUsage.DirectoryPath = oldUsage; SpotifyDiskCache.DirectoryPath = oldDisk;
            File.WriteAllLines(Path.Combine(output, "result.txt"), checks);
        }
        void Check(string name, bool passed) => checks.Add((passed ? "PASS " : "FAIL ") + name);
        static void Until(Func<bool> predicate)
        {
            var elapsed = Stopwatch.StartNew();
            while (!predicate())
            {
                if (elapsed.ElapsedMilliseconds > 6000) throw new TimeoutException("Spotify responsiveness fixture timed out.");
                Pump(); Thread.Sleep(5);
            }
        }
    }

    private sealed class UiBlockingSpotifyMedia(int uiThread) : ISpotifyLocalMedia
    {
        private int _uiReads;
        internal int UiReads => Volatile.Read(ref _uiReads);
        public Task<SpotifyLocalReading?> ReadAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (Environment.CurrentManagedThreadId == uiThread)
            {
                Interlocked.Increment(ref _uiReads);
                Thread.Sleep(650);
            }
            return Task.FromResult<SpotifyLocalReading?>(null);
        }
        public Task<bool> ExecuteAsync(int operation, long argument, CancellationToken ct) => Task.FromResult(false);
        public Task<string> ArtworkAsync(string key, CancellationToken ct) => Task.FromResult("");
        public void Invalidate() { }
    }
}
