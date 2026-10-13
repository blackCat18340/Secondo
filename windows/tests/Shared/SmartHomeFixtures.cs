using System;

namespace ScreenBridge.Host.SmartHome;

internal static class SmartHomeFixtures
{
    internal static SmartHomeDevice SwitchBot(string type) => new(
        Id: "switchbot:SAMPLE" + type.GetHashCode(StringComparison.Ordinal),
        Brand: "SwitchBot",
        Name: type,
        Model: type,
        Address: string.Empty,
        Capabilities: SwitchBotCloud.CapabilitiesFor(type),
        Readiness: SmartHomeReadiness.Ready);

    internal static SmartHomeDevice Infrared(string remoteType) => new(
        Id: "switchbot-ir:SAMPLE" + remoteType.GetHashCode(StringComparison.Ordinal),
        Brand: "SwitchBot",
        Name: remoteType,
        Model: remoteType,
        Address: string.Empty,
        Capabilities: SwitchBotCloud.InfraredCapabilitiesFor(remoteType),
        Readiness: SmartHomeReadiness.Ready,
        Note: SmartHomeText.Pick("紅外線", "Infrared"));
}
