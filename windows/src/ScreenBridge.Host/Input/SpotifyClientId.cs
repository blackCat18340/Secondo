using System.Security.Cryptography;
using System.Text;

namespace ScreenBridge.Host.Input;

internal static partial class SpotifyClient
{
    // Migration marker only: reject credentials issued for the retired shared
    // application without shipping its Client ID as an authentication option.
    private const string RetiredSharedClientIdHash =
        "76D240A0BCBB0D5F5649041AE3039C2F4133512F0065FEB7746A52F5305C3871";

    internal static bool IsUserClientId(string? value)
    {
        string id = value?.Trim() ?? string.Empty;
        return id.Length == 32 && id.All(Uri.IsHexDigit)
            && Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(id.ToLowerInvariant())))
                != RetiredSharedClientIdHash;
    }

    private static string RequireUserClientId(string? value)
    {
        if (!IsUserClientId(value))
            throw new InvalidOperationException(
                "Connect Spotify with the Client ID from your own Spotify Web API application.");
        return value!.Trim().ToLowerInvariant();
    }

    internal static async Task SaveUserConnectionAsync(SpotifySettings settings, CancellationToken cancellationToken)
    {
        settings.ClientId = RequireUserClientId(settings.ClientId);
        await PlaybackGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await TrackListGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    bool changedApplication = !settings.ClientId.Equals(
                        SpotifyStore.Load().ClientId, StringComparison.OrdinalIgnoreCase);
                    if (settings.CacheNamespace.Length == 0) settings.CacheNamespace = Guid.NewGuid().ToString("N");
                    SpotifyStore.Save(settings);
                    if (changedApplication)
                    {
                        ApplyApiLimit(null);
                        lock (ApiDiagnosticsGate)
                        {
                            ApiRequestTimes.Clear();
                            _lastApiHttpStatus = 0;
                        }
                    }
                    ApiReads.Invalidate();
                    CoverReads.Invalidate();
                    TrackLists.Clear();
                    TrackListViews.Clear();
                    _last = null;
                    _webPlayer = null;
                    _metadataTrack = string.Empty;
                    _metadataPlaying = false;
                    Volatile.Write(ref _playerStartupUntil, 0);
                    _localDeviceId = string.Empty;
                    _playerObservedElsewhere = false;
                    _localConfirmation = null;
                    _repeatConfirmation = null;
                    _seekConfirmation = null;
                    _volumeCommand = null;
                    _volumeReadCommand = null;
                    _volumePlayerAvailable = false;
                    _volumeObservationScope = "";
                    _webPlayerObservedAt = null;
                    _selectedPlayback = null;
                }
                finally { Gate.Release(); }
            }
            finally { TrackListGate.Release(); }
        }
        finally { PlaybackGate.Release(); }
        NotifyPlaybackChanged();
    }
}
