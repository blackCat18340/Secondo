using System.Net;
using System.Net.Sockets;

namespace ScreenBridge.Host.Network;

internal sealed class NetworkControlConnection : IAsyncDisposable
{
    private readonly TcpClient _client;

    private NetworkControlConnection(
        TcpClient client,
        IPAddress remoteAddress)
    {
        _client = client;
        RemoteAddress = remoteAddress;
        Stream = client.GetStream();
    }

    internal NetworkStream Stream { get; }

    internal IPAddress RemoteAddress { get; }

    internal static async Task<NetworkControlConnection> ConnectAsync(
        string address,
        int port,
        CancellationToken cancellationToken)
    {
        IPAddress remoteAddress = await ResolveIpv4Async(
                address,
                cancellationToken)
            .ConfigureAwait(false);
        var client = new TcpClient(AddressFamily.InterNetwork)
        {
            NoDelay = true,
            ReceiveBufferSize = 64 * 1024,
            SendBufferSize = 64 * 1024,
        };
        try
        {
            await client
                .ConnectAsync(remoteAddress, port, cancellationToken)
                .ConfigureAwait(false);
            client.Client.SetSocketOption(
                SocketOptionLevel.Socket,
                SocketOptionName.KeepAlive,
                true);
            TrySetTrafficClass(client.Client, 0xB8);
            return new NetworkControlConnection(
                client,
                remoteAddress);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task<IPAddress> ResolveIpv4Async(
        string address,
        CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(address, out IPAddress? parsed)
            && parsed.AddressFamily == AddressFamily.InterNetwork)
        {
            return parsed;
        }
        IPAddress[] addresses = await Dns
            .GetHostAddressesAsync(address, cancellationToken)
            .ConfigureAwait(false);
        return addresses.FirstOrDefault(candidate =>
                candidate.AddressFamily == AddressFamily.InterNetwork)
            ?? throw new IOException(
                $"ScreenBridge could not resolve an IPv4 address for {address}.");
    }

    private static void TrySetTrafficClass(Socket socket, int value)
    {
        try
        {
            socket.SetSocketOption(
                SocketOptionLevel.IP,
                SocketOptionName.TypeOfService,
                value);
        }
        catch (SocketException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Stream.DisposeAsync().ConfigureAwait(false);
        _client.Dispose();
    }
}
