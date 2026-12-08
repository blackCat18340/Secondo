using System.Net.Sockets;

namespace Secondo.Host.Network;

internal static class SocketOptions
{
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
