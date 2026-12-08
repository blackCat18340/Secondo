using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Secondo.Protocol;

namespace Secondo.Host.SmartHome;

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

        internal int QuietReads;

        internal int Misses;

        internal int LostReads;
    }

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

    private const int MissesBeforeOffline = 3;

    private const int RelocateEvery = 20;

    private static readonly TimeSpan BusyInterval = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan CloudInterval = TimeSpan.FromSeconds(15);

    private const int QuietReadsBeforeBackingOff = 4;

    private static TimeSpan ReadInterval(string id, DeviceAccess access)
    {
        if (id.StartsWith("switchbot:", StringComparison.Ordinal)) return CloudInterval;
        if (Find(id) is { } device && YeelightMiio.Supports(device)) return IdleInterval;
        return access.QuietReads >= QuietReadsBeforeBackingOff ? IdleInterval : BusyInterval;
    }

    private static DeviceAccess Access(string id) => DeviceAccesses.GetOrAdd(id, _ => new DeviceAccess());

    private static string Describe(SmartHomeDevice device) =>
        device.IsOn + "|" + device.Brightness + "|" + device.LightMode + "|" + device.Offline
            + "|" + string.Join(",", device.Capabilities.Select(
                capability => capability.Id + "=" + capability.Value));

    internal static void ExpectChange(string id) => Access(id).QuietReads = 0;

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
            timeout.CancelAfter(id.StartsWith("miio:", StringComparison.Ordinal)
                ? MiioLocal.RefreshBudget
                : TimeSpan.FromSeconds(3));
            device = id.Split(':')[0] switch
            {
                "kasa" => await ReadKasaAsync(device, timeout.Token).ConfigureAwait(false)
                    ?? device with { Offline = true },
                "miio" => await SmartHomeCommands.RefreshMiioAsync(device, timeout.Token).ConfigureAwait(false),
                "switchbot" => await SwitchBotCloud.ReadStateAsync(device, timeout.Token).ConfigureAwait(false),
                _ => device,
            };
            cancellationToken.ThrowIfCancellationRequested();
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
                if (access.Misses < MissesBeforeOffline && known is { Offline: false })
                {
                    return known;
                }
            }
            else
            {
                access.Misses = 0;
            }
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
