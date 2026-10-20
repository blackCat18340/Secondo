using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace ScreenBridge.Audio;

public static class AudioEndpointCatalog
{
    public static IReadOnlyList<AudioEndpoint> PlaybackDevices() =>
        Enumerate(DataFlow.Render, Role.Multimedia);

    public static IReadOnlyList<AudioEndpoint> RecordingDevices() =>
        Enumerate(DataFlow.Capture, Role.Communications);

    internal static string DefaultPlaybackDeviceId()
    {
        using var enumerator = new MMDeviceEnumerator();
        return DefaultDeviceId(enumerator, DataFlow.Render, Role.Multimedia);
    }

    public static string PreferredVirtualCablePlaybackId()
    {
        AudioEndpoint? endpoint = PlaybackDevices()
            .Where(static device => device.IsVirtualCable)
            .OrderByDescending(static device => device.Name.Contains(
                "ScreenBridge Audio Input",
                StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
        return endpoint?.Id ?? string.Empty;
    }

    internal static MMDevice ResolvePlaybackDevice(
        string deviceId,
        bool requireVirtualCable)
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            return FindActiveDevice(enumerator, DataFlow.Render, deviceId);
        }

        if (requireVirtualCable)
        {
            foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(
                DataFlow.Render,
                DeviceState.Active))
            {
                if (IsVirtualCable(device))
                {
                    return device;
                }
                device.Dispose();
            }
            throw new InvalidOperationException(
                "The ScreenBridge audio routing component is not installed. "
                + "Run ScreenBridge Setup and enable soundboard audio routing.");
        }

        return enumerator.GetDefaultAudioEndpoint(
            DataFlow.Render,
            Role.Multimedia);
    }

    internal static MMDevice ResolveRecordingDevice(string deviceId)
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            return FindActiveDevice(enumerator, DataFlow.Capture, deviceId);
        }
        return enumerator.GetDefaultAudioEndpoint(
            DataFlow.Capture,
            Role.Communications);
    }

    private static IReadOnlyList<AudioEndpoint> Enumerate(
        DataFlow flow,
        Role role)
    {
        using var enumerator = new MMDeviceEnumerator();
        string defaultId = DefaultDeviceId(enumerator, flow, role);
        var endpoints = new List<AudioEndpoint>();
        foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(
            flow,
            DeviceState.Active))
        {
            using (device)
            {
                endpoints.Add(new AudioEndpoint(
                    device.ID,
                    device.FriendlyName,
                    string.Equals(
                        device.ID,
                        defaultId,
                        StringComparison.OrdinalIgnoreCase),
                    IsVirtualCable(device)));
            }
        }
        return endpoints;
    }

    private static MMDevice FindActiveDevice(
        MMDeviceEnumerator enumerator,
        DataFlow flow,
        string deviceId)
    {
        foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(
            flow,
            DeviceState.Active))
        {
            if (string.Equals(
                device.ID,
                deviceId,
                StringComparison.OrdinalIgnoreCase))
            {
                return device;
            }
            device.Dispose();
        }
        throw new InvalidOperationException(
            "The selected audio device is not available.");
    }

    private static string DefaultDeviceId(
        MMDeviceEnumerator enumerator,
        DataFlow flow,
        Role role)
    {
        try
        {
            using MMDevice device = enumerator.GetDefaultAudioEndpoint(
                flow,
                role);
            return device.ID;
        }
        catch (COMException)
        {
            return string.Empty;
        }
    }

    private static bool IsVirtualCable(MMDevice device)
    {
        string name = device.FriendlyName;
        return name.Contains(
                "ScreenBridge Audio Input",
                StringComparison.OrdinalIgnoreCase)
            || name.Contains(
                "VB-Audio Virtual Cable",
                StringComparison.OrdinalIgnoreCase)
            || name.Contains(
                "CABLE Input",
                StringComparison.OrdinalIgnoreCase)
            || name.Contains(
                "CABLE Output",
                StringComparison.OrdinalIgnoreCase);
    }
}
