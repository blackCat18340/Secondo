using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace ScreenBridge.Host.Input;

// Plugins use a local WebSocket, not an HTTP server. Keep the port bound for
// its entire lifetime and let .NET implement framing, masking and control frames.
// This needs neither HTTP.sys nor a URL ACL / administrator account.
internal sealed class PluginWebSocketListener : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    internal int Port { get; }

    internal PluginWebSocketListener()
    {
        _listener.Start(16);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    internal async Task<WebSocket> AcceptAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            TcpClient client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                client.NoDelay = true;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                NetworkStream stream = client.GetStream();
                byte[] header = new byte[16 * 1024];
                int length = 0;
                // Do not read past the header: some clients send their first
                // WebSocket frame in the same TCP packet as the upgrade request.
                while (length < header.Length)
                {
                    if (await stream.ReadAsync(header.AsMemory(length, 1), timeout.Token).ConfigureAwait(false) == 0)
                        throw new IOException("Incomplete plugin WebSocket upgrade.");
                    length++;
                    if (length >= 4 && header.AsSpan(length - 4, 4).SequenceEqual("\r\n\r\n"u8)) break;
                }
                if (length == header.Length) throw new InvalidDataException("Plugin HTTP header is too large.");
                string[] lines = Encoding.ASCII.GetString(header, 0, length).Split("\r\n", StringSplitOptions.None);
                string[] request = lines[0].Split(' ');
                var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string line in lines.Skip(1).Where(line => line.Length > 0))
                {
                    int colon = line.IndexOf(':');
                    if (colon < 1 || !fields.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim()))
                        throw new InvalidDataException("Invalid plugin HTTP header.");
                }
                fields.TryGetValue("Sec-WebSocket-Key", out string? key);
                Span<byte> decoded = stackalloc byte[32];
                bool validKey = key != null && Convert.TryFromBase64String(key, decoded, out int keyLength) && keyLength == 16;
                bool Tokens(string name, string token) => fields.TryGetValue(name, out string? value)
                    && value.Split(',').Any(item => item.Trim().Equals(token, StringComparison.OrdinalIgnoreCase));
                if (request.Length != 3 || request[0] != "GET" || request[2] != "HTTP/1.1" || !request[1].StartsWith('/')
                    || !Tokens("Upgrade", "websocket") || !Tokens("Connection", "upgrade") || !validKey
                    || !fields.TryGetValue("Sec-WebSocket-Version", out string? version) || version != "13"
                    || !fields.TryGetValue("Host", out string? host)
                    || !(host.Equals($"127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase)
                        || host.Equals($"localhost:{Port}", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Invalid plugin WebSocket upgrade.");
                string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                byte[] response = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
                await stream.WriteAsync(response, timeout.Token).ConfigureAwait(false);
                return WebSocket.CreateFromStream(stream, true, null, TimeSpan.FromSeconds(20));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or OperationCanceledException or SocketException)
            {
                client.Dispose();
                cancellationToken.ThrowIfCancellationRequested();
                // A malformed or abandoned local upgrade must not consume the
                // plugin's one registration opportunity.
            }
            catch { client.Dispose(); throw; }
        }
    }

    public void Dispose() => _listener.Stop();
}
