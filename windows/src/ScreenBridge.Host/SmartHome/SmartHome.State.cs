using System.Collections.Concurrent;
using System.Linq;
using System.Text.Json;
using System.Threading.Channels;
using ScreenBridge.Protocol;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenBridge.Host.SmartHome;

internal static partial class SmartHome
{
    private static readonly object DeviceSync = new();
    private static readonly ConcurrentDictionary<string, DeviceAccess> DeviceAccesses = new(StringComparer.OrdinalIgnoreCase);
    private static event Action<SmartHomeDevice>? DeviceChanged;

    private sealed class DeviceAccess
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal int CommandsWaiting;
        internal DateTime ReadAt = DateTime.MinValue;

        /// <summary>Reads in a row that found nothing new to report.</summary>
        internal int QuietReads;

        /// <summary>Reads in a row that got no answer at all.</summary>
        internal int Misses;

        /// <summary>Reads in a row that did not reach the device on the LAN.</summary>
        internal int LostReads;
    }

    /// <summary>
    /// The device at a new address, when this read shows the old one stale.
    /// </summary>
    /// <remarks>
    /// Silence is one sign; a miIO bulb the cloud answered for is the other.
    /// Its LAN address no longer reaches it, so every command waited out the
    /// local timeout and went the long way round, ten seconds and more a
    /// press, while the device never once read as offline. Either way, look
    /// on the first such read, then only every RelocateEvery: an unplugged
    /// device answers nowhere it is looked for.
    /// </remarks>
    private static async Task<SmartHomeDevice?> FindIfLostAsync(
        SmartHomeDevice device, DeviceAccess access, CancellationToken cancellationToken)
    {
        bool lost = device.Offline
            || device.Id.StartsWith("miio:", StringComparison.Ordinal)
                && !device.XiaomiLocalAvailable
                && SmartHomeStore.Settings.MiioTokens.ContainsKey(device.Id["miio:".Length..]);
        if (!lost)
        {
            access.LostReads = 0;
            return null;
        }
        if (access.LostReads++ % RelocateEvery != 0) return null;
        SmartHomeDevice? moved = await RelocateAsync(device, cancellationToken).ConfigureAwait(false);
        if (moved != null) access.LostReads = 0;
        return moved;
    }

    /// <summary>
    /// How many unanswered reads in a row make a device offline.
    /// </summary>
    /// <remarks>
    /// miIO is UDP with no retransmit, so one dropped packet -- or a bulb
    /// busy with a fade -- answers nothing. Believing the first silence
    /// made a working bulb flick between on and offline every few seconds,
    /// taking its controls with it. Silence is only news when it keeps up.
    /// </remarks>
    private const int MissesBeforeOffline = 3;

    /// <summary>
    /// Unanswered reads between two searches for a device that went quiet;
    /// at the idle cadence about five minutes.
    /// </summary>
    private const int RelocateEvery = 20;

    /// <summary>As often as a device is read while it is being used.</summary>
    private static readonly TimeSpan BusyInterval = TimeSpan.FromSeconds(2);

    /// <summary>As rarely as a device is read while nothing is happening.</summary>
    private static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(15);

    /// <summary>A cloud device is read rarely whatever it is doing.</summary>
    private static readonly TimeSpan CloudInterval = TimeSpan.FromSeconds(15);

    /// <summary>Quiet reads before the slow cadence takes over.</summary>
    private const int QuietReadsBeforeBackingOff = 4;

    /// <summary>
    /// How long to wait before reading this device again.
    /// </summary>
    /// <remarks>
    /// The first few reads after anything happens are the ones worth making:
    /// they confirm a command landed, or catch a change made from the wall
    /// switch. After that the answer stops changing, and asking every two
    /// seconds buys nothing and costs the device's request budget.
    /// </remarks>
    private static TimeSpan ReadInterval(string id, DeviceAccess access)
    {
        if (id.StartsWith("switchbot:", StringComparison.Ordinal)) return CloudInterval;
        if (Find(id) is { } device && YeelightMiio.Supports(device)) return IdleInterval;
        return access.QuietReads >= QuietReadsBeforeBackingOff ? IdleInterval : BusyInterval;
    }

    private static DeviceAccess Access(string id) => DeviceAccesses.GetOrAdd(id, _ => new DeviceAccess());

    /// <summary>Everything about a device that a key would draw.</summary>
    private static string Describe(SmartHomeDevice device) =>
        device.IsOn + "|" + device.Brightness + "|" + device.LightMode + "|" + device.Offline
            + "|" + string.Join(",", device.Capabilities.Select(
                capability => capability.Id + "=" + capability.Value));

    /// <summary>
    /// A command makes the next few reads worth making again.
    /// </summary>
    internal static void ExpectChange(string id) => Access(id).QuietReads = 0;

    /// <summary>
    /// Re-read every device already known, without looking for new ones.
    /// </summary>
    /// <remarks>
    /// Discovery is slow because it waits for devices that only announce
    /// themselves on their own schedule. Reading the ones already found is
    /// a round trip each, which is cheap enough to do whenever somebody
    /// opens a window that draws them — otherwise the editor shows whatever
    /// was true the last time anyone scanned by hand.
    /// </remarks>
    internal static async Task RefreshKnownAsync(CancellationToken cancellationToken)
    {
        if (!_readHardware) return;
        string[] ids = Known
            .Where(device => device.Readiness == SmartHomeReadiness.Ready)
            .Select(device => device.Id)
            .ToArray();
        if (ids.Length == 0) return;
        await Task.WhenAll(ids.Select(async id =>
        {
            try { await RefreshDeviceAsync(id, cancellationToken).ConfigureAwait(false); }
            catch (Exception error) when (error is not OperationCanceledException) { }
        })).ConfigureAwait(false);
    }

    private static async Task<SmartHomeDevice?> RefreshDeviceAsync(string id, CancellationToken cancellationToken)
    {
        if (!_readHardware) return Find(id);
        DeviceAccess access = Access(id);
        if (Volatile.Read(ref access.CommandsWaiting) > 0
            || !await access.Gate.WaitAsync(0, cancellationToken).ConfigureAwait(false)) return Find(id);
        try
        {
            SmartHomeDevice? device = Find(id);
            if (device == null || device.Readiness != SmartHomeReadiness.Ready) return device;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            // Each protocol says how long its own worst case takes. Three
            // seconds for everything cut miIO off mid-retry, so a bulb that
            // had been power-cycled read as offline for ever.
            timeout.CancelAfter(id.StartsWith("miio:", StringComparison.Ordinal)
                ? MiioLocal.RefreshBudget
                : TimeSpan.FromSeconds(3));
            device = id.Split(':')[0] switch
            {
                "kasa" => await ReadKasaAsync(device, null, timeout.Token).ConfigureAwait(false)
                    ?? device with { Offline = true },
                "miio" => await SmartHomeCommands.RefreshMiioAsync(device, timeout.Token).ConfigureAwait(false),
                "switchbot" => await SwitchBotCloud.ReadStateAsync(device, timeout.Token).ConfigureAwait(false),
                _ => device,
            };
            cancellationToken.ThrowIfCancellationRequested();
            // Looked for in the background, before anyone presses a key into
            // the old address.
            if (await FindIfLostAsync(device, access, cancellationToken).ConfigureAwait(false) is { } moved)
            {
                access.Misses = 0;
                return moved;
            }
            access.ReadAt = DateTime.UtcNow;
            SmartHomeDevice? known = Find(id);
            if (device.Offline)
            {
                access.Misses++;
                // Below the count this is a miss, not an answer, so the last
                // thing the device actually said still stands.
                if (access.Misses < MissesBeforeOffline && known is { Offline: false })
                {
                    return known;
                }
            }
            else
            {
                access.Misses = 0;
            }
            // A read that says the same thing as the last one is a read that
            // need not have happened; several in a row means slow down.
            access.QuietReads = known != null && Describe(known) == Describe(device)
                ? access.QuietReads + 1
                : 0;
            Remember(device);
            return device;
        }
        finally { access.Gate.Release(); }
    }

    internal static async Task ObserveAsync(
        IEnumerable<(string Id, VirtualDeckAction Action)> registrations,
        Func<VirtualDeckState, Task> publish, CancellationToken cancellationToken)
    {
        var groups = registrations.Where(item => item.Action.GetSetting("device").Length > 0)
            .GroupBy(item => item.Action.GetSetting("device"), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        if (groups.Count == 0) return;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var changes = Channel.CreateUnbounded<SmartHomeDevice>(new UnboundedChannelOptions { SingleReader = true });
        void Changed(SmartHomeDevice device)
        {
            if (groups.ContainsKey(device.Id)) changes.Writer.TryWrite(device);
        }
        lock (DeviceSync)
        {
            DeviceChanged += Changed;
            foreach (string id in groups.Keys)
                if (Find(id) is { } device) Changed(device);
        }
        // A bulb that announces its own changes does not need asking. The
        // poll stays as the floor — it catches anything the connection
        // missed while it was down — but at the idle cadence.
        Task[] listeners = groups.Keys
            .Where(id => Find(id) is { } device && YeelightMiio.Supports(device))
            .Select(id => YeelightNotifications.WatchAsync(
                id,
                () => Find(id),
                device => { Remember(device); },
                lifetime.Token))
            .ToArray();
        Task[] polls = groups.Keys.Select(async id =>
        {
            while (!lifetime.IsCancellationRequested)
            {
                try { await RefreshDeviceAsync(id, lifetime.Token).ConfigureAwait(false); }
                catch (Exception error) when (error is not OperationCanceledException) { }
                await Task.Delay(ReadInterval(id, Access(id)), lifetime.Token).ConfigureAwait(false);
            }
        }).ToArray();
        var sent = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _ = listeners;
        try
        {
            await foreach (SmartHomeDevice signalled in changes.Reader.ReadAllAsync(lifetime.Token).ConfigureAwait(false))
            {
                // What arrives here is notice that a device changed, not the
                // value to send: a poll that was already in the air when a key
                // was pressed carries the reading from before the press, and
                // publishing it would flip the key back until the next poll
                // came round. The current cache is read instead, so whichever
                // of the two finished last is what goes out.
                SmartHomeDevice device = Find(signalled.Id) ?? signalled;
                foreach (var item in groups[device.Id])
                {
                    string capabilityId = item.Action.GetSetting("capability");
                    SmartHomeCapability? capability = device.Capability(capabilityId.Length > 0 ? capabilityId : SmartHomeCapabilities.PowerId)
                        ?? PrimaryCapability(device);
                    if (capability == null) continue;
                    VirtualDeckState state = State(device, capability);
                    state.ButtonId = item.Id;
                    string json = JsonSerializer.Serialize(state);
                    if (sent.GetValueOrDefault(item.Id) == json) continue;
                    await publish(state).ConfigureAwait(false);
                    sent[item.Id] = json;
                }
            }
        }
        finally
        {
            lock (DeviceSync) DeviceChanged -= Changed;
            lifetime.Cancel();
            try { await Task.WhenAll(polls).ConfigureAwait(false); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        }
    }
}
