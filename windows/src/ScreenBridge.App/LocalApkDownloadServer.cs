using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenBridge.App;

internal sealed class LocalApkDownloadServer : IDisposable
{
    private const int DownloadPort = 28185;
    private const int MaximumRequestBytes = 8192;

    private readonly string _apkPath;
    private readonly string _downloadPath;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _acceptLoop;
    private int _disposed;

    private LocalApkDownloadServer(
        string apkPath,
        IReadOnlyList<NetworkAddressChoice> addresses)
    {
        _apkPath = apkPath;
        Addresses = addresses;
        string token = Convert.ToHexString(
                RandomNumberGenerator.GetBytes(16))
            .ToLowerInvariant();
        _downloadPath =
            $"/android/{token}/ScreenBridge-Android.apk";
        _listener = new TcpListener(
            IPAddress.Any,
            DownloadPort);
        _listener.Server.ExclusiveAddressUse = true;
        _listener.Start(4);
        _acceptLoop = AcceptLoopAsync();
    }

    internal event Action? DownloadCompleted;

    internal IReadOnlyList<NetworkAddressChoice> Addresses
    {
        get;
    }

    internal static LocalApkDownloadServer Start(string apkPath)
    {
        if (!File.Exists(apkPath))
        {
            throw new FileNotFoundException(
                LocalizationManager.Text(
                    "找不到安裝包內的 Android APK。",
                    "The packaged Android APK was not found."),
                apkPath);
        }

        IReadOnlyList<NetworkAddressChoice> addresses =
            FindLocalAddresses();
        if (addresses.Count == 0)
        {
            throw new InvalidOperationException(
                LocalizationManager.Text(
                    "找不到可供 Android 裝置連線的區域網路。",
                    "No local network is available for the Android device."));
        }

        try
        {
            return new LocalApkDownloadServer(apkPath, addresses);
        }
        catch (SocketException error)
        {
            throw new IOException(
                LocalizationManager.Text(
                    "無法開啟本機 APK 下載連接埠。",
                    "The local APK download port could not be opened."),
                error);
        }
    }

    internal Uri GetDownloadUri(IPAddress address)
    {
        if (!Addresses.Any(
                candidate => candidate.Address.Equals(address)))
        {
            throw new ArgumentOutOfRangeException(nameof(address));
        }

        return new UriBuilder(
            Uri.UriSchemeHttp,
            address.ToString(),
            DownloadPort,
            _downloadPath).Uri;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _cancellation.Cancel();
        _listener.Stop();
        _ = _acceptLoop.ContinueWith(
            task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
        _cancellation.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task AcceptLoopAsync()
    {
        CancellationToken cancellationToken = _cancellation.Token;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                using TcpClient client =
                    await _listener.AcceptTcpClientAsync(
                        cancellationToken);
                client.NoDelay = true;
                try
                {
                    await ServeClientAsync(
                        client,
                        cancellationToken);
                }
                catch (Exception error) when (
                    error is IOException
                        or SocketException
                        or OperationCanceledException)
                {
                }
            }
        }
        catch (Exception error) when (
            error is OperationCanceledException
                or ObjectDisposedException
                or SocketException)
        {
        }
    }

    private async Task ServeClientAsync(
        TcpClient client,
        CancellationToken cancellationToken)
    {
        await using NetworkStream stream = client.GetStream();
        string? requestLine = await ReadRequestLineAsync(
            stream,
            cancellationToken);
        if (requestLine == null)
        {
            return;
        }

        string[] parts = requestLine.Split(' ', 3);
        if (parts.Length != 3)
        {
            await WriteErrorAsync(
                stream,
                400,
                "Bad Request",
                cancellationToken);
            return;
        }

        bool headRequest = parts[0].Equals(
            "HEAD",
            StringComparison.Ordinal);
        bool getRequest = parts[0].Equals(
            "GET",
            StringComparison.Ordinal);
        if ((!getRequest && !headRequest)
            || !parts[1].Equals(
                _downloadPath,
                StringComparison.Ordinal))
        {
            await WriteErrorAsync(
                stream,
                404,
                "Not Found",
                cancellationToken);
            return;
        }

        var apk = new FileInfo(_apkPath);
        string header =
            "HTTP/1.1 200 OK\r\n"
            + "Content-Type: application/vnd.android.package-archive\r\n"
            + "Content-Disposition: attachment; "
            + "filename=\"ScreenBridge-Android.apk\"\r\n"
            + $"Content-Length: {apk.Length}\r\n"
            + "Cache-Control: no-store\r\n"
            + "X-Content-Type-Options: nosniff\r\n"
            + "Connection: close\r\n"
            + "\r\n";
        await stream.WriteAsync(
            Encoding.ASCII.GetBytes(header),
            cancellationToken);
        if (headRequest)
        {
            return;
        }

        await using var apkStream = new FileStream(
            _apkPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            65536,
            FileOptions.Asynchronous
                | FileOptions.SequentialScan);
        await apkStream.CopyToAsync(
            stream,
            65536,
            cancellationToken);
        await stream.FlushAsync(cancellationToken);
        DownloadCompleted?.Invoke();
    }

