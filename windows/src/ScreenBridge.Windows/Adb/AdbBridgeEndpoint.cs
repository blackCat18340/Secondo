using System.Globalization;

namespace ScreenBridge.Windows.Adb;

public static class AdbBridgeEndpoint
{
    public const string PackageName = "com.screenbridge.client";
    public const string ActivityName =
        "com.screenbridge.client/.MainActivity";

    public static string SocketName(int userId)
    {
        if (userId < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(userId));
        }
        return "screenbridge_"
            + userId.ToString(CultureInfo.InvariantCulture);
    }
}
