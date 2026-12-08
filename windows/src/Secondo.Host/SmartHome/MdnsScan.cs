using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Secondo.Host.SmartHome;

internal static class MdnsScan
{
    private const int Port = 5353;
    private static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");

    private static readonly (string Service, string Brand)[] Services =
    [
        ("_googlecast._tcp.local", "Google Cast"),
        ("_sonos._tcp.local", "Sonos"),
        ("_hap._tcp.local", "HomeKit"),
        ("_matter._tcp.local", "Matter"),
        ("_matterc._udp.local", "Matter"),
        ("_hue._tcp.local", "Philips Hue"),
        ("_nanoleafapi._tcp.local", "Nanoleaf"),
        ("_shelly._tcp.local", "Shelly"),
        ("_esphomelib._tcp.local", "ESPHome"),
        ("_wled._tcp.local", "WLED"),
        ("_miio._udp.local", "米家"),
        ("_tplink._tcp.local", "TP-Link"),
        ("_airplay._tcp.local", "AirPlay"),
        ("_spotify-connect._tcp.local", "Spotify Connect"),
        ("_switchbot._tcp.local", "SwitchBot"),
    ];

    internal static async Task<List<SmartHomeDevice>> DiscoverAsync(
        SmartHomeLan lan,
        CancellationToken cancellationToken)
    {
        var records = new Records();
        using var socket = new Socket(
            AddressFamily.InterNetwork,
            SocketType.Dgram,
            ProtocolType.Udp);

        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Any, 0));
            socket.SetSocketOption(
                SocketOptionLevel.IP,
                SocketOptionName.MulticastTimeToLive,
                2);
        }
        catch (SocketException)
        {
            return [];
        }

        var endpoint = new IPEndPoint(Group, Port);
        var questions = new List<byte[]>();
        foreach ((string service, _) in Services)
        {
            questions.Add(Query(service));
        }

        questions.Add(Query("_services._dns-sd._udp.local"));

        var answers = new List<(IPAddress From, byte[] Data)>();
        for (int round = 0; round < 2; round++)
        {
            foreach (IPAddress local in lan.Locals.Count > 0
                ? lan.Locals
                : (IReadOnlyList<IPAddress>)[IPAddress.Any])
            {
                try
                {
                    socket.SetSocketOption(
                        SocketOptionLevel.IP,
                        SocketOptionName.MulticastInterface,
                        local.GetAddressBytes());
                }
                catch (SocketException)
                {
                    continue;
                }
                foreach (byte[] question in questions)
                {
                    Send(socket, endpoint, question);
                }
            }

            await SmartHomeLan.CollectAsync(
                    socket,
                    answers,
                    TimeSpan.FromSeconds(4),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        foreach ((IPAddress from, byte[] data) in answers)
        {
            try
            {
                Parse(data, from, records);
            }
            catch (Exception error) when (error is ArgumentOutOfRangeException
                or IndexOutOfRangeException or ArgumentException)
            {
            }
        }
        return Build(records);
    }

    private static void Send(Socket socket, IPEndPoint to, byte[] payload)
    {
        try
        {
            _ = socket.SendTo(payload, to);
        }
        catch (SocketException)
        {
        }
    }

    private static byte[] Query(string service)
    {
        var frame = new List<byte>(64)
        {
            0, 0,
            0, 0,
            0, 1,
            0, 0, 0, 0, 0, 0,
        };
        foreach (string label in service.Split('.'))
        {
            if (label.Length == 0)
            {
                continue;
            }
            frame.Add((byte)label.Length);
            frame.AddRange(Encoding.ASCII.GetBytes(label));
        }
        frame.Add(0);
        frame.AddRange([0, 12]);

        frame.AddRange([0x80, 1]);
        return [.. frame];
    }

    private sealed class Records
    {
        public Dictionary<string, HashSet<string>> Instances { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, string> Hosts { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, Dictionary<string, string>> Text { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, string> Addresses { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, string> Senders { get; } =
            new(StringComparer.OrdinalIgnoreCase);
    }

    private static void Parse(byte[] data, IPAddress from, Records records)
    {
        if (data.Length < 12)
        {
            return;
        }
        int questions = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4, 2));
        int total = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(6, 2))
            + BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(8, 2))
            + BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(10, 2));

        int offset = 12;
        for (int index = 0; index < questions && offset < data.Length; index++)
        {
            _ = ReadName(data, ref offset);
            offset += 4;
        }

        for (int index = 0; index < total && offset + 10 <= data.Length; index++)
        {
            string name = ReadName(data, ref offset);
            if (offset + 10 > data.Length)
            {
                return;
            }
            int type = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));
            int length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset + 8, 2));
            offset += 10;
            if (offset + length > data.Length)
            {
                return;
            }
            int body = offset;
            offset += length;

            switch (type)
            {
                case 12:
                {
                    int cursor = body;
                    string instance = ReadName(data, ref cursor);
                    if (!records.Instances.TryGetValue(
                            name,
                            out HashSet<string>? bucket))
                    {
                        bucket = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        records.Instances[name] = bucket;
                    }
                    _ = bucket.Add(instance);
                    records.Senders[instance] = from.ToString();
                    break;
                }

                case 33:
                {
                    int cursor = body + 6;
                    records.Hosts[name] = ReadName(data, ref cursor);
                    records.Senders[name] = from.ToString();
                    break;
                }

                case 16:
                {
                    var pairs = new Dictionary<string, string>(
                        StringComparer.OrdinalIgnoreCase);
                    int cursor = body;
                    while (cursor < body + length && cursor < data.Length)
                    {
                        int size = data[cursor++];
                        if (size == 0 || cursor + size > data.Length)
                        {
                            break;
                        }
                        string entry = Encoding.UTF8.GetString(data, cursor, size);
                        cursor += size;
                        int equals = entry.IndexOf('=');
                        if (equals > 0)
                        {
                            pairs[entry[..equals]] = entry[(equals + 1)..];
                        }
                    }
                    records.Text[name] = pairs;
                    records.Senders[name] = from.ToString();
                    break;
                }

                case 1:
                    if (length == 4)
                    {
                        records.Addresses[name] = new IPAddress(
                            data[body..(body + 4)]).ToString();
                    }
                    break;
            }
        }
    }

    private static string ReadName(byte[] data, ref int offset)
    {
        var labels = new List<string>();
        int cursor = offset;
        int after = -1;
        int hops = 0;

        while (cursor < data.Length && hops++ < 64)
        {
            int size = data[cursor];
            if (size == 0)
            {
                cursor++;
                break;
            }
            if ((size & 0xC0) == 0xC0)
            {
                if (cursor + 1 >= data.Length)
                {
                    break;
                }
                int target = ((size & 0x3F) << 8) | data[cursor + 1];
                if (after < 0)
                {
                    after = cursor + 2;
                }
                if (target >= data.Length || target == cursor)
                {
                    break;
                }
                cursor = target;
                continue;
            }
            if (cursor + 1 + size > data.Length)
            {
                break;
            }
            labels.Add(Encoding.UTF8.GetString(data, cursor + 1, size));
            cursor += 1 + size;
        }

        offset = after >= 0 ? after : cursor;
        return string.Join(".", labels);
    }

    private static List<SmartHomeDevice> Build(Records records)
    {
        var found = new List<SmartHomeDevice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach ((string service, string brand) in Services)
        {
            if (!records.Instances.TryGetValue(service, out HashSet<string>? instances))
            {
                continue;
            }
            foreach (string instance in instances)
            {
                records.Text.TryGetValue(
                    instance,
                    out Dictionary<string, string>? text);

                string label = instance.EndsWith("." + service, StringComparison.OrdinalIgnoreCase)
                    ? instance[..^(service.Length + 1)]
                    : instance.Split('.')[0];
                string name = text != null && text.TryGetValue("fn", out string? friendly)
                    ? friendly
                    : Unescape(label);
                string model = text != null && text.TryGetValue("md", out string? made)
                    ? made
                    : string.Empty;

                string address = string.Empty;
                if (records.Hosts.TryGetValue(instance, out string? host)
                    && records.Addresses.TryGetValue(host, out string? resolved))
                {
                    address = resolved;
                }
                else if (records.Senders.TryGetValue(instance, out string? sender))
                {
                    address = sender;
                }

                string id = "mdns:" + service + ":" + label;
                if (!seen.Add(id))
                {
                    continue;
                }
                found.Add(new SmartHomeDevice(
                    Id: id,
                    Brand: brand,
                    Name: name.Length > 0 ? name : label,
                    Model: model,
                    Address: address,
                    Capabilities: [],
                    Readiness: SmartHomeReadiness.Identified,
                    Note: SmartHomeText.Pick("由 mDNS 發現", "found over mDNS")));
            }
        }

        if (records.Instances.TryGetValue(
                "_services._dns-sd._udp.local",
                out HashSet<string>? offered))
        {
            HashSet<string> known = Services
                .Select(entry => entry.Service)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string service in offered)
            {
                if (known.Contains(service)
                    || service.StartsWith("_workstation.", StringComparison.OrdinalIgnoreCase)
                    || service.StartsWith("_smb.", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string id = "mdns-service:" + service;
                if (seen.Add(id))
                {
                    found.Add(new SmartHomeDevice(
                        Id: id,
                        Brand: SmartHomeText.Pick("未知", "Unknown"),
                        Name: service,
                        Model: string.Empty,
                        Address: string.Empty,
                        Capabilities: [],
                        Readiness: SmartHomeReadiness.Identified,
                        Note: SmartHomeText.Pick("網路上有這類服務，尚未支援", "this kind of service is present, not supported yet")));
                }
            }
        }
        return found;
    }

    private static string Unescape(string label) => label
        .Replace("\\032", " ", StringComparison.Ordinal)
        .Replace("\\.", ".", StringComparison.Ordinal);
}
