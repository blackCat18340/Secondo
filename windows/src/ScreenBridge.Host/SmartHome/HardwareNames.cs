using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Threading;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// Put a name and a maker on the addresses no protocol claimed.
/// </summary>
/// <remarks>
/// A scan that ends at "192.168.31.218, unknown" leaves the owner to work out
/// what that is. Two free lookups usually answer it: the first three bytes of a
/// MAC name the manufacturer, and many devices publish a host name that says
/// exactly what they are — the SwitchBot hub on the author's network calls
/// itself SwitchBot-HubMini-ED1F72 and needed no protocol at all to identify.
/// </remarks>
internal static class HardwareNames
{
    /// <summary>
    /// Prefixes worth naming, limited to makers that appear in a smart home.
    /// </summary>
    /// <remarks>
    /// This is deliberately not the full IEEE registry, which is megabytes.
    /// Anything unlisted is reported by its raw prefix rather than guessed at.
    /// </remarks>
    private static readonly Dictionary<string, string> Vendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["90-9A-4A"] = "TP-Link",
        ["50-C7-BF"] = "TP-Link",
        ["B0-BE-76"] = "TP-Link",
        ["1C-3B-F3"] = "TP-Link",
        ["3C-84-6A"] = "TP-Link",
        ["14-C1-4E"] = "Google",
        ["18-B4-30"] = "Google Nest",
        ["F4-F5-D8"] = "Google",
        ["1C-F2-9A"] = "Google",
        ["5C-02-14"] = "Xiaomi",
        ["EC-4D-3E"] = "Xiaomi",
        ["34-CE-00"] = "Xiaomi",
        ["64-90-C1"] = "Xiaomi",
        ["78-11-DC"] = "Xiaomi",
        ["7C-49-EB"] = "Xiaomi",
        ["04-CF-8C"] = "Xiaomi",
        ["50-EC-50"] = "Xiaomi",
        ["8C-DE-52"] = "Xiaomi",
        ["F0-B4-29"] = "Xiaomi",
        ["F4-CF-A2"] = "Espressif",
        ["24-E1-24"] = "SwitchBot",
        ["C0-49-EF"] = "Espressif",
        ["E8-DB-84"] = "Espressif",
        ["2C-F4-32"] = "Espressif",
        ["3C-61-05"] = "Espressif",
        ["A4-CF-12"] = "Espressif",
        ["B4-E6-2D"] = "Espressif",
        ["98-F4-AB"] = "Espressif",
        ["38-7A-CC"] = "Tuya",
        ["D8-F1-5B"] = "Espressif",
        ["00-17-88"] = "Philips Hue",
        ["EC-B5-FA"] = "Philips Hue",
        ["00-0E-58"] = "Sonos",
        ["48-A6-B8"] = "Sonos",
        ["B8-27-EB"] = "Raspberry Pi",
        ["DC-A6-32"] = "Raspberry Pi",
        ["D0-73-D5"] = "LIFX",
        ["68-3E-34"] = "Nanoleaf",
        ["E8-68-E7"] = "Shelly",
        ["44-17-93"] = "Shelly",
    };

    internal static string VendorFor(string mac)
    {
        if (mac.Length < 8)
        {
            return string.Empty;
        }
        string prefix = mac[..8].ToUpperInvariant();
        return Vendors.TryGetValue(prefix, out string? vendor) ? vendor : string.Empty;
    }

    /// <summary>
    /// The brands that name themselves in their host name.
    /// </summary>
    /// <remarks>
    /// This beats the MAC prefix when the two disagree. A SwitchBot hub carries
    /// an Espressif prefix because that is the chip inside it, so the prefix
    /// alone files it under the wrong maker while its own host name says
    /// SwitchBot-HubMini plainly.
    /// </remarks>
    private static readonly string[] BrandWords =
    [
        "SwitchBot", "Nest", "Chromecast", "Sonos", "Shelly", "Tasmota",
        "Yeelight", "LIFX", "Nanoleaf", "Tapo", "Kasa", "WLED", "ESPHome",
        "Govee", "Wiz", "Hue",
    ];

    internal static string BrandFromName(string hostName)
    {
        foreach (string word in BrandWords)
        {
            if (hostName.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                return word;
            }
        }
        return string.Empty;
    }

    /// <summary>
    /// Ask the network what an address calls itself.
    /// </summary>
    /// <remarks>
    /// Reverse DNS and the router's own hostname table cover most consumer
    /// hardware. Each lookup is given a short leash because an address with no
    /// name simply never answers.
    /// </remarks>
    internal static async Task<Dictionary<string, string>> ResolveAsync(
        IEnumerable<string> addresses,
        CancellationToken cancellationToken)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pending = new List<Task<(string Address, string Name)>>();
        foreach (string address in addresses)
        {
            pending.Add(OneAsync(address, cancellationToken));
        }
        foreach ((string address, string name) in await Task.WhenAll(pending)
            .ConfigureAwait(false))
        {
            if (name.Length > 0)
            {
                names[address] = name;
            }
        }
        return names;

        static async Task<(string, string)> OneAsync(
            string address,
            CancellationToken cancellationToken)
        {
            try
            {
                IPHostEntry entry = await Dns.GetHostEntryAsync(address, cancellationToken)
                    .WaitAsync(TimeSpan.FromSeconds(3), cancellationToken)
                    .ConfigureAwait(false);
                string name = entry.HostName;

                // A resolver that simply echoes the address has told us nothing.
                if (name.Equals(address, StringComparison.OrdinalIgnoreCase))
                {
                    return (address, string.Empty);
                }
                int dot = name.IndexOf('.');
                return (address, dot > 0 ? name[..dot] : name);
            }
            catch (Exception error) when (error is SocketException
                or TimeoutException or OperationCanceledException
                or ArgumentException)
            {
                return (address, string.Empty);
            }
        }
    }
}
