using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using ScreenBridge.Host.SmartHome;

namespace ScreenBridge.SpotifyCheck;

/// <summary>
/// What a Mi device on the LAN costs us per key press.
/// </summary>
internal static class XiaomiLanChecks
{
    private const int Port = 54321;

    /// <summary>
    /// A command used to begin with a handshake, so every press of a light
    /// key paid two round trips before the light heard anything. The clock
    /// that handshake reads is a second counter, so it carries forward.
    /// </summary>
    internal static async Task RunAsync(Action<string, bool> check)
    {
        using var device = new Socket(
            AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            device.Bind(new IPEndPoint(IPAddress.Loopback, Port));
        }
        catch (SocketException)
        {
            // Something else owns the port on this machine; the protocol is
            // unchanged either way, so say so rather than failing the gate.
            check("a Mi command reuses the device's clock instead of re-reading it (port busy, skipped)", true);
            return;
        }

        string token = new string('a', 32);
        byte[] key = Convert.FromHexString(token);
        int handshakes = 0;
        int commands = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        Task pretend = Task.Run(async () =>
        {
            byte[] buffer = new byte[4096];
            while (!stop.IsCancellationRequested)
            {
                SocketReceiveFromResult heard;
                try
                {
                    heard = await device.ReceiveFromAsync(
                        buffer, SocketFlags.None,
                        new IPEndPoint(IPAddress.Loopback, 0), stop.Token);
                }
                catch (Exception) { return; }

                bool hello = heard.ReceivedBytes == 32 && buffer[0] == 0x21 && buffer[3] == 0x20;
                if (hello)
                {
                    Interlocked.Increment(ref handshakes);
                    byte[] greeting = new byte[32];
                    greeting[0] = 0x21;
                    greeting[1] = 0x31;
                    greeting[3] = 0x20;
                    Write(greeting, 8, 0x0ABCDEF0);
                    Write(greeting, 12, 1000);
                    await device.SendToAsync(greeting, heard.RemoteEndPoint, stop.Token);
                    continue;
                }

                Interlocked.Increment(ref commands);
                byte[] body = MiioLocal.Encrypt(key, "{\"result\":[\"ok\"]}");
                await device.SendToAsync(
                    MiioLocal.Frame(key, 0x0ABCDEF0, 1000, body),
                    heard.RemoteEndPoint,
                    stop.Token);
            }
        }, stop.Token);

        string? first = await MiioLocal.CallAsync(
            "127.0.0.1", token, "get_prop", "[\"power\"]", CancellationToken.None);
        string? second = await MiioLocal.CallAsync(
            "127.0.0.1", token, "set_power", "[\"on\"]", CancellationToken.None);
        string? third = await MiioLocal.CallAsync(
            "127.0.0.1", token, "set_power", "[\"off\"]", CancellationToken.None);

        stop.Cancel();
        try { await pretend; } catch (OperationCanceledException) { }

        check("a Mi command reaches the device and is answered",
            first != null && second != null && third != null);
        check("three commands send three commands",
            Volatile.Read(ref commands) == 3);
        check("a Mi command reuses the device's clock instead of re-reading it",
            Volatile.Read(ref handshakes) == 1);
    }

    /// <summary>
    /// A bulb switched on at its socket comes back with its clock at zero,
    /// while we are still carrying the reading from before the power cut
    /// forward. A stamp from the future is dropped in silence, so the bulb
    /// looks like it is ignoring the key.
    /// </summary>
    internal static async Task RunRebootAsync(Action<string, bool> check)
    {
        // A different loopback address than the first fake, so neither test
        // inherits the other's remembered clock.
        var address = IPAddress.Parse("127.0.0.2");
        using var device = new Socket(
            AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            device.Bind(new IPEndPoint(address, Port));
        }
        catch (SocketException)
        {
            check("a Mi device answers again after its socket is switched on (port busy, skipped)", true);
            return;
        }

        string token = new string('b', 32);
        byte[] key = Convert.FromHexString(token);
        // The device was up for an hour, then lost power and came back.
        uint clock = 3600;
        bool rebooted = false;
        int handshakes = 0;
        int accepted = 0;
        int dropped = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        Task pretend = Task.Run(async () =>
        {
            byte[] buffer = new byte[4096];
            while (!stop.IsCancellationRequested)
            {
                SocketReceiveFromResult heard;
                try
                {
                    heard = await device.ReceiveFromAsync(
                        buffer, SocketFlags.None,
                        new IPEndPoint(address, 0), stop.Token);
                }
                catch (Exception) { return; }

                uint now = rebooted ? 3 : clock;
                if (heard.ReceivedBytes == 32 && buffer[0] == 0x21 && buffer[3] == 0x20)
                {
                    Interlocked.Increment(ref handshakes);
                    byte[] greeting = new byte[32];
                    greeting[0] = 0x21;
                    greeting[1] = 0x31;
                    greeting[3] = 0x20;
                    Write(greeting, 8, 0x0ABCDEF0);
                    Write(greeting, 12, now);
                    await device.SendToAsync(greeting, heard.RemoteEndPoint, stop.Token);
                    continue;
                }

                // A real device drops, without a word, anything stamped
                // ahead of its own clock.
                uint stamp = ReadStamp(buffer);
                if (stamp > now + 1)
                {
                    Interlocked.Increment(ref dropped);
                    continue;
                }
                Interlocked.Increment(ref accepted);
                byte[] body = MiioLocal.Encrypt(key, "{\"result\":[\"ok\"]}");
                await device.SendToAsync(
                    MiioLocal.Frame(key, 0x0ABCDEF0, now, body),
                    heard.RemoteEndPoint,
                    stop.Token);
            }
        }, stop.Token);

        string? before = await MiioLocal.CallAsync(
            "127.0.0.2", token, "set_power", "[\"on\"]", CancellationToken.None);
        check("a Mi command works before the power is cut", before != null);

        // The socket is switched off and on: same address, clock restarted.
        rebooted = true;
        string? after = await MiioLocal.CallAsync(
            "127.0.0.2", token, "set_power", "[\"on\"]", CancellationToken.None);
        string? next = await MiioLocal.CallAsync(
            "127.0.0.2", token, "set_power", "[\"off\"]", CancellationToken.None);

        stop.Cancel();
        try { await pretend; } catch (OperationCanceledException) { }

        check("the first command after the bulb restarts still reaches it", after != null);
        check("the one after that reaches it too", next != null);
        check("the stamp carried over the power cut is rejected by the device",
            Volatile.Read(ref dropped) >= 1);
        check("the client re-reads the clock rather than repeating a rejected stamp",
            Volatile.Read(ref handshakes) >= 2 && Volatile.Read(ref accepted) >= 3);
    }

    private static uint ReadStamp(byte[] packet) =>
        ((uint)packet[12] << 24) | ((uint)packet[13] << 16)
            | ((uint)packet[14] << 8) | packet[15];

    private static void Write(byte[] target, int at, uint value)
    {
        target[at] = (byte)(value >> 24);
        target[at + 1] = (byte)(value >> 16);
        target[at + 2] = (byte)(value >> 8);
        target[at + 3] = (byte)value;
    }
}
