using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace ScreenBridge.App;

internal static class NetworkDeviceDiscovery
{
    private const int DiscoveryPort = 28182;
    private const string RequestPrefix = "SCREENBRIDGE_DISCOVER_V2 ";

    internal static async Task<IReadOnlyList<NetworkDeviceInfo>>
        DiscoverAsync(
            TimeSpan timeout,
            CancellationToken cancellationToken)
    {
        string nonce = Guid.NewGuid().ToString("N");
        byte[] request = Encoding.UTF8.GetBytes(RequestPrefix + nonce);
        using var client = new UdpClient(AddressFamily.InterNetwork);
        client.EnableBroadcast = true;
        client.Client.SetSocketOption(
            SocketOptionLevel.Socket,
            SocketOptionName.ReuseAddress,
            true);
        client.Client.Bind(new IPEndPoint(IPAddress.Any, 0));

        IPEndPoint[] destinations = GetBroadcastAddresses()
            .Append(IPAddress.Broadcast)
            .Distinct()
            .Select(address => new IPEndPoint(address, DiscoveryPort))
            .ToArray();
        foreach (IPEndPoint destination in destinations)
        {
            try
            {
                _ = await client.SendAsync(
                        request,
                        destination,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (SocketException)
            {
            }
        }
        await Task.Delay(
                TimeSpan.FromMilliseconds(100),
                cancellationToken)
            .ConfigureAwait(false);
        foreach (IPEndPoint destination in destinations)
        {
            try
            {
                _ = await client.SendAsync(
                        request,
                        destination,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (SocketException)
            {
            }
        }
        await Task.Delay(
                TimeSpan.FromMilliseconds(150),
                cancellationToken)
            .ConfigureAwait(false);
        foreach (IPEndPoint destination in destinations)
        {
            try
            {
                _ = await client.SendAsync(
                        request,
                        destination,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (SocketException)
            {
            }
        }

        using var timeoutSource =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
        timeoutSource.CancelAfter(timeout);
        var devices = new Dictionary<string, NetworkDeviceInfo>(
            StringComparer.OrdinalIgnoreCase);
        while (!timeoutSource.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await client
                    .ReceiveAsync(timeoutSource.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
                when (!cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }

            NetworkDeviceInfo? device = ParseResponse(
                result.Buffer,
                result.RemoteEndPoint.Address,
                nonce);
            if (device != null)
            {
                devices[device.DeviceId] = device;
            }
        }
        return devices.Values
            .OrderBy(device => device.DeviceName)
            .ToArray();
    }

    private static NetworkDeviceInfo? ParseResponse(
        byte[] payload,
        IPAddress address,
        string nonce)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            if (OptionalString(root, "nonce") != nonce
                || OptionalInt(root, "protocol") != 2)
            {
                return null;
            }
            string deviceId = OptionalString(root, "deviceId").Trim();
            string deviceName = OptionalString(root, "deviceName").Trim();
            string model = OptionalString(root, "model").Trim();
            int controlPort = OptionalInt(root, "controlPort");
            if (deviceId.Length is < 8 or > 128
                || controlPort is < 1 or > 65535)
            {
                return null;
            }
            if (deviceName.Length == 0)
            {
                deviceName = model.Length == 0
                    ? "Android"
                    : model;
            }
            return new NetworkDeviceInfo(
                deviceId,
                deviceName,
                address.ToString(),
                controlPort,
                PositiveInt(root, "nativeWidth"),
                PositiveInt(root, "nativeHeight"),
                PositiveInt(root, "physicalWidthMm"),
                PositiveInt(root, "physicalHeightMm"),
                PositiveInt(root, "maximumRefreshRate"),
                PositiveInt(root, "versionCode"),
                OptionalString(root, "versionName"),
                PositiveInt(root, "networkUpdateVersion"),
                OptionalBoolean(root, "streaming"));
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static IEnumerable<IPAddress> GetBroadcastAddresses()
    {
        foreach (NetworkInterface network in
                 NetworkInterface.GetAllNetworkInterfaces())
        {
            if (network.OperationalStatus != OperationalStatus.Up
                || network.NetworkInterfaceType
                    is NetworkInterfaceType.Loopback
                    or NetworkInterfaceType.Tunnel)
            {
                continue;
            }
            foreach (UnicastIPAddressInformation unicast in network
                         .GetIPProperties()
                         .UnicastAddresses)
            {
                if (unicast.Address.AddressFamily
                        != AddressFamily.InterNetwork
                    || unicast.IPv4Mask == null)
                {
                    continue;
                }
                byte[] address = unicast.Address.GetAddressBytes();
                byte[] mask = unicast.IPv4Mask.GetAddressBytes();
                var broadcast = new byte[4];
                for (int index = 0; index < broadcast.Length; index++)
                {
                    broadcast[index] = (byte)(
                        address[index] | ~mask[index]);
                }
                yield return new IPAddress(broadcast);
            }
        }
    }

    private static string OptionalString(
        JsonElement root,
        string name)
    {
        return root.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
    }

    private static int OptionalInt(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement value)
            && value.TryGetInt32(out int result)
                ? result
                : 0;
    }

    private static int PositiveInt(JsonElement root, string name)
    {
        return Math.Max(0, OptionalInt(root, name));
    }

    private static bool OptionalBoolean(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement value)
            && value.ValueKind is JsonValueKind.True;
    }
}

internal sealed record NetworkDeviceInfo(
    string DeviceId,
    string DeviceName,
    string Address,
    int ControlPort,
    int NativeWidth,
    int NativeHeight,
    int PhysicalWidthMm,
    int PhysicalHeightMm,
    int MaximumRefreshRate,
    int AppVersionCode,
    string AppVersionName,
    int NetworkUpdateVersion,
    bool IsStreaming);
