using System.Globalization;

namespace Secondo.Windows.Adb;

public static class AdbBridgeEndpoint
{
    public const string PackageName = "com.secondo.client";
    public const string ActivityName =
        "com.secondo.client/.MainActivity";

    public static string SocketName(int userId)
    {
        if (userId < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(userId));
        }
        return "secondo_"
            + userId.ToString(CultureInfo.InvariantCulture);
    }
}
