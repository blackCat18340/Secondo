using ScreenBridge.App;
using System.Text.Json;

if (args.FirstOrDefault() == "--check-startup") return StartupChecks.Run();
if (args.FirstOrDefault() == "--smoke-usb") return await DeviceSmoke.Run("127.0.0.1",args[2],true,int.Parse(args[1]));
if (args.FirstOrDefault() == "--smoke") return await DeviceSmoke.Run(args[1], args[2]);

var devices = args.Contains("--bonjour")
    ? await BonjourDeviceDiscovery.DiscoverAsync(TimeSpan.FromSeconds(3), CancellationToken.None)
    : await NetworkDeviceDiscovery.DiscoverAsync(TimeSpan.FromSeconds(3), CancellationToken.None);
Console.WriteLine(JsonSerializer.Serialize(devices.Select(d => new {
    d.DeviceName, d.Address, d.Platform, d.AppVersionCode, d.NativeWidth, d.NativeHeight, d.MaximumRefreshRate,
}), new JsonSerializerOptions { WriteIndented = true }));
return devices.Count == 0 ? 1 : 0;
