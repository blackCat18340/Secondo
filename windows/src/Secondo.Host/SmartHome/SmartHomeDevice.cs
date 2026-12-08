namespace Secondo.Host.SmartHome;

internal enum SmartHomeReadiness
{
    Ready,

    NeedsCredential,

    Identified,
}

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
    public bool? IsOn { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Offline { get; init; }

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

    public bool Switchable => Has(SmartHomeCapabilities.PowerId);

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

    public int ControlCount => Capabilities.Count(
        capability => capability.Control != SmartHomeControl.Reading);
}
