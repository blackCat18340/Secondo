using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;

namespace ScreenBridge.Host.SmartHome;

internal static class XiaomiCloud
{
    internal sealed record CloudDevice(string DeviceId, string Name, string Model,
        string Token, string Address, bool Online, string Region = "cn");

    internal static string? LastError { get; private set; }

    internal static async Task<List<CloudDevice>> DevicesAsync(
        XiaomiAccount account, CancellationToken cancellationToken)
    {
        using var client = new XiaomiCloudClient(account);
        using var limit = new SemaphoreSlim(3);
        string[] regions = account.Region == "auto" ? XiaomiCloudClient.Regions : [account.Region];
        var results = await Task.WhenAll(regions.Select(async region =>
        {
            await limit.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return (Devices: await RegionDevicesAsync(client, account, region, cancellationToken)
                    .ConfigureAwait(false), Error: (Exception?)null);
            }
            catch (Exception error) when (error is not OperationCanceledException
                || !cancellationToken.IsCancellationRequested)
            {
                return (Devices: new List<CloudDevice>(), Error: error);
            }
            finally { limit.Release(); }
        })).ConfigureAwait(false);
        if (results.All(result => result.Error != null))
            throw results.Select(result => result.Error).OfType<XiaomiSignInRequiredException>()
                .FirstOrDefault() ?? results[0].Error!;
        return [.. results.SelectMany(result => result.Devices)
            .GroupBy(device => device.DeviceId, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(device => device.Online).First())];
    }

    private static async Task<List<CloudDevice>> RegionDevicesAsync(
        XiaomiCloudClient client, XiaomiAccount account, string region, CancellationToken cancellationToken)
    {
        var homes = new HashSet<(string Id, string Owner)>();
        JsonElement own = await client.CallAsync(region, "/v2/homeroom/gethome",
            new { fg = true, fetch_share = true, fetch_share_dev = true, limit = 300, app_ver = 7 },
            cancellationToken).ConfigureAwait(false);
        if (own.TryGetProperty("result", out JsonElement result)
            && result.TryGetProperty("homelist", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
            foreach (JsonElement home in list.EnumerateArray())
                homes.Add((XiaomiCloudClient.Text(home, "id"), account.UserId));
        JsonElement counts = await client.CallAsync(region, "/v2/user/get_device_cnt",
            new { fetch_own = true, fetch_share = true }, cancellationToken).ConfigureAwait(false);
        if (counts.TryGetProperty("result", out result)
            && result.TryGetProperty("share", out JsonElement share)
            && share.TryGetProperty("share_family", out list) && list.ValueKind == JsonValueKind.Array)
            foreach (JsonElement home in list.EnumerateArray())
                homes.Add((XiaomiCloudClient.Text(home, "home_id"), XiaomiCloudClient.Text(home, "home_owner")));
        var devices = new List<CloudDevice>();
        foreach ((string id, string owner) in homes)
        {
            if (!long.TryParse(id, out long homeId) || !long.TryParse(owner, out long ownerId)) continue;
            string cursor = "";
            for (int page = 0; page < 100; page++)
            {
                var request = new Dictionary<string, object>
                {
                    ["home_id"] = homeId, ["home_owner"] = ownerId, ["limit"] = 200,
                    ["get_split_device"] = true, ["support_smart_home"] = true,
                };
                if (cursor.Length > 0) request["start_did"] = cursor;
                JsonElement response = await client.CallAsync(region, "/v2/home/home_device_list",
                    request, cancellationToken).ConfigureAwait(false);
                devices.AddRange(ParseDevices(response, region));
                if (!response.TryGetProperty("result", out result)
                    || !result.TryGetProperty("has_more", out JsonElement more)
                    || more.ValueKind != JsonValueKind.True) break;
                string next = XiaomiCloudClient.Text(result, "max_did");
                if (next.Length == 0 || next == cursor)
                    throw new InvalidOperationException("Xiaomi returned an incomplete device list.");
                cursor = next;
            }
        }
        return devices;
    }

    internal static List<CloudDevice> ParseDevices(JsonElement response, string region)
    {
        var devices = new List<CloudDevice>();
        if (!response.TryGetProperty("result", out JsonElement result)
            || !result.TryGetProperty("device_info", out JsonElement list)
            || list.ValueKind != JsonValueKind.Array) return devices;
        foreach (JsonElement device in list.EnumerateArray())
        {
            string did = XiaomiCloudClient.Text(device, "did");
            if (did.Length == 0) continue;
            string token = XiaomiCloudClient.Text(device, "token");
            if (token.Length != 32 || !token.All(Uri.IsHexDigit)) token = "";
            string address = XiaomiCloudClient.Text(device, "localip");
            if (!IPAddress.TryParse(address, out IPAddress? ip) || ip.Equals(IPAddress.Any)) address = "";
            string name = XiaomiCloudClient.Text(device, "name");
            string online = XiaomiCloudClient.Text(device, "isOnline");
            devices.Add(new CloudDevice(did, name.Length > 0 ? name : did,
                XiaomiCloudClient.Text(device, "model"), token, address,
                online.Equals("true", StringComparison.OrdinalIgnoreCase) || online == "1", region));
        }
        return devices;
    }

    internal static void Remember(IReadOnlyList<CloudDevice> devices, XiaomiAccount? account = null)
    {
        SmartHomeSettings settings = SmartHomeStore.Load();
        if (account != null)
        {
            settings.XiaomiAccount = account;
            settings.MiioTokens.Clear();
            settings.MiioNames.Clear();
            settings.MiioModels.Clear();
        }
        settings.XiaomiDevices = [.. devices];
        foreach (CloudDevice device in devices)
            foreach (string alias in Aliases(device.DeviceId))
            {
                if (device.Token.Length > 0) settings.MiioTokens[alias] = device.Token;
                settings.MiioNames[alias] = device.Name;
                if (device.Model.Length > 0) settings.MiioModels[alias] = device.Model;
            }
        SmartHomeStore.Save(settings);
    }

    internal static async Task<List<SmartHomeDevice>> DiscoverAsync(CancellationToken cancellationToken)
    {
        SmartHomeSettings settings = SmartHomeStore.Settings;
        if (settings.XiaomiAccount is not { IsLinked: true } account) return [];
        IReadOnlyList<CloudDevice> devices;
        try
        {
            devices = await DevicesAsync(account, cancellationToken).ConfigureAwait(false);
            Remember(devices);
            LastError = null;
        }
        catch (Exception error) when (error is not OperationCanceledException
            || !cancellationToken.IsCancellationRequested)
        {
            LastError = error is XiaomiSignInRequiredException ? error.Message : SmartHomeText.Pick(
                "無法同步小米裝置，顯示上次的清單。", "Could not sync Xiaomi devices. Showing the last device list.");
            devices = settings.XiaomiDevices;
        }
        var found = new List<SmartHomeDevice>();
        foreach (CloudDevice device in devices)
        {
            IReadOnlyList<SmartHomeCapability> capabilities =
                await MiotSpec.ForModelAsync(device.Model, cancellationToken).ConfigureAwait(false);
            if (capabilities.Count == 0) capabilities = SmartHomeCapabilities.LegacyMiio(device.Model);
            found.Add(new SmartHomeDevice("miio:" + LocalId(device.DeviceId), "Xiaomi",
                device.Name, device.Model, device.Address, capabilities,
                capabilities.Count > 0 ? SmartHomeReadiness.Ready : SmartHomeReadiness.Identified,
                capabilities.Count > 0 ? (device.Online ? null : SmartHomeText.Pick("離線", "Offline"))
                    : SmartHomeText.Pick("此型號尚無可用的控制規格", "No supported controls for this model"))
            {
                XiaomiDeviceId = device.DeviceId, XiaomiRegion = device.Region,
                Offline = capabilities.Count > 0 && !device.Online,
            });
        }
        return found;
    }

    internal static string LocalId(string deviceId) =>
        uint.TryParse(deviceId, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint numeric)
            ? numeric.ToString("x8", CultureInfo.InvariantCulture) : deviceId;

    internal static async Task<string?> InvokeAsync(SmartHomeDevice device, string method,
        string arguments, CancellationToken cancellationToken)
    {
        if (SmartHomeStore.Settings.XiaomiAccount is not { IsLinked: true } account
            || device.XiaomiDeviceId is not { Length: > 0 } did
            || device.XiaomiRegion is not { Length: > 0 } region) return null;
        using var client = new XiaomiCloudClient(account);
        using JsonDocument parsed = JsonDocument.Parse(arguments);
        string? path = method switch
        {
            "get_properties" => "/miotspec/prop/get",
            "set_properties" => "/miotspec/prop/set",
            "action" => "/miotspec/action",
            _ => null,
        };
        object payload = path != null ? new { @params = parsed.RootElement }
            : new { method, @params = parsed.RootElement };
        JsonElement response = await client.CallAsync(region,
            path ?? "/home/rpc/" + Uri.EscapeDataString(did), payload, cancellationToken).ConfigureAwait(false);
        return response.GetRawText();
    }

    internal static IReadOnlyList<string> Aliases(string deviceId)
    {
        var aliases = new List<string> { deviceId };
        string local = LocalId(deviceId);
        if (!local.Equals(deviceId, StringComparison.OrdinalIgnoreCase)) aliases.Add(local);
        else if (!uint.TryParse(deviceId, out _) && uint.TryParse(deviceId,
            NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hex))
            aliases.Add(hex.ToString(CultureInfo.InvariantCulture));
        return aliases;
    }
}
