using System.Buffers.Binary;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Threading;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// One multicast question that most of the smart home answers by name.
/// </summary>
/// <remarks>
/// Brand protocols find the devices they know about. mDNS finds the rest:
/// anything speaking HomeKit, Matter, Cast, Sonos, Hue or an open firmware
/// publishes a service record carrying the name its owner typed into an app.
/// That is the difference between a scan that lists six things and a scan that
/// accounts for everything on the network.
/// </remarks>
internal static class MdnsScan
{
    private const int Port = 5353;
    private static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");

    /// <summary>
    /// The service types worth asking for by name, and what they mean.
    /// </summary>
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

        // An ephemeral port, never 5353. Windows already runs a resolver there,
        // and SO_REUSEADDR lets a second socket bind it while delivering the
        // packets to only one of them — so binding 5353 appears to work and then
        // receives nothing at all. Every question below sets the
        // unicast-response bit instead, which makes responders answer straight
        // back to whatever port asked.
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

        // The meta-query: every responder lists the service types it offers, so
        // a brand nobody thought to ask for still turns up.
        questions.Add(Query("_services._dns-sd._udp.local"));

        // Once per interface, with the outgoing one named. Leaving the choice to
        // Windows sends every query down a virtual adapter and finds nothing,
        // which is exactly how this probe first came back empty on a machine
        // with the real network on Wi-Fi.
        // Two rounds, which is what mDNS expects of a querier anyway. One round
        // is enough on a quiet network and loses answers on a busy one: the other
        // brand probes are sweeping every address at the same time, and a single
        // datagram that collides with that is simply gone.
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
                // A malformed or truncated response from one responder must not
                // lose the rest of the scan.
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

    /// <summary>A single PTR question, which is all a discovery needs.</summary>
    private static byte[] Query(string service)
    {
        var frame = new List<byte>(64)
        {
            0, 0,       // id: multicast DNS ignores it
            0, 0,       // flags: a standard query
            0, 1,       // one question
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
        frame.AddRange([0, 12]);        // PTR

        // Class IN with the top bit set: answer me directly, not to the group.
        frame.AddRange([0x80, 1]);
        return [.. frame];
    }

    private sealed class Records
    {
        /// <summary>service type -> instance names.</summary>
        public Dictionary<string, HashSet<string>> Instances { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>instance -> host name from its SRV record.</summary>
        public Dictionary<string, string> Hosts { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>instance -> TXT key/value pairs.</summary>
        public Dictionary<string, Dictionary<string, string>> Text { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>host name -> address.</summary>
        public Dictionary<string, string> Addresses { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>instance -> the address the answer itself came from.</summary>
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
                case 12:    // PTR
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

                case 33:    // SRV
                {
                    int cursor = body + 6;
                    records.Hosts[name] = ReadName(data, ref cursor);
                    records.Senders[name] = from.ToString();
                    break;
                }

                case 16:    // TXT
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

                case 1:     // A
                    if (length == 4)
                    {
                        records.Addresses[name] = new IPAddress(
                            data[body..(body + 4)]).ToString();
                    }
                    break;
            }
        }
    }

    /// <summary>
    /// Read a DNS name, following the compression pointers.
    /// </summary>
    /// <remarks>
    /// A response reuses earlier names by 14-bit offset rather than repeating
    /// them, and a record's own name is almost always a pointer. The hop budget
    /// stops a malformed packet whose pointers loop.
    /// </remarks>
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

        // Whatever the meta-query turned up that no brand above claims. These
        // are reported as-is rather than guessed at.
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

    /// <summary>mDNS escapes a dot or a space in an instance label.</summary>
    private static string Unescape(string label) => label
        .Replace("\\032", " ", StringComparison.Ordinal)
        .Replace("\\.", ".", StringComparison.Ordinal);
}
