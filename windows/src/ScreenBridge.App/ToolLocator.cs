
namespace ScreenBridge.App;

internal static class ToolLocator
{
    internal static string ApplicationRoot => AppContext.BaseDirectory;

    internal static string FindHost()
    {
        return RequiredFile(
            Path.Combine("host", "ScreenBridge.Host.exe"));
    }

    internal static string FindCapture()
    {
        return RequiredFile(
            Path.Combine("host", "ScreenBridge.Capture.exe"));
    }

    internal static string FindDisplayAgent()
    {
        return RequiredFile(
            Path.Combine(
                "display-agent",
                "ScreenBridge.DisplayAgent.exe"));
    }

    internal static string FindAdb()
    {
        return RequiredFile(Path.Combine("tools", "adb", "adb.exe"));
    }

    internal static string FindAndroidApk()
    {
        string packaged = Path.GetFullPath(
            Path.Combine(
                ApplicationRoot,
                "..",
                "android",
                "ScreenBridge-Android.apk"));
        if (File.Exists(packaged))
        {
            return packaged;
        }
        throw new FileNotFoundException(
            "ScreenBridge 安裝不完整，缺少 Android APK："
                + "android\\ScreenBridge-Android.apk",
            packaged);
    }

    private static string RequiredFile(string relativePath)
    {
        string path = Path.Combine(ApplicationRoot, relativePath);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"ScreenBridge 安裝不完整，缺少：{relativePath}",
                path);
        }
        return path;
    }
}
