using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using ScreenBridge.Protocol;
using System.Runtime.CompilerServices;
using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// One scan across every brand, and one way to drive whatever it found.
/// </summary>
/// <remarks>
/// Every brand keeps its own discovery on its own port and its own idea of what
/// a device is called, so a single sweep runs them all at once and merges the
/// results into one list carrying a name and a state. Probes are independent, so
/// one brand timing out costs nothing but its own devices.
/// </remarks>
internal static partial class SmartHome
{
    private static IReadOnlyList<SmartHomeDevice> _devices = SmartHomeStore.LoadDevices();
    private static bool _readHardware = true;

    /// <summary>What the last scan found, without starting a new one.</summary>
    internal static IReadOnlyList<SmartHomeDevice> Known => _devices;

    /// <summary>
    /// Stand in for a scan, so the editor can be drawn without hardware.
    /// </summary>
    /// <remarks>
    /// The screenshot fixture had been describing a device in an action's
    /// settings instead, which drew a panel no real device could produce.
    /// </remarks>
    internal static void SeedForPreview(IReadOnlyList<SmartHomeDevice> devices, bool readHardware = false)
    {
        _devices = devices;
        _readHardware = readHardware;
    }

    /// <summary>
    /// Sweep the network for every brand at once.
    /// </summary>
    /// <remarks>
    /// The whole scan takes about as long as its slowest probe. Tuya is that
    /// probe: its devices cannot be asked, only overheard, and a full
    /// announcement cycle is roughly fifteen seconds.
    /// </remarks>
    internal static async Task<IReadOnlyList<SmartHomeDevice>> ScanAsync(
        CancellationToken cancellationToken)
    {
        SmartHomeLan lan = SmartHomeLan.Current();
        _readHardware = true;
        SmartHomeSettings settings = SmartHomeStore.Settings;

        Task macs = lan.ResolveMacsAsync(cancellationToken);
        var probes = new List<Task<List<SmartHomeDevice>>>
        {
            Guard(KasaProtocol.DiscoverAsync(lan, cancellationToken)),
            Guard(BulbProtocols.YeelightAsync(lan, cancellationToken)),
            Guard(BulbProtocols.WizAsync(lan, cancellationToken)),
            Guard(BulbProtocols.LifxAsync(lan, cancellationToken)),
            Guard(KeyedProtocols.MiioAsync(lan, settings, cancellationToken)),
            Guard(KeyedProtocols.TuyaAsync(settings.TuyaKeys, cancellationToken)),
            Guard(KeyedProtocols.TapoAsync(lan, cancellationToken)),
            Guard(MdnsScan.DiscoverAsync(lan, cancellationToken)),
            Guard(HttpDeviceProtocols.DiscoverAsync(lan, cancellationToken)),
            Guard(SwitchBotCloud.DiscoverAsync(
                settings.SwitchBotToken,
                settings.SwitchBotSecret,
                cancellationToken)),
            Guard(XiaomiCloud.DiscoverAsync(cancellationToken)),
        };

        List<SmartHomeDevice>[] results = await Task.WhenAll(probes)
            .ConfigureAwait(false);
        try
        {
            await macs.ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // The neighbour table is a nicety; the probes are the scan.
        }

        List<SmartHomeDevice> merged = await MergeAsync(
                results.SelectMany(list => list),
                lan,
                cancellationToken)
            .ConfigureAwait(false);
        _devices = merged;
        SmartHomeStore.SaveDevices(merged);
        return merged;
    }

    /// <summary>A failing probe must not take the scan down with it.</summary>
    /// <summary>
    /// One brand's probe, where a failure costs only that brand.
    /// </summary>
    /// <remarks>
    /// The catch is deliberately broad: a router that refuses a port or a
    /// cloud that times out must not take the whole scan down with it. It
    /// used to be silent as well, and that was the problem — when the Mi
    /// probe threw, every Mi bulb quietly stopped being found on the network
    /// and fell back to being driven through Xiaomi's cloud, which still
    /// works and is ten times slower. Nothing said so. The name of the probe
    /// and the reason now go to the log.
    /// </remarks>
    private static async Task<List<SmartHomeDevice>> Guard(
        Task<List<SmartHomeDevice>> probe,
        [CallerArgumentExpression(nameof(probe))] string probeName = "")
    {
        try
        {
            return await probe.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return [];
        }
        catch (Exception error)
        {
            DiagnosticLog.Warning(
                "SmartHomeProbeFailed",
                probeName + " found nothing: " + error.GetType().Name + ": "
                    + error.Message);
            return [];
        }
    }

