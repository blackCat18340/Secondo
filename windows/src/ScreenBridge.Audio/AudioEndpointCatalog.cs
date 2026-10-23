using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace ScreenBridge.Audio;

public static class AudioEndpointCatalog
{
    public static IReadOnlyList<AudioEndpoint> PlaybackDevices() => Enumerate(DataFlow.Render, Role.Multimedia);
    public static IReadOnlyList<AudioEndpoint> RecordingDevices() => Enumerate(DataFlow.Capture, Role.Console);

    internal static string DefaultPlaybackDeviceId()
    {
        using var enumerator = new MMDeviceEnumerator();
        return DefaultDeviceId(enumerator, DataFlow.Render, Role.Multimedia);
    }

    internal static MMDevice ResolvePlaybackDevice(string deviceId)
    {
        using var enumerator = new MMDeviceEnumerator();
        if (string.IsNullOrWhiteSpace(deviceId))
            return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        MMDevice device = enumerator.GetDevice(deviceId);
        if (device.State == DeviceState.Active) return device;
        device.Dispose();
        throw new InvalidOperationException("The Windows playback device is unavailable.");
    }

    private static IReadOnlyList<AudioEndpoint> Enumerate(DataFlow flow, Role role)
    {
        using var enumerator = new MMDeviceEnumerator();
        string defaultId = DefaultDeviceId(enumerator, flow, role);
        var endpoints = new List<AudioEndpoint>();
        foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
            using (device)
                endpoints.Add(new AudioEndpoint(device.ID, device.FriendlyName,
                    device.ID.Equals(defaultId, StringComparison.OrdinalIgnoreCase)));
        return endpoints;
    }

    private static string DefaultDeviceId(MMDeviceEnumerator enumerator, DataFlow flow, Role role)
    {
        try
        {
            using MMDevice device = enumerator.GetDefaultAudioEndpoint(flow, role);
            return device.ID;
        }
        catch (COMException) { return string.Empty; }
    }
}
