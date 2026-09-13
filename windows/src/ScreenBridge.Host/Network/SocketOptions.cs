using System.Net.Sockets;

namespace ScreenBridge.Host.Network;

internal static class SocketOptions
{
    /// <summary>
    /// Tags outgoing packets with a DSCP class. Best effort: some stacks and
    /// virtual adapters reject the option, and streaming works without it.
    /// </summary>
    internal static void TrySetTrafficClass(Socket socket, int value)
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
}