    /// <summary>
    /// Fold the brand results into one list, newest fact winning.
    /// </summary>
    /// <remarks>
    /// The same hardware answers more than one probe: a Xiaomi bulb turns up in
    /// the miIO sweep and again as an mDNS record, a Shelly answers both HTTP and
    /// mDNS. A brand protocol knows the state and can act, so it displaces the
    /// mDNS sighting of the same address rather than sitting beside it.
    /// </remarks>
    /// <summary>
    /// A device that just answered on this network is here, whatever the
    /// account believes. The account's view is the slower and the less
    /// certain of the two, and letting it win would grey out the controls
    /// of a bulb that is working.
    /// </summary>
    internal static SmartHomeDevice PreferLocalPresence(SmartHomeDevice device) =>
        device.XiaomiLocalAvailable ? device with { Offline = false, Note = null } : device;

    private static async Task<List<SmartHomeDevice>> MergeAsync(
        IEnumerable<SmartHomeDevice> all,
        SmartHomeLan lan,
        CancellationToken cancellationToken)
    {
        var byId = new Dictionary<string, SmartHomeDevice>(StringComparer.OrdinalIgnoreCase);
        foreach (SmartHomeDevice device in all)
        {
            if (byId.TryGetValue(device.Id, out SmartHomeDevice? local)
                && device.XiaomiDeviceId != null)
            {
                byId[device.Id] = device with
                {
                    Address = local.XiaomiLocalAvailable ? local.Address : device.Address,
                    XiaomiLocalAvailable = local.XiaomiLocalAvailable,
                    IsOn = local.IsOn,
                    Brightness = local.Brightness,
                    Offline = device.Offline,
                };
                byId[device.Id] = PreferLocalPresence(byId[device.Id]);
                continue;
            }
            if (!byId.TryGetValue(device.Id, out SmartHomeDevice? existing)
                || Rank(device) > Rank(existing))
            {
                byId[device.Id] = device;
            }
        }

        var controllable = byId.Values
            .Where(device => device.Readiness != SmartHomeReadiness.Identified
                && device.Address.Length > 0)
            .Select(device => device.Address)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var kept = byId.Values
            .Where(device => device.Readiness != SmartHomeReadiness.Identified
                || device.Address.Length == 0
                || !controllable.Contains(device.Address))
            .ToList();

        // Anything that answered ARP and matched no protocol at all still gets a
        // line, because an unaccounted device on the network is a question the
        // scan should answer rather than hide.
        var accounted = kept
            .Where(device => device.Address.Length > 0)
            .Select(device => device.Address)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unaccounted = lan.Neighbours
            .Where(entry => !accounted.Contains(entry.Key))
            .ToList();
        Dictionary<string, string> hostNames = await HardwareNames
            .ResolveAsync(unaccounted.Select(entry => entry.Key), cancellationToken)
            .ConfigureAwait(false);

        foreach ((string address, string mac) in unaccounted)
        {
            hostNames.TryGetValue(address, out string? hostName);
            string vendor = HardwareNames.BrandFromName(hostName ?? string.Empty);
            if (vendor.Length == 0)
            {
                vendor = HardwareNames.VendorFor(mac);
            }
            kept.Add(new SmartHomeDevice(
                Id: "lan:" + mac,
                Brand: vendor.Length > 0 ? vendor : SmartHomeText.Pick("未知", "Unknown"),
                Name: !string.IsNullOrEmpty(hostName) ? hostName : address,
                Model: mac,
                Address: address,
                Capabilities: [],
                Readiness: SmartHomeReadiness.Identified,
                Note: SmartHomeText.Pick("在網路上但沒有已知的協定回應", "on the network, but no known protocol answered")));
        }

        return [.. kept
            .OrderBy(device => device.Readiness)
            .ThenBy(device => device.Brand, StringComparer.CurrentCulture)
            .ThenBy(device => device.Name, StringComparer.CurrentCulture)];
    }

    private static int Rank(SmartHomeDevice device) => device.Readiness switch
    {
        SmartHomeReadiness.Ready => 3,
        SmartHomeReadiness.NeedsCredential => 2,
        _ => device.Name.Length > 0 ? 1 : 0,
    };

