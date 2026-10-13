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
    }

    private static DeviceAccess Access(string id) => DeviceAccesses.GetOrAdd(id, _ => new DeviceAccess());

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
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            device = id.Split(':')[0] switch
            {
                "kasa" => await ReadKasaAsync(device, null, timeout.Token).ConfigureAwait(false) ?? device,
                "miio" => await SmartHomeCommands.RefreshMiioAsync(device, timeout.Token).ConfigureAwait(false),
                "switchbot" => await SwitchBotCloud.ReadStateAsync(device, timeout.Token).ConfigureAwait(false),
                _ => device,
            };
            cancellationToken.ThrowIfCancellationRequested();
            access.ReadAt = DateTime.UtcNow;
            Remember(device);
            return device;
        }
        finally { access.Gate.Release(); }
    }

    internal static async Task ObserveAsync(
        IEnumerable<(string Id, VirtualDeckAction Action)> registrations,
        Func<VirtualDeckState, Task> publish, CancellationToken cancellationToken)
    {
        var groups = registrations.Where(item => Setting(item.Action, "device").Length > 0)
            .GroupBy(item => Setting(item.Action, "device"), StringComparer.OrdinalIgnoreCase)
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
        Task[] polls = groups.Keys.Select(async id =>
        {
            while (!lifetime.IsCancellationRequested)
            {
                try { await RefreshDeviceAsync(id, lifetime.Token).ConfigureAwait(false); }
                catch (Exception error) when (error is not OperationCanceledException) { }
                // Cloud devices have request quotas; local devices can be read more frequently.
                await Task.Delay(TimeSpan.FromSeconds(id.StartsWith("switchbot:", StringComparison.Ordinal) ? 15 : 2),
                    lifetime.Token).ConfigureAwait(false);
            }
        }).ToArray();
        var sent = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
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
                    string capabilityId = Setting(item.Action, "capability");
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
