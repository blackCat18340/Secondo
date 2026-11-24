namespace ScreenBridge.App;

// DNS-SD works with Apple's local-network permission, without the multicast
// entitlement needed for an app-specific broadcast discovery protocol on iOS.
internal static class BonjourDeviceDiscovery
{
    private const string Service = "_screenbridge._tcp.local";
    private static readonly IPEndPoint Destination = new(IPAddress.Parse("224.0.0.251"), 5353);

    internal static async Task<IReadOnlyList<NetworkDeviceInfo>> DiscoverAsync(
        TimeSpan timeout, CancellationToken cancellationToken)
    {
        var instances = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new Dictionary<string, (string Host, int Port)>(StringComparer.OrdinalIgnoreCase);
        var texts = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var addresses = new Dictionary<string, IPAddress>(StringComparer.OrdinalIgnoreCase);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(timeout);
        try
        {
            using var socket = new UdpClient(AddressFamily.InterNetwork);
            socket.ExclusiveAddressUse = false;
            socket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.Client.Bind(new IPEndPoint(IPAddress.Any, 5353));
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
            {
                foreach (var local in nic.GetIPProperties().UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
                {
                    try { socket.JoinMulticastGroup(Destination.Address, local.Address); }
                    catch (SocketException) { }
                }
            }
            var asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            async Task Query(string name, ushort type)
            {
                if (!asked.Add($"{name}:{type}")) return;
                byte[] packet = Question(name, type);
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
                {
                    foreach (var unicast in nic.GetIPProperties().UnicastAddresses
                        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
                    {
                        try
                        {
                            socket.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface,
                                unicast.Address.GetAddressBytes());
                            await socket.SendAsync(packet, Destination, stop.Token).ConfigureAwait(false);
                        }
                        catch (SocketException) { }
                    }
                }
            }
            await Query(Service, 12).ConfigureAwait(false);
            while (!stop.IsCancellationRequested)
            {
                UdpReceiveResult response = await socket.ReceiveAsync(stop.Token).ConfigureAwait(false);
                try
                {
                    Parse(response.Buffer, instances, targets, texts, addresses);
                    foreach (string instance in instances)
                    {
                        await Query(instance, 33).ConfigureAwait(false);
                        await Query(instance, 16).ConfigureAwait(false);
                    }
                    foreach (var target in targets.Values) await Query(target.Host, 1).ConfigureAwait(false);
                }
                catch (InvalidDataException) { }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        catch (SocketException) { }
        var devices = new List<NetworkDeviceInfo>();
        foreach (string instance in instances)
        {
            if (!targets.TryGetValue(instance, out var target) || !addresses.TryGetValue(target.Host, out IPAddress? address)
                || !texts.TryGetValue(instance, out var txt)) continue;
            var data = new Dictionary<string, object> { ["protocol"] = 2, ["nonce"] = "bonjour", ["controlPort"] = target.Port };
            foreach (string key in new[] { "deviceId", "deviceName", "model", "platform", "versionName" })
                if (txt.TryGetValue(key, out string? value)) data[key] = value;
            foreach (string key in new[] { "nativeWidth", "nativeHeight", "physicalWidthMm", "physicalHeightMm",
                "maximumRefreshRate", "versionCode", "networkUpdateVersion", "virtualDeckProtocol" })
                if (txt.TryGetValue(key, out string? value) && double.TryParse(value,
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double number)
                    && double.IsFinite(number) && number >= 0 && number <= int.MaxValue) data[key] = (int)Math.Round(number);
            data["streaming"] = txt.GetValueOrDefault("streaming") == "true";
            NetworkDeviceInfo? device = NetworkDeviceDiscovery.ParseResponse(JsonSerializer.SerializeToUtf8Bytes(data), address, "bonjour");
            if (device != null) devices.Add(device);
        }
        return devices;
    }

    private static byte[] Question(string name, ushort type)
    {
        using var output = new MemoryStream();
        output.Write(new byte[] { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 });
        foreach (string label in name.Split('.'))
        {
            byte[] bytes = Encoding.UTF8.GetBytes(label);
            output.WriteByte((byte)bytes.Length); output.Write(bytes);
        }
        output.WriteByte(0);
        output.Write(new byte[] { (byte)(type >> 8), (byte)type, 0, 1 });
        return output.ToArray();
    }

    private static void Parse(byte[] data, HashSet<string> instances,
        Dictionary<string, (string Host, int Port)> targets,
        Dictionary<string, Dictionary<string, string>> texts, Dictionary<string, IPAddress> addresses)
    {
        int U16(int at) => at < 0 || at + 2 > data.Length ? throw new InvalidDataException()
            : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at, 2));
        if (data.Length < 12 || (U16(2) & 0x8000) == 0) return;
        int offset = 12;
        for (int q = 0; q < U16(4); q++) { _ = Name(data, ref offset); offset += 4; }
        int count = U16(6) + U16(8) + U16(10);
        for (int r = 0; r < count; r++)
        {
            string name = Name(data, ref offset);
            int type = U16(offset), length = U16(offset + 8), start = offset + 10, end = start + length;
            if (end > data.Length) throw new InvalidDataException();
            offset = end;
            if (type == 12 && name.Equals(Service, StringComparison.OrdinalIgnoreCase))
            {
                int at = start; string instance = Name(data, ref at);
                if (instance.EndsWith("." + Service, StringComparison.OrdinalIgnoreCase)) instances.Add(instance);
            }
            else if (type == 33 && length >= 7 && name.EndsWith("." + Service, StringComparison.OrdinalIgnoreCase))
            {
                int at = start + 6; targets[name] = (Name(data, ref at), U16(start + 4));
            }
            else if (type == 16 && name.EndsWith("." + Service, StringComparison.OrdinalIgnoreCase))
            {
                var txt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int at = start; at < end;)
                {
                    int size = data[at++];
                    if (at + size > end) throw new InvalidDataException();
                    string item = Encoding.UTF8.GetString(data, at, size); at += size;
                    int equals = item.IndexOf('='); if (equals > 0) txt[item[..equals]] = item[(equals + 1)..];
                }
                texts[name] = txt;
            }
            else if (type == 1 && length == 4) addresses[name] = new IPAddress(data.AsSpan(start, 4));
        }
    }
    private static string Name(byte[] data, ref int offset)
    {
        int at = offset, after = -1;
        var labels = new List<string>();
        for (int hops = 0; hops < 64; hops++)
        {
            if (at >= data.Length) throw new InvalidDataException();
            int size = data[at++];
            if (size == 0) { offset = after >= 0 ? after : at; return string.Join('.', labels); }
            if ((size & 0xc0) == 0xc0)
            {
                if (at >= data.Length) throw new InvalidDataException();
                if (after < 0) after = at + 1;
                at = ((size & 63) << 8) | data[at]; continue;
            }
            if (size > 63 || at + size > data.Length) throw new InvalidDataException();
            labels.Add(Encoding.UTF8.GetString(data, at, size)); at += size;
        }
        throw new InvalidDataException("DNS name pointer loop.");
    }
}
