using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Secondo.Host.SmartHome;

internal sealed class SmartHomeLan
{
    private readonly Dictionary<string, string> _macs = new(StringComparer.OrdinalIgnoreCase);

    private SmartHomeLan(
        IReadOnlyList<IPAddress> hosts,
        IReadOnlyList<IPAddress> broadcasts,
        IReadOnlyList<IPAddress> locals)
    {
        Hosts = hosts;
        Broadcasts = broadcasts;
        Locals = locals;
    }

    public IReadOnlyList<IPAddress> Locals { get; }

    public IReadOnlyList<IPAddress> Hosts { get; }

    public IReadOnlyList<IPAddress> Broadcasts { get; }

    public static SmartHomeLan Current()
    {
        var hosts = new List<IPAddress>();
        var broadcasts = new List<IPAddress>();
        var locals = new List<IPAddress>();
        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up
                || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }
            foreach (UnicastIPAddressInformation entry in
                adapter.GetIPProperties().UnicastAddresses)
            {
                if (entry.Address.AddressFamily != AddressFamily.InterNetwork
                    || entry.IPv4Mask == null)
                {
                    continue;
                }
                locals.Add(entry.Address);
                AddRange(entry.Address, entry.IPv4Mask, hosts, broadcasts);
            }
        }
        return new SmartHomeLan(hosts, broadcasts, locals);
    }

    private static void AddRange(
        IPAddress address,
        IPAddress mask,
        List<IPAddress> hosts,
        List<IPAddress> broadcasts)
    {
        byte[] own = address.GetAddressBytes();
        byte[] bits = mask.GetAddressBytes();

        if (bits[3] != 255 || bits[2] != 255)
        {
            bits = [255, 255, 255, 0];
        }

        byte[] network = new byte[4];
        byte[] broadcast = new byte[4];
        for (int index = 0; index < 4; index++)
        {
            network[index] = (byte)(own[index] & bits[index]);
            broadcast[index] = (byte)(network[index] | (byte)~bits[index]);
        }
        broadcasts.Add(new IPAddress(broadcast));
        for (int last = 1; last <= 254; last++)
        {
            byte[] candidate = [network[0], network[1], network[2], (byte)last];
            var host = new IPAddress(candidate);
            if (!host.Equals(address))
            {
                hosts.Add(host);
            }
        }
    }

    public async Task ResolveMacsAsync(CancellationToken cancellationToken)
    {
        using var socket = new Socket(
            AddressFamily.InterNetwork,
            SocketType.Dgram,
            ProtocolType.Udp);
        byte[] nudge = [0];
        foreach (IPAddress host in Hosts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                _ = socket.SendTo(nudge, new IPEndPoint(host, 9));
            }
            catch (SocketException)
            {
            }
        }
        await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken)
            .ConfigureAwait(false);
        ReadArpTable();
    }

    private void ReadArpTable()
    {
        string output;
        try
        {
            using var process = Process.Start(new ProcessStartInfo("arp", "-a")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            });
            if (process == null)
            {
                return;
            }
            output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(5000);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception
            or InvalidOperationException)
        {
            return;
        }

        foreach (string line in output.Split('\n'))
        {
            string[] parts = line.Split(
                [' ', '\t'],
                StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2
                || !IPAddress.TryParse(parts[0], out IPAddress? address)
                || address.AddressFamily != AddressFamily.InterNetwork
                || parts[1].Count(character => character == '-') != 5)
            {
                continue;
            }
            string mac = parts[1].ToUpperInvariant();
            if (mac is "FF-FF-FF-FF-FF-FF" or "00-00-00-00-00-00")
            {
                continue;
            }

            byte first = address.GetAddressBytes()[0];
            if (first >= 224 || address.GetAddressBytes()[3] == 255)
            {
                continue;
            }
            _macs[address.ToString()] = mac;
        }
    }

    public IEnumerable<KeyValuePair<string, string>> Neighbours => _macs;

    public static async Task<List<(IPAddress From, byte[] Data)>> SweepAsync(
        SmartHomeLan lan,
        int port,
        byte[] payload,
        TimeSpan listen,
        CancellationToken cancellationToken,
        IEnumerable<IPAddress>? extraTargets = null)
    {
        var answers = new List<(IPAddress, byte[])>();
        using var socket = new Socket(
            AddressFamily.InterNetwork,
            SocketType.Dgram,
            ProtocolType.Udp);
        socket.EnableBroadcast = true;
        socket.Bind(new IPEndPoint(IPAddress.Any, 0));

        foreach (IPAddress target in extraTargets ?? [])
        {
            Send(socket, payload, target, port);
        }
        foreach (IPAddress broadcast in lan.Broadcasts)
        {
            Send(socket, payload, broadcast, port);
        }
        foreach (IPAddress host in lan.Hosts)
        {
            Send(socket, payload, host, port);
        }

        await CollectAsync(socket, answers, listen, cancellationToken)
            .ConfigureAwait(false);
        return answers;
    }

    private static void Send(Socket socket, byte[] payload, IPAddress to, int port)
    {
        try
        {
            _ = socket.SendTo(payload, new IPEndPoint(to, port));
        }
        catch (SocketException)
        {
        }
    }

    internal static async Task CollectAsync(
        Socket socket,
        List<(IPAddress From, byte[] Data)> answers,
        TimeSpan listen,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[8192];
        EndPoint sender = new IPEndPoint(IPAddress.Any, 0);
        DateTime deadline = DateTime.UtcNow + listen;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TimeSpan left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero)
            {
                return;
            }
            try
            {
                SocketReceiveFromResult result = await socket
                    .ReceiveFromAsync(
                            buffer,
                            SocketFlags.None,
                            sender,
                            cancellationToken)
                        .AsTask()
                        .WaitAsync(left, cancellationToken)
                    .ConfigureAwait(false);
                if (result.ReceivedBytes <= 0)
                {
                    continue;
                }
                answers.Add((
                    ((IPEndPoint)result.RemoteEndPoint).Address,
                    buffer[..result.ReceivedBytes]));
            }
            catch (TimeoutException)
            {
                return;
            }
            catch (SocketException)
            {
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    internal static async Task<string?> TcpAskAsync(
        IPAddress address,
        int port,
        string request,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var socket = new Socket(
            AddressFamily.InterNetwork,
            SocketType.Stream,
            ProtocolType.Tcp);
        try
        {
            using var window = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
            window.CancelAfter(timeout);
            await socket.ConnectAsync(
                    new IPEndPoint(address, port),
                    window.Token)
                .ConfigureAwait(false);
            if (request.Length > 0)
            {
                _ = await socket.SendAsync(
                        Encoding.UTF8.GetBytes(request),
                        SocketFlags.None,
                        window.Token)
                    .ConfigureAwait(false);
            }
            byte[] buffer = new byte[16384];
            int read = await socket.ReceiveAsync(
                    buffer,
                    SocketFlags.None,
                    window.Token)
                .ConfigureAwait(false);
            return read > 0
                ? Encoding.UTF8.GetString(buffer, 0, read)
                : null;
        }
        catch (Exception error) when (error is SocketException
            or OperationCanceledException or ObjectDisposedException)
        {
            return null;
        }
    }
}
