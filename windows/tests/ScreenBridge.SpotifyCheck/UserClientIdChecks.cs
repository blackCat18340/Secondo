using System.Reflection;
using ScreenBridge.Host.Input;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private const string RetiredSharedClientId = "ea6eb84206944ea4b50ba0a1e18e7ed7";

    private static async Task UserClientIdChecksAsync()
    {
        Console.WriteLine("-- user-owned Spotify applications --");
        SpotifySettings original = SpotifyStore.Load();
        // A fully consented credential means consented to what this build
        // asks for, not to whatever a previous run happened to store.
        string consented = string.Join(' ', SpotifyClient.RequiredScopes);
        var previousMedia = SpotifyClient.LocalMedia;
        try
        {
            Check("a personal Client ID is accepted, including trimmed uppercase input",
                SpotifyClient.IsUserClientId(UserClientId)
                && SpotifyClient.IsUserClientId(" " + UserClientId.ToUpperInvariant() + " "));
            Check("the retired shared application cannot be selected",
                !SpotifyClient.IsUserClientId(RetiredSharedClientId)
                && !SpotifyClient.IsUserClientId(RetiredSharedClientId.ToUpperInvariant()));

            foreach (string id in new[] { "", "   ", "invalid", new string('z', 32), RetiredSharedClientId })
            {
                bool rejected = false;
                try { await SpotifyClient.ConnectAsync(id, default); }
                catch (InvalidOperationException) { rejected = true; }
                Check("invalid or shared Client ID is refused before browser/RPC/HTTP: "
                    + (id == RetiredSharedClientId ? "retired" : id.Trim().Length.ToString()), rejected);
            }

            MethodInfo tokenMethod = typeof(SpotifyClient).GetMethod("TokenAsync",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            Task<string> Token() => (Task<string>)tokenMethod.Invoke(null, new object[] { CancellationToken.None })!;

            foreach (string id in new[] { string.Empty, RetiredSharedClientId })
            {
                foreach (bool expired in new[] { false, true })
                {
                    SpotifyStore.Save(new SpotifySettings
                    {
                        ClientId = id, AccessToken = "retired-access", RefreshToken = "retired-refresh",
                        ExpiresAt = DateTimeOffset.UtcNow.AddHours(expired ? -1 : 1), Scope = consented,
                    });
                    Check("legacy credentials require personal re-authorisation", !SpotifyClient.IsConnected && SpotifyClient.NeedsReconnect);
                    Seen.Clear(); TokenRequests.Clear();
                    bool rejected = false;
                    try { _ = await Token(); }
                    catch (InvalidOperationException) { rejected = true; }
                    Check("legacy access and refresh tokens never reach Spotify", rejected && Seen.Count == 0 && TokenRequests.Count == 0);
                    _ = await SpotifyClient.ReadSnapshotAsync(default, false);
                    Check("legacy background reads send no API requests", Seen.Count == 0 && TokenRequests.Count == 0);
                }
            }

            var local = new FakeLocalMedia
            {
                Reading = new(true, "Personal app test", "Test artist", "local:personal",
                    TimeSpan.FromSeconds(5).Ticks, TimeSpan.FromSeconds(100).Ticks, false, "off"),
            };
            SpotifyClient.LocalMedia = local;
            Seen.Clear(); TokenRequests.Clear();
            var snapshot = await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true);
            var paused = await SpotifyClient.ExecuteAsync(Action("playpause", null), default);
            Check("local playback remains available without a personal API connection",
                snapshot?.Title == "Personal app test" && paused is { Active: false }
                && Seen.Count == 0 && TokenRequests.Count == 0);
            SpotifyClient.LocalMedia = previousMedia;

            SpotifyStore.Save(new SpotifySettings
            {
                ClientId = " " + UserClientId + " ", AccessToken = "personal-access",
                RefreshToken = "personal-refresh", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1), Scope = consented,
            });
            Check("personal credentials are connected", SpotifyClient.IsConnected && !SpotifyClient.NeedsReconnect);
            Seen.Clear(); TokenRequests.Clear();
            Check("a valid personal access token needs no refresh", await Token() == "personal-access" && TokenRequests.Count == 0);
            SpotifySettings expiredPersonal = SpotifyStore.Load();
            expiredPersonal.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            SpotifyStore.Save(expiredPersonal);
            _ = await Token();
            Check("refresh uses only the user's trimmed Client ID", TokenRequests.Count == 1
                && TokenRequests[0].Contains("client_id=" + UserClientId, StringComparison.Ordinal)
                && !TokenRequests[0].Contains(RetiredSharedClientId, StringComparison.Ordinal)
                && SpotifyStore.Load().ClientId == UserClientId);

            DateTimeOffset now = DateTimeOffset.UtcNow;
            var limit = new SpotifyApiLimit("quotaExceeded", "GET", "/v1/me/player", "QUOTA_EXCEEDED",
                "Too many requests", now, now.AddMinutes(30), 1800, 1);
            SpotifyClient.ApplyApiLimit(limit);
            var replacement = new SpotifySettings
            {
                ClientId = "abcdef0123456789abcdef0123456789",
                AccessToken = "replacement-access", RefreshToken = "replacement-refresh",
                ExpiresAt = now.AddHours(1), Scope = consented,
            };
            await SpotifyClient.SaveUserConnectionAsync(replacement, default);
            Check("a different personal application does not inherit the old client's local cooldown",
                SpotifyClient.ApiLimit == null && SpotifyStore.Load().ClientId == replacement.ClientId);
            SpotifyClient.ApplyApiLimit(limit);
            await SpotifyClient.SaveUserConnectionAsync(replacement, default);
            Check("re-authorising the same application preserves its recorded cooldown", SpotifyClient.ApiLimit == limit);

            bool invalidSaveRejected = false;
            try { await SpotifyClient.SaveUserConnectionAsync(new SpotifySettings { ClientId = RetiredSharedClientId }, default); }
            catch (InvalidOperationException) { invalidSaveRejected = true; }
            Check("the shared application cannot overwrite a personal connection",
                invalidSaveRejected && SpotifyStore.Load().ClientId == replacement.ClientId);
        }
        finally
        {
            SpotifyClient.ApplyApiLimit(null);
            SpotifyClient.LocalMedia = previousMedia;
            await SpotifyClient.SaveUserConnectionAsync(original, default);
            Seen.Clear(); TokenRequests.Clear();
        }
    }
}