    internal static SmartHomeDevice? Find(string id) => _devices
        .FirstOrDefault(device => device.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    // ---------------------------------------------------------------- commands

    /// <summary>
    /// Run one smart home action from a deck key.
    /// </summary>
    /// <remarks>
    /// The key stores a device id, never an address, because DHCP moves
    /// addresses and a key that stops working after a router reboot is worse
    /// than no key. The address comes from the cached scan and, when that is
    /// stale, from a fresh one.
    /// </remarks>
    internal static async Task<VirtualDeckState?> ExecuteAsync(
        VirtualDeckAction action,
        int? level,
        CancellationToken cancellationToken)
    {
        DeviceAccess access = Access(action.GetSetting("device"));
        Interlocked.Increment(ref access.CommandsWaiting);
        try
        {
            var queued = System.Diagnostics.Stopwatch.StartNew();
            await access.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            // A press waits for a read of the same device already under way.
            if (queued.ElapsedMilliseconds > 500)
            {
                DiagnosticLog.Warning("SmartHomeCommandQueued", string.Create(CultureInfo.InvariantCulture,
                    $"{action.GetSetting("device")}: waited {queued.ElapsedMilliseconds} ms behind a read of the same device."));
            }
            try { return await ExecuteCoreAsync(action, level, cancellationToken).ConfigureAwait(false); }
            finally { access.Gate.Release(); }
        }
        finally { Interlocked.Decrement(ref access.CommandsWaiting); }
    }

    private static async Task<VirtualDeckState?> ExecuteCoreAsync(
        VirtualDeckAction action, int? level, CancellationToken cancellationToken)
    {
        string id = action.GetSetting("device");
        if (id.Length == 0)
        {
            return Failed(SmartHomeText.Pick("尚未選擇裝置", "No device chosen"));
        }

        SmartHomeDevice? device = Find(id);
        if (device == null)
        {
            _ = await ScanAsync(cancellationToken).ConfigureAwait(false);
            device = Find(id);
        }
        if (device == null)
        {
            return Failed(SmartHomeText.Pick("找不到裝置", "Device not found"));
        }
        if (device.Readiness != SmartHomeReadiness.Ready)
        {
            return Failed(device.Note ?? SmartHomeText.Pick("裝置尚未就緒", "Device is not ready"));
        }

        string capabilityId = action.GetSetting("capability");
        SmartHomeCapability? capability = capabilityId.Length > 0
            ? device.Capability(capabilityId)
            : device.Capability(SmartHomeCapabilities.PowerId) ?? PrimaryCapability(device);
        if (capability == null)
        {
            return Failed(SmartHomeText.Pick("找不到這個功能", "Capability not found"));
        }

        string operation = action.GetSetting("operation") is { Length: > 0 } stored
            ? stored
            : action.Value.Length > 0
                ? action.Value
                : SmartHomeOperations.DefaultFor(capability);

        // Where a slow press spent its time, for the log: reading the state
        // first, finding a moved device, and sending the command.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long readMs = 0, findMs = 0;
        if (device.Id.StartsWith("miio:", StringComparison.Ordinal)
            && DateTime.UtcNow - Access(device.Id).ReadAt > TimeSpan.FromSeconds(3)
            && operation is SmartHomeOperations.Toggle
                or SmartHomeOperations.Increase
                or SmartHomeOperations.Decrease
                or SmartHomeOperations.Display)
        {
            device = await SmartHomeCommands.RefreshMiioAsync(device, cancellationToken)
                .ConfigureAwait(false);
            readMs = clock.ElapsedMilliseconds;
            // Answered by the cloud means the LAN address is stale: find the
            // bulb now, so this command goes to it directly.
            if (await FindIfLostAsync(device, Access(device.Id), cancellationToken).ConfigureAwait(false) is { } moved)
                device = moved;
            findMs = clock.ElapsedMilliseconds - readMs;
            Remember(device);
            Access(device.Id).ReadAt = DateTime.UtcNow;
            capability = device.Capability(capability.Id) ?? capability;
        }

        if (operation == SmartHomeOperations.Display
            || capability.Control == SmartHomeControl.Reading)
        {
            return State(device, capability);
        }
        if (capability.Id == SmartHomeCapabilities.LightModeId)
        {
            if (!device.SupportsLightMode) return Failed(SmartHomeText.Pick("不支援切換燈光模式", "Light mode is not supported"));
            VirtualDeckAction targetAction = LightModeAction(device, action);
            VirtualDeckState? result = await ExecuteCoreAsync(targetAction, null, cancellationToken).ConfigureAwait(false);
            return result?.Enabled == true && Find(device.Id) is SmartHomeDevice updated
                ? State(updated, updated.Capability(SmartHomeCapabilities.LightModeId)!) : result;
        }
        if (!SmartHomeCommands.CanExecute(device.Id, capability.Id))
        {
            return Failed(capability.Name + SmartHomeText.Pick("尚未支援", " is not implemented"));
        }

        bool current = CapabilityBool(capability) ?? device.IsOn ?? false;
        bool? target = operation switch
        {
            SmartHomeOperations.TurnOn => true,
            SmartHomeOperations.TurnOff => false,
            SmartHomeOperations.Toggle => !current,
            _ => null,
        };

        double? levelWanted = null;
        if (capability.Control == SmartHomeControl.Level)
        {
            if (operation == SmartHomeOperations.Fader && level is int percent)
            {
                levelWanted = capability.FromPercent(percent);
            }
            else if (operation == SmartHomeOperations.Fader
                && int.TryParse(
                    action.GetSetting("level"),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out int storedPercent))
            {
                levelWanted = capability.FromPercent(storedPercent);
            }
            else if (double.TryParse(
                         action.GetSetting("amount"),
                         NumberStyles.Float,
                         CultureInfo.InvariantCulture,
                         out double amount))
            {
                double currentLevel = CapabilityNumber(capability)
                    ?? device.Brightness
                    ?? capability.Minimum;
                levelWanted = operation switch
                {
                    SmartHomeOperations.Set => capability.Clamp(amount),
                    SmartHomeOperations.Increase => capability.Clamp(currentLevel + Math.Abs(amount)),
                    SmartHomeOperations.Decrease => capability.Clamp(currentLevel - Math.Abs(amount)),
                    _ => null,
                };
            }
        }

        string? colour = action.GetSetting("option") is { Length: > 0 } chosen ? chosen : null;
        if (capability.IsColour && colour != null)
        {
            if (!VirtualDeckColor.TryParse(colour, out int rgb))
                return Failed(SmartHomeText.Pick("顏色無效", "Invalid colour"));
            colour = VirtualDeckColor.Channels(rgb);
            if (capability.Id.StartsWith("miot:", StringComparison.Ordinal)) levelWanted = rgb;
        }
        var request = new SmartHomeRequest(
            capability,
            target,
            levelWanted,
            colour);
        long sendFrom = clock.ElapsedMilliseconds;
        SmartHomeDevice? after = await SmartHomeCommands
            .ApplyAsync(device, request, cancellationToken)
            .ConfigureAwait(false);
        ExpectChange(device.Id);
        if (clock.ElapsedMilliseconds > 1000)
        {
            bool miio = device.Id.StartsWith("miio:", StringComparison.Ordinal);
            DiagnosticLog.Warning("SmartHomeSlowCommand", FormattableString.Invariant(
                $"{device.Name} ({device.Id} at {device.Address}): read {readMs} ms, find {findMs} ms, send {clock.ElapsedMilliseconds - sendFrom} ms")
                + (miio ? device.XiaomiLocalAvailable ? " over the LAN" : " with the cloud as fallback" : string.Empty)
                + (after == null ? "; no answer." : "."));
        }
        if (after == null)
        {
            // The background reader normally finds a moved device before
            // anyone presses; this covers a press in the seconds before it.
            // Relocation only succeeds when the address changed, so the retry
            // cannot loop: a second miss at the new address fails for real.
            return await RelocateAsync(device, cancellationToken).ConfigureAwait(false) != null
                ? await ExecuteCoreAsync(action, level, cancellationToken).ConfigureAwait(false)
                : Failed(device.Name + SmartHomeText.Pick("沒有回應", " did not answer"));
        }

        if (capability.IsColour || capability.IsColourTemperature)
            after = after with { LightMode = capability.IsColour ? "rgb" : "white",
                LastRgbColour = capability.IsColour ? colour : device.LastRgbColour };
        Remember(after);
        SmartHomeCapability shown = after.Capability(capability.Id) ?? capability;
        return State(after, shown);
    }

    private static string Face(
        SmartHomeDevice device,
        SmartHomeCapability capability,
        double? level)
    {
        if (capability.Control == SmartHomeControl.Toggle)
        {
            return capability.Id == SmartHomeCapabilities.PowerId
                ? device.Name
                : device.Name + " · " + capability.Name;
        }
        if (level is double value)
        {
            return device.Name + " " + capability.Format(value)
                + (capability.Unit ?? string.Empty);
        }
        if (capability.Value is { Length: > 0 } current)
        {
            return device.Name + " " + OptionLabel(capability, current)
                + (capability.Unit ?? string.Empty);
        }
        return capability.Id == SmartHomeCapabilities.PowerId
            ? device.Name
            : device.Name + " · " + capability.Name;
    }

    private static bool? CapabilityBool(SmartHomeCapability capability) =>
        bool.TryParse(capability.Value, out bool value) ? value : null;

    private static double? CapabilityNumber(SmartHomeCapability capability) =>
        double.TryParse(
            capability.Value,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out double value)
                ? value
                : null;

    internal static VirtualDeckState State(
        SmartHomeDevice device,
        SmartHomeCapability capability)
    {
        var state = new VirtualDeckState
        {
            Enabled = device.Readiness == SmartHomeReadiness.Ready && !device.Offline,
            Active = CapabilityBool(capability) ?? device.IsOn ?? false,
            StateKnown = CapabilityBool(capability).HasValue || device.IsOn.HasValue,
            Title = Face(device, capability, null),
        };
        if (capability.Id == SmartHomeCapabilities.LightModeId)
        {
            state.Active = device.CurrentLightMode == "rgb";
            state.StateKnown = device.CurrentLightMode != null;
            state.Icon = device.CurrentLightMode == "white" ? "brightness" : "palette";
            state.Title = device.CurrentLightMode switch
            {
                "rgb" => SmartHomeText.Pick("彩光", "Colour"),
                "white" => SmartHomeText.Pick("日光", "White"),
                _ => SmartHomeText.Pick("日光／彩光", "White / colour"),
            };
        }
        // A light is in one mode or the other, so the control for the mode it
        // is not in cannot do anything. Only half of this was here: the
        // colour wheel went quiet in white mode, while the temperature
        // slider stayed live in colour mode and moved without effect.
        if (capability.IsColour && device.CurrentLightMode == "white") state.Enabled = false;
        if (capability.IsColourTemperature && device.CurrentLightMode == "rgb") state.Enabled = false;
        if (capability.IsColour)
        {
            if (VirtualDeckColor.TryParse(capability.Value, out int rgb)
                || capability.Id.StartsWith("miot:", StringComparison.Ordinal)
                    && int.TryParse(capability.Value, out rgb) && rgb is >= 0 and <= 0xFFFFFF)
                state.Color = VirtualDeckColor.Hex(rgb);
        }
        else if (capability.IsColourTemperature && CapabilityNumber(capability) is double temperature)
            state.Color = VirtualDeckColor.Hex(VirtualDeckColor.Temperature(temperature));
        double? currentLevel = CapabilityNumber(capability)
            ?? (capability.Id == SmartHomeCapabilities.BrightnessId ? device.Brightness : null);
        if (capability.Control == SmartHomeControl.Level && !capability.IsColour
            && currentLevel is double value)
            state.Level = Math.Clamp(capability.ToPercent(value) / 100d, 0, 1);
        return state;
    }

    private static string OptionLabel(SmartHomeCapability capability, string value) =>
        capability.Options.FirstOrDefault(option => option.Value == value)?.Label ?? value;

    private static SmartHomeCapability? PrimaryCapability(SmartHomeDevice device) =>
        device.Capabilities.FirstOrDefault(capability =>
            capability.Control != SmartHomeControl.Reading)
        ?? device.Capabilities.FirstOrDefault();

    private static async Task<SmartHomeDevice?> ReadKasaAsync(
        SmartHomeDevice device,
        string? child,
        CancellationToken cancellationToken)
    {
        string? json = await KasaProtocol.SendAsync(
                device.Address,
                KasaProtocol.SysInfoRequest,
                cancellationToken)
            .ConfigureAwait(false);
        // No answer is null, so the reader can count it: handing the cached
        // device back kept an outlet "online" at an address long gone.
        if (json == null)
        {
            return null;
        }
        List<SmartHomeDevice> fresh = KasaProtocol.Parse(device.Address, json);
        return fresh.FirstOrDefault(
                candidate => candidate.Id.Equals(device.Id, StringComparison.OrdinalIgnoreCase))
            ?? device;
    }

    /// <summary>
    /// The same device at the address the router has given it since the scan.
    /// </summary>
    /// <remarks>
    /// DHCP moves a plug or bulb now and then, and the cached address then
    /// points at nothing: every press waited out the timeout and did nothing.
    /// These ids carry a hardware address or serial, so one sweep of the
    /// device's own protocol, about three seconds, finds it again where a full
    /// scan would take fifteen. Null when it did not answer or has not moved.
    /// </remarks>
    private static async Task<SmartHomeDevice?> RelocateAsync(
        SmartHomeDevice device, CancellationToken cancellationToken)
    {
        SmartHomeLan lan = SmartHomeLan.Current();
        string? miioAddress = device.Id.StartsWith("miio:", StringComparison.Ordinal)
            ? await KeyedProtocols.MiioLocateAsync(lan, device.Id["miio:".Length..], cancellationToken)
                .ConfigureAwait(false)
            : null;
        List<SmartHomeDevice> found = device.Id.Split(':')[0] switch
        {
            "kasa" => await KasaProtocol.DiscoverAsync(lan, cancellationToken).ConfigureAwait(false),
            "yeelight" => await BulbProtocols.YeelightAsync(lan, cancellationToken).ConfigureAwait(false),
            "wiz" => await BulbProtocols.WizAsync(lan, cancellationToken).ConfigureAwait(false),
            "lifx" => await BulbProtocols.LifxAsync(lan, cancellationToken).ConfigureAwait(false),
            // A miIO device that answers its hello is reachable on the LAN
            // again, so local commands go to it rather than the cloud.
            "miio" when miioAddress != null =>
                [device with { Address = miioAddress, XiaomiLocalAvailable = true }],
            _ => [],
        };
        SmartHomeDevice? moved = found.FirstOrDefault(
            candidate => candidate.Id.Equals(device.Id, StringComparison.OrdinalIgnoreCase));
        if (moved == null || moved.Address == device.Address && device.XiaomiLocalAvailable == moved.XiaomiLocalAvailable)
            return null;
        moved = device with
        {
            Address = moved.Address,
            IsOn = moved.IsOn ?? device.IsOn,
            Brightness = moved.Brightness ?? device.Brightness,
            XiaomiLocalAvailable = moved.XiaomiLocalAvailable || device.XiaomiLocalAvailable,
            Offline = false,
        };
        Remember(moved);
        return moved;
    }

    private static void Remember(SmartHomeDevice device)
    {
        lock (DeviceSync)
        {
        device = device with { LastRgbColour = device.LastRgbColour ?? Find(device.Id)?.LastRgbColour };
        var updated = _devices.ToList();
        int index = updated.FindIndex(
            candidate => candidate.Id.Equals(device.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            updated[index] = device;
        }
        else
        {
            updated.Add(device);
        }
        _devices = updated;
        if (_readHardware) SmartHomeStore.SaveDevices(updated);
        DeviceChanged?.Invoke(device);
        }
    }

    /// <summary>Read one device's state back for the deck to draw.</summary>
    internal static async Task<VirtualDeckState?> ReadStateAsync(
        VirtualDeckAction action,
        CancellationToken cancellationToken)
    {
        string id = action.GetSetting("device");
        SmartHomeDevice? device = Find(id);
        if (device == null)
        {
            return null;
        }
        device = await RefreshDeviceAsync(device.Id, cancellationToken).ConfigureAwait(false) ?? device;

        string capabilityId = action.GetSetting("capability");
        SmartHomeCapability? capability = capabilityId.Length > 0
            ? device.Capability(capabilityId)
            : device.Capability(SmartHomeCapabilities.PowerId) ?? PrimaryCapability(device);
        return capability == null
            ? new VirtualDeckState
            {
                Enabled = device.Readiness == SmartHomeReadiness.Ready,
                Active = device.IsOn ?? false,
                Title = device.Name,
            }
            : State(device, capability);
    }

    private static VirtualDeckState Failed(string why) => new()
    {
        Enabled = false,
        Active = false,
        Title = why,
    };
}