    private static async Task<string?> ReadRequestLineAsync(
        NetworkStream stream,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[MaximumRequestBytes];
        int length = 0;
        while (length < buffer.Length)
        {
            int read = await stream.ReadAsync(
                buffer.AsMemory(length),
                cancellationToken);
            if (read == 0)
            {
                return null;
            }

            length += read;
            int headerEnd = FindHeaderEnd(buffer, length);
            if (headerEnd < 0)
            {
                continue;
            }

            string request = Encoding.ASCII.GetString(
                buffer,
                0,
                headerEnd);
            int lineEnd = request.IndexOf(
                "\r\n",
                StringComparison.Ordinal);
            return lineEnd >= 0
                ? request[..lineEnd]
                : request;
        }

        return null;
    }

    private static int FindHeaderEnd(byte[] buffer, int length)
    {
        for (int index = 3; index < length; index++)
        {
            if (buffer[index - 3] == '\r'
                && buffer[index - 2] == '\n'
                && buffer[index - 1] == '\r'
                && buffer[index] == '\n')
            {
                return index + 1;
            }
        }

        return -1;
    }

    private static async Task WriteErrorAsync(
        NetworkStream stream,
        int status,
        string reason,
        CancellationToken cancellationToken)
    {
        byte[] body = Encoding.UTF8.GetBytes(reason);
        string header =
            $"HTTP/1.1 {status} {reason}\r\n"
            + "Content-Type: text/plain; charset=utf-8\r\n"
            + $"Content-Length: {body.Length}\r\n"
            + "Cache-Control: no-store\r\n"
            + "Connection: close\r\n"
            + "\r\n";
        await stream.WriteAsync(
            Encoding.ASCII.GetBytes(header),
            cancellationToken);
        await stream.WriteAsync(body, cancellationToken);
    }

    private static IReadOnlyList<NetworkAddressChoice>
        FindLocalAddresses()
    {
        var candidates =
            new List<(NetworkAddressChoice Choice, int Priority)>();
        foreach (NetworkInterface networkInterface in
                 NetworkInterface.GetAllNetworkInterfaces())
        {
            if (networkInterface.OperationalStatus
                    != OperationalStatus.Up
                || networkInterface.NetworkInterfaceType
                    is NetworkInterfaceType.Loopback
                        or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            IPInterfaceProperties properties =
                networkInterface.GetIPProperties();
            int priority = InterfacePriority(
                networkInterface,
                properties);
            foreach (UnicastIPAddressInformation unicast in
                     properties.UnicastAddresses)
            {
                IPAddress address = unicast.Address;
                if (address.AddressFamily
                        != AddressFamily.InterNetwork
                    || IPAddress.IsLoopback(address)
                    || IsLinkLocal(address))
                {
                    continue;
                }

                candidates.Add((
                    new NetworkAddressChoice(
                        address,
                        $"{networkInterface.Name} · {address}"),
                    priority));
            }
        }

        return candidates
            .OrderBy(candidate => candidate.Priority)
            .ThenBy(candidate => candidate.Choice.DisplayName)
            .GroupBy(candidate => candidate.Choice.Address)
            .Select(group => group.First().Choice)
            .ToArray();
    }

    private static int InterfacePriority(
        NetworkInterface networkInterface,
        IPInterfaceProperties properties)
    {
        int priority = properties.GatewayAddresses.Count > 0
            ? 0
            : 20;
        priority += networkInterface.NetworkInterfaceType switch
        {
            NetworkInterfaceType.Wireless80211 => 0,
            NetworkInterfaceType.Ethernet => 5,
            _ => 10,
        };
        string adapter = (
            networkInterface.Name
            + " "
            + networkInterface.Description).ToLowerInvariant();
        if (adapter.Contains("virtual", StringComparison.Ordinal)
            || adapter.Contains("hyper-v", StringComparison.Ordinal)
            || adapter.Contains("vmware", StringComparison.Ordinal)
            || adapter.Contains("bluetooth", StringComparison.Ordinal))
        {
            priority += 30;
        }

        return priority;
    }

    private static bool IsLinkLocal(IPAddress address)
    {
        byte[] bytes = address.GetAddressBytes();
        return bytes.Length == 4
            && bytes[0] == 169
            && bytes[1] == 254;
    }
}

internal sealed record NetworkAddressChoice(
    IPAddress Address,
    string DisplayName)
{
    public override string ToString()
    {
        return DisplayName;
    }
}
