using System.Collections.Generic;
using System.Linq;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// Whether a found device can be driven right now.
/// </summary>
/// <remarks>
/// A scan finds far more than it can control. Kasa answers to anyone on the
/// LAN, while a Xiaomi bulb hands out its id and blanks the token slot, so it
/// is visible and mute until an account supplies the key. Reporting that
/// difference is the point: the alternative is a list of devices that silently
/// do nothing.
/// </remarks>
internal enum SmartHomeReadiness
{
    /// <summary>Controllable now, with what is already stored.</summary>
    Ready,

    /// <summary>Found, identified, and waiting on a token or key.</summary>
    NeedsCredential,

    /// <summary>
    /// Found and named, with no control path here. A scan still reports it,
    /// because "that device exists and is called this" is the answer to why a
    /// thing on the network is unaccounted for.
    /// </summary>
    Identified,
}

/// <summary>
/// One controllable thing, named the way its owner named it.
/// </summary>
/// <param name="Id">
/// Stable across scans and across reboots, because a deck key stores it. It is
/// keyed on hardware identity (MAC, miIO device id, Tuya gwId), never on the
/// IP address, which DHCP moves.
/// </param>
/// <param name="Capabilities">
/// Everything this device can do, in its own words. This is the only record of
/// what a device offers: the deck's keys are generated from it and the executor
/// dispatches on it, so a capability listed here and unimplemented is a key that
/// does nothing — which the coverage check turns into a build failure.
/// </param>
internal sealed record SmartHomeDevice(
    string Id,
    string Brand,
    string Name,
    string Model,
    string Address,
    IReadOnlyList<SmartHomeCapability> Capabilities,
    SmartHomeReadiness Readiness,
    string? Note = null)
{
    /// <summary>Last known power state, when the device reports one.</summary>
    public bool? IsOn { get; init; }

    /// <summary>
    /// The device is known about but is not reachable: a bulb whose socket
    /// is off, or anything the account says is away. Nothing it offers can
    /// be operated, so nothing it offers should look operable.
    /// </summary>
    /// <remarks>
    /// Deliberately not saved with the device. Being unreachable is true of
    /// a moment, not of a device, and a cache that remembered it greyed out
    /// a working bulb every time the app started until somebody scanned by
    /// hand. Forgetting it means the first command finds out instead.
    /// </remarks>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Offline { get; init; }

    /// <summary>0-100, when the device has a brightness to report.</summary>
    public int? Brightness { get; init; }
    public string? LightMode { get; init; }
    public string? LastRgbColour { get; init; }
    public bool SupportsLightMode => Capabilities.Any(c => c.IsColour) && Capabilities.Any(c => c.IsColourTemperature);
    public string? CurrentLightMode => LightMode ?? (Model.StartsWith("yeelink.light.", StringComparison.OrdinalIgnoreCase)
        && Capabilities.FirstOrDefault(c => c.PropertyType.Contains(":property:mode:", StringComparison.Ordinal))?.Value is "1" or "3" ? "rgb"
        : Model.StartsWith("yeelink.light.", StringComparison.OrdinalIgnoreCase)
        && Capabilities.FirstOrDefault(c => c.PropertyType.Contains(":property:mode:", StringComparison.Ordinal))?.Value is "2" ? "white"
        : null);
    public IEnumerable<SmartHomeCapability> AvailableCapabilities => SupportsLightMode
        ? Capabilities.Append(new SmartHomeCapability(SmartHomeCapabilities.LightModeId,
            SmartHomeText.Pick("燈光模式", "Light mode"), SmartHomeControl.Choice)
            { Value = CurrentLightMode, Options = [new("white", SmartHomeText.Pick("日光", "White")),
                new("rgb", SmartHomeText.Pick("彩光", "Colour"))] })
        : Capabilities;

    public string? XiaomiDeviceId { get; init; }
    public string? XiaomiRegion { get; init; }
    public bool XiaomiLocalAvailable { get; init; }

    public bool Has(string capabilityId) => Capabilities.Any(
        capability => capability.Id.Equals(
            capabilityId,
            StringComparison.OrdinalIgnoreCase));

    public SmartHomeCapability? Capability(string capabilityId) =>
        AvailableCapabilities.FirstOrDefault(capability => capability.Id.Equals(
            capabilityId,
            StringComparison.OrdinalIgnoreCase));

    /// <summary>Can this be switched on and off at all?</summary>
    public bool Switchable => Has(SmartHomeCapabilities.PowerId);

    /// <summary>The line shown in the scan result.</summary>
    public string Describe()
    {
        var parts = new List<string> { Brand };
        if (Model.Length > 0)
        {
            parts.Add(Model);
        }
        if (Address.Length > 0)
        {
            parts.Add(Address);
        }
        if (IsOn is bool on)
        {
            parts.Add(on ? SmartHomeText.Pick("開", "On") : SmartHomeText.Pick("關", "Off"));
        }
        if (Readiness != SmartHomeReadiness.Ready)
        {
            parts.Add(Note ?? (Readiness == SmartHomeReadiness.NeedsCredential
                ? SmartHomeText.Pick("需要憑證", "needs a key")
                : SmartHomeText.Pick("僅識別", "identified only")));
        }
        else if (Note != null)
        {
            parts.Add(Note);
        }
        return string.Join(" · ", parts);
    }

    /// <summary>How many controls this device puts on the deck.</summary>
    public int ControlCount => Capabilities.Count(
        capability => capability.Control != SmartHomeControl.Reading);
}
