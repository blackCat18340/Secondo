using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// Run the real scan against the real network and print what came back.
/// </summary>
/// <remarks>
/// A discovery layer can only be checked against hardware. The parser self
/// checks below run without a network and fail loudly if the wire formats are
/// decoded wrongly, which is the part that silently produced an empty list
/// before.
/// </remarks>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Checks();
        ColorControlChecks.Run();
        await XiaomiChecks.RunAsync();
        await PresenceChecks.RunAsync();

        if (args.Contains("--checks-only"))
        {
            Console.WriteLine("解析自我檢查全部通過");
            return 0;
        }

        if (args.Contains("--mdns"))
        {
            using var only = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            SmartHomeLan context = SmartHomeLan.Current();
            Console.WriteLine("介面: " + string.Join(", ", context.Locals));
            List<SmartHomeDevice> viaMdns = await MdnsScan
                .DiscoverAsync(context, only.Token)
                .ConfigureAwait(false);
            Console.WriteLine("mDNS 找到 " + viaMdns.Count);
            foreach (SmartHomeDevice device in viaMdns)
            {
                Console.WriteLine("  " + device.Name + "  |  " + device.Describe());
            }
            return 0;
        }

        if (Array.IndexOf(args, "--toggle") is int flag && flag >= 0
            && args.Length > flag + 1)
        {
            return await ToggleAsync(args[flag + 1]).ConfigureAwait(false);
        }

        if (args.Contains("--relocate"))
        {
            return await RelocateAsync().ConfigureAwait(false);
        }

        if (args.Contains("--read-time"))
        {
            // Read-only: how long reading each saved miIO bulb takes, and
            // whether the LAN or the cloud answered. Nothing is switched.
            foreach (SmartHomeDevice bulb in SmartHome.Known
                .Where(device => device.Id.StartsWith("miio:", StringComparison.Ordinal) && device.Address.Length > 0))
            {
                for (int round = 1; round <= 3; round++)
                {
                    using var readWindow = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    var readClock = Stopwatch.StartNew();
                    SmartHomeDevice read = await SmartHomeCommands.RefreshMiioAsync(bulb, readWindow.Token).ConfigureAwait(false);
                    Console.WriteLine("{0}  {1}  #{2}  {3,6:0} ms  {4}{5}", bulb.Name, bulb.Address, round,
                        readClock.Elapsed.TotalMilliseconds, read.Offline ? "沒有回應" : read.XiaomiLocalAvailable ? "區網" : "雲端",
                        YeelightMiio.Supports(bulb) ? "（Yeelight 原生）" : "");
                }
            }
            return 0;
        }

        if (Array.IndexOf(args, "--time") is int timed && timed >= 0
            && args.Length > timed + 2)
        {
            return await TimeAsync(
                args[timed + 1],
                args[timed + 2],
                args.Length > timed + 3 ? args[timed + 3] : string.Empty)
                .ConfigureAwait(false);
        }

        Console.WriteLine("掃描中（Tuya 需要聽一輪廣播，約 15 秒）…");
        if (args.Contains("--lamp-listen"))
        {
            using var listenWindow = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await LampWakeProbe.ListenAsync("床頭燈泡", listenWindow.Token).ConfigureAwait(false);
            return 0;
        }
        if (args.Contains("--lamp-poke"))
        {
            using var pokeWindow = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await LampWakeProbe.PokeAsync("床頭燈泡", pokeWindow.Token).ConfigureAwait(false);
            return 0;
        }
        if (args.Contains("--lamp-wake"))
        {
            using var probeWindow = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            await LampWakeProbe.RunAsync("插座", "床頭燈泡", probeWindow.Token).ConfigureAwait(false);
            return 0;
        }
        bool controls = args.Contains("--controls");
        var clock = Stopwatch.StartNew();
        using var window = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        IReadOnlyList<SmartHomeDevice> devices = await SmartHome
            .ScanAsync(window.Token)
            .ConfigureAwait(false);
        clock.Stop();

        Console.WriteLine();
        Console.WriteLine(
            "找到 {0} 個項目，耗時 {1:0.0} 秒",
            devices.Count,
            clock.Elapsed.TotalSeconds);

        foreach (IGrouping<SmartHomeReadiness, SmartHomeDevice> group in devices
            .GroupBy(device => device.Readiness)
            .OrderBy(group => group.Key))
        {
            Console.WriteLine();
            Console.WriteLine("== " + Heading(group.Key) + " ==");
            foreach (SmartHomeDevice device in group)
            {
                Console.WriteLine(
                    "  {0,-26} {1}",
                    Trim(device.Name, 26),
                    device.Describe());
                Console.WriteLine("  {0,-26} {1}", string.Empty, device.Id);
                if (!controls)
                {
                    continue;
                }

                // What a key bound to this device could actually be set to.
                // The scan said which devices exist; this says what each one
                // gives you to press, which is the thing that silently comes
                // back empty when a spec is missing.
                if (device.Capabilities.Count == 0)
                {
                    Console.WriteLine("  {0,-26} {1}", string.Empty, "(\u6c92\u6709\u63a7\u5236\u9805)");
                    continue;
                }
                foreach (SmartHomeCapability capability in device.Capabilities)
                {
                    Console.WriteLine(
                        "  {0,-26} - {1} [{2}]{3}{4}",
                        string.Empty,
                        capability.Describe(),
                        capability.Control,
                        capability.Control == SmartHomeControl.Choice
                            ? " " + string.Join(
                                "/",
                                capability.Options.Select(option => option.Label))
                            : capability.Control == SmartHomeControl.Level
                                ? " " + capability.Minimum + "\u2013" + capability.Maximum
                                : string.Empty,
                        capability.Value is { Length: > 0 } reading
                            ? " = " + reading
                            : string.Empty);
                }
            }
        }
        return 0;
    }

    /// <summary>
    /// Switch one device on and back off through the real deck action path.
    /// </summary>
    /// <remarks>
    /// This drives Protocol's action object through SmartHome.ExecuteAsync, the
    /// same call a key press makes, rather than a shortcut — a control path that
    /// is only ever tested by a bespoke script is not the path that ships.
    /// </remarks>
    /// <summary>
    /// Read every saved Kasa outlet once, as the background reader does, and
    /// say whether an address the router changed was found again by that one
    /// read, before any key is pressed. Read-only.
    /// </summary>
    private static async Task<int> RelocateAsync()
    {
        string[] ids = [.. SmartHome.Known
            .Where(device => device.Id.StartsWith("kasa:", StringComparison.Ordinal)
                || device.Id.StartsWith("miio:", StringComparison.Ordinal))
            .Select(device => device.Id)];
        var before = ids.ToDictionary(id => id, id => SmartHome.Find(id)!.Address);
        using var window = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await SmartHome.RefreshKnownAsync(window.Token).ConfigureAwait(false);
        foreach (string id in ids)
        {
            SmartHomeDevice device = SmartHome.Find(id)!;
            Console.WriteLine("{0}  {1} -> {2}  {3}{4}", device.Name, before[id], device.Address,
                device.Offline ? "離線" : "在線",
                id.StartsWith("miio:", StringComparison.Ordinal)
                    ? device.XiaomiLocalAvailable ? "，區網直連" : "，只走雲端" : "");
        }
        return ids.Where(id => id.StartsWith("kasa:", StringComparison.Ordinal))
            .All(id => SmartHome.Find(id)!.Offline is false) ? 0 : 1;
    }

    private static async Task<int> ToggleAsync(string id)
    {
        using var window = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        if (SmartHome.Find(id) == null)
        {
            Console.WriteLine("快取裡沒有這個裝置，先掃描…");
            _ = await SmartHome.ScanAsync(window.Token).ConfigureAwait(false);
        }
        SmartHomeDevice? device = SmartHome.Find(id);
        if (device == null)
        {
            Console.WriteLine("找不到 " + id);
            return 1;
        }
        Console.WriteLine("目標: " + device.Name + "  現在=" + Show(device.IsOn));

        bool wasOn = device.IsOn ?? false;
        foreach (string verb in (string[])[wasOn ? "off" : "on", wasOn ? "on" : "off"])
        {
            var action = new ScreenBridge.Protocol.VirtualDeckAction
            {
                Type = "smarthome",
                Value = verb,
            };
            action.Settings["device"] = id;

            ScreenBridge.Protocol.VirtualDeckState? state = await SmartHome
                .ExecuteAsync(action, null, window.Token)
                .ConfigureAwait(false);
            Console.WriteLine(
                "  {0,-4} -> enabled={1} active={2} title={3}",
                verb,
                state?.Enabled,
                state?.Active,
                state?.Title);

            if (state?.Enabled != true)
            {
                Console.WriteLine("  失敗");
                return 1;
            }
            bool expected = verb == "on";
            if (state.Active != expected)
            {
                Console.WriteLine(
                    "  狀態回讀不符：預期 " + Show(expected)
                        + "，讀到 " + Show(state.Active));
                return 1;
            }
            await Task.Delay(TimeSpan.FromSeconds(2), window.Token)
                .ConfigureAwait(false);
        }
        Console.WriteLine("開關各一次都成立，且已回到原狀 " + Show(wasOn));
        return 0;
    }

    private static string Show(bool? value) =>
        value == null ? "未知" : value.Value ? "開" : "關";

    private static string Heading(SmartHomeReadiness readiness) => readiness switch
    {
        SmartHomeReadiness.Ready => "可直接控制",
        SmartHomeReadiness.NeedsCredential => "找到了，缺憑證",
        _ => "只認得出來",
    };

    private static string Trim(string value, int width) =>
        value.Length <= width ? value : value[..(width - 1)] + "…";

    /// <summary>
    /// The wire formats, checked without touching the network.
    /// </summary>
    private static void Checks()
    {
        // Kasa's obfuscation has to round-trip, or a strip silently ignores
        // everything sent to it.
        const string sample = "{\"system\":{\"get_sysinfo\":{}}}";
        string back = KasaProtocol.Clarify(KasaProtocol.Obfuscate(sample));
        Debug.Assert(back == sample, "Kasa XOR did not round-trip");
        if (back != sample)
        {
            throw new InvalidOperationException("Kasa XOR did not round-trip");
        }

        // A multi-outlet strip is one device per named outlet, each with its own
        // state. Getting this wrong was the difference between "落地燈" and
        // "outlet two of a power strip".
        // The child ids here are the abbreviated form a UDP sysinfo returns,
        // which is what discovery actually receives.
        const string strip = """
            {"system":{"get_sysinfo":{"alias":"TP-LINK_Power Strip_F52A",
            "model":"KP303(US)","mac":"90:9A:4A:1B:F5:2A",
            "deviceId":"8006CB0EA21CC788504AF8CC9157FBD51DF071F9","children":[
            {"id":"00","alias":"落地燈","state":0},
            {"id":"01","alias":"插上 2","state":1}]}}}
            """;
        List<SmartHomeDevice> outlets = KasaProtocol.Parse("192.168.31.148", strip);
        Expect(outlets.Count == 2, "a three-child strip must yield one device per outlet");
        Expect(outlets[0].Name == "落地燈", "the outlet's own name must survive");
        Expect(outlets[0].IsOn == false, "outlet state must be read");
        Expect(outlets[1].IsOn == true, "the second outlet has its own state");
        Expect(
            outlets[0].Id != outlets[1].Id,
            "two outlets on one strip need distinct ids");
        Expect(
            outlets[0].Id.Contains("90-9A-4A", StringComparison.Ordinal),
            "the id keys on the MAC, not the address DHCP can move");

        // A short child id from a UDP reply has to be expanded, or the command
        // that follows is accepted and then ignored by the strip.
        Expect(
            outlets[0].Id.EndsWith(
                "8006CB0EA21CC788504AF8CC9157FBD51DF071F900",
                StringComparison.Ordinal),
            "an abbreviated child id must be restored from deviceId");
        Expect(
            KasaProtocol.FullChildId("8006AA01", string.Empty) == "8006AA01",
            "an already complete child id must be left alone");

        // A single plug has no children and keeps its power in relay_state.
        const string plug = """
            {"system":{"get_sysinfo":{"alias":"檯燈","model":"HS100(US)",
            "mac":"90:9A:4A:00:00:01","relay_state":1}}}
            """;
        List<SmartHomeDevice> single = KasaProtocol.Parse("192.168.31.20", plug);
        Expect(single.Count == 1, "a plug is one device");
        Expect(single[0].IsOn == true, "relay_state must be read");

        // A bulb that is off parks its brightness under dft_on_state, so reading
        // light_state alone reports zero and the dial jumps when switched on.
        const string bulb = """
            {"system":{"get_sysinfo":{"alias":"床頭燈","model":"KL130(US)",
            "mac":"90:9A:4A:00:00:02","light_state":{"on_off":0,
            "dft_on_state":{"brightness":42,"color_temp":2700}}}}}
            """;
        List<SmartHomeDevice> lamp = KasaProtocol.Parse("192.168.31.21", bulb);
        Expect(lamp[0].IsOn == false, "a bulb reports power from light_state");
        Expect(
            lamp[0].Brightness == 42,
            "a bulb that is off still remembers its brightness");
        Expect(
            lamp[0].Has(SmartHomeCapabilities.BrightnessId),
            "a bulb must advertise that it dims");

        // A strip command has to be wrapped for one child, or it switches every
        // outlet at once.
        string wrapped = KasaProtocol.SetRelay("800600", true);
        Expect(
            wrapped.Contains("child_ids", StringComparison.Ordinal)
                && wrapped.Contains("800600", StringComparison.Ordinal),
            "an outlet command must name its child");
        Expect(
            !KasaProtocol.SetRelay(null, true)
                .Contains("child_ids", StringComparison.Ordinal),
            "a single plug takes no child wrapper");

        // The LIFX header is fixed width and the type sits at a fixed offset; a
        // byte out of place makes every bulb ignore the packet.
        byte[] frame = BulbProtocols.LifxFrame(101);
        Expect(frame.Length == 36, "a LIFX header is 36 bytes");
        Expect(frame[0] == 36 && frame[1] == 0, "the size field is little endian");
        Expect(frame[32] == 101 && frame[33] == 0, "the type sits at offset 32");
        Expect(
            BulbProtocols.LifxFrame(21, new byte[6]).Length == 42,
            "a payload extends the frame");

        // WiZ refuses a dimming value under 10 and simply stays where it was.
        Expect(
            BulbProtocols.WizCommand(true, 3).Contains("\"dimming\":10", StringComparison.Ordinal),
            "WiZ dimming must be clamped to what the firmware accepts");

        MiioChecks();
        CapabilityChecks();
        LanguageChecks();
        MiotLanguageChecks();
        Console.WriteLine("解析自我檢查通過（Kasa、LIFX、WiZ、miIO、能力涵蓋）");
    }

    /// <summary>
    /// The miIO packet format, which fails silently when it is wrong.
    /// </summary>
    /// <remarks>
    /// A device given a malformed or mis-signed packet does not complain; it
    /// simply never answers, which looks exactly like a device that is switched
    /// off or on another subnet. These checks pin the parts that have no other
    /// feedback: the header layout and the checksum that stands in for a
    /// signature.
    /// </remarks>
    private static void MiioChecks()
    {
        byte[] token = Convert.FromHexString("00112233445566778899AABBCCDDEEFF");

        // Encryption has to round-trip under the key derived from the token, or
        // the device discards the body without a word.
        const string payload = "{\"id\":1,\"method\":\"set_power\",\"params\":[\"on\"]}";
        byte[] cipher = MiioLocal.Encrypt(token, payload);
        Expect(
            MiioLocal.Decrypt(token, cipher) == payload,
            "miIO encryption must round-trip under the token-derived key");
        Expect(
            cipher.Length % 16 == 0 && cipher.Length > 0,
            "the body is AES-CBC and must be a whole number of blocks");

        // A different token must not decrypt it, which is the only thing
        // stopping anyone on the network from driving the device.
        byte[] wrong = Convert.FromHexString("FFEEDDCCBBAA99887766554433221100");
        bool refused = false;
        try
        {
            refused = MiioLocal.Decrypt(wrong, cipher) != payload;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            refused = true;
        }
        Expect(refused, "the wrong token must not decrypt the body");

        byte[] frame = MiioLocal.Frame(token, 0x1C05FB58, 92, cipher);
        Expect(frame[0] == 0x21 && frame[1] == 0x31, "the magic is 2131");
        Expect(
            ((frame[2] << 8) | frame[3]) == frame.Length,
            "the length field counts the whole packet, header included");
        Expect(
            Convert.ToHexString(frame.AsSpan(8, 4)) == "1C05FB58",
            "the device id sits at offset 8, big endian");
        Expect(
            frame[12] == 0 && frame[13] == 0 && frame[14] == 0 && frame[15] == 92,
            "the device's own clock reading sits at offset 12");

        // The checksum is an MD5 over the header with the token written where
        // the checksum will go, then the body. Recompute it the long way and it
        // has to match what Frame produced.
        byte[] material = new byte[frame.Length];
        frame.CopyTo(material, 0);
        token.CopyTo(material, 16);
        byte[] expected = System.Security.Cryptography.MD5.HashData(material);
        Expect(
            Convert.ToHexString(expected) == Convert.ToHexString(frame.AsSpan(16, 16)),
            "the checksum must be MD5 over header + token + body");

        // The dialects differ, and sending a Yeelight sentence to a Philips bulb
        // gets an error rather than a light.
        Expect(
            MiioLocal.PowerCommand("yeelink.light.color1", true).Parameters
                .Contains("smooth", StringComparison.Ordinal),
            "a yeelink bulb takes a transition");
        Expect(
            !MiioLocal.PowerCommand("philips.light.bulb", true).Parameters
                .Contains("smooth", StringComparison.Ordinal),
            "a philips bulb takes the plain form");
        Expect(
            MiioLocal.BrightnessCommand("yeelink.light.color1", 250).Parameters
                .Contains("100", StringComparison.Ordinal),
            "brightness must be clamped to 100");

        IReadOnlyList<string> aliases = XiaomiCloud.Aliases("470215512");
        Expect(
            aliases.Contains("1c06eb58", StringComparer.OrdinalIgnoreCase),
            "a decimal cloud id must map to the eight-digit LAN id");
        Expect(
            XiaomiCloud.Aliases("1c06eb58").Contains("470215512"),
            "a LAN id must map back to the decimal cloud id");

        var readable = new SmartHomeCapability(
            "miot:2.1",
            "Power",
            SmartHomeControl.Toggle)
        {
            CanRead = true,
        };
        string properties = MiioLocal.PropertyArguments("1c06eb58", [readable]);
        Expect(
            properties.Contains("\"siid\":2", StringComparison.Ordinal)
                && properties.Contains("\"piid\":1", StringComparison.Ordinal),
            "MIoT state reads must name both service and property ids");
        IReadOnlyDictionary<string, string> values = MiioLocal.ParseProperties(
            "{\"result\":[{\"did\":\"1c06eb58\",\"siid\":2,\"piid\":1,"
                + "\"code\":0,\"value\":true}]}");
        Expect(values["miot:2.1"] == "true", "MIoT property values must map back to capabilities");
        Expect(
            MiioLocal.Accepted("{\"result\":[{\"siid\":2,\"piid\":1,\"code\":0}]}")
                && !MiioLocal.Accepted(
                    "{\"result\":[{\"siid\":2,\"piid\":1,\"code\":-704042011}]}") ,
            "a MIoT result with a per-property error must not count as accepted");

        Expect(
            SmartHomeCapabilities.LegacyMiio("yeelink.light.color1").Count == 2,
            "legacy Yeelight models need power and brightness when no MIoT spec exists");
    }

    /// <summary>
    /// Every capability a brand advertises must have a command behind it.
    /// </summary>
    /// <remarks>
    /// This is the check that matters most. A capability is what puts a key on
    /// the deck, and a key whose capability has no sentence in
    /// <c>SmartHomeCommands</c> looks identical to a working one until it is
    /// pressed. Declaring a control and not implementing it is now a build
    /// failure rather than a discovery made in front of a guest.
    /// </remarks>
    private static void CapabilityChecks()
    {
        // Every device a real scan can produce, built from the same parsers the
        // scan uses, so the list cannot drift from what ships.
        var samples = new List<SmartHomeDevice>();

        const string bulb = """
            {"system":{"get_sysinfo":{"alias":"床頭燈","model":"KL130(US)",
            "mac":"90:9A:4A:00:00:02","deviceId":"AABB",
            "light_state":{"on_off":1,"brightness":60,"color_temp":2700,"hue":0}}}}
            """;
        samples.AddRange(KasaProtocol.Parse("192.168.31.21", bulb));

        const string strip = """
            {"system":{"get_sysinfo":{"alias":"延長線","model":"KP303(US)",
            "mac":"90:9A:4A:00:00:03","deviceId":"CCDD","children":[
            {"id":"00","alias":"落地燈","state":1}]}}}
            """;
        samples.AddRange(KasaProtocol.Parse("192.168.31.22", strip));

        // The SwitchBot types, which are the ones with the odd controls: a
        // curtain's position, a lock's two verbs, a vacuum's actions.
        foreach (string type in (string[])
            [
                "Bot", "Plug Mini (US)", "Color Bulb", "Curtain3", "Blind Tilt",
                "Lock", "Humidifier", "Robot Vacuum Cleaner S10", "Meter",
                "Meter Pro CO2", "Contact Sensor", "Motion Sensor",
                "Water Leak Detector", "Hub 2", "Air Purifier",
                "Circulator Fan", "Evaporative Humidifier",
                "Garage Door Opener",
            ])
        {
            samples.Add(SmartHomeFixtures.SwitchBot(type));
        }

        // The hub replays infrared too, and a television and an air
        // conditioner are not the same appliance.
        foreach (string remote in (string[])
            [
                "Air Conditioner", "TV", "DVD", "Speaker", "Fan", "Light",
                "Projector", "Water Heater",
            ])
        {
            samples.Add(SmartHomeFixtures.Infrared(remote));
        }

        int checkedCount = 0;
        foreach (SmartHomeDevice device in samples)
        {
            foreach (SmartHomeCapability capability in device.Capabilities)
            {
                if (capability.Control == SmartHomeControl.Reading)
                {
                    continue;
                }
                checkedCount++;
                Expect(
                    SmartHomeCommands.CanExecute(device.Id, capability.Id),
                    device.Brand + " 的「" + capability.Name + "」（"
                        + capability.Id + "）沒有對應的指令實作");
            }
        }
        Expect(checkedCount > 20, "涵蓋檢查抓到的控制項太少，取樣壞了");

        // A hub accepts any command, reports it sent, and blinks nothing if
        // it does not know the word. So the words themselves are checked
        // against what the infrared API accepts.
        string[] infraredVocabulary =
        [
            "turnOn", "turnOff", "setAll", "setMute",
            "volumeAdd", "volumeSub", "channelAdd", "channelSub", "SetChannel",
            "Play", "Pause", "Stop", "FastForward", "Rewind", "Next", "Previous",
            "swing", "timer", "lowSpeed", "middleSpeed", "highSpeed",
            "brightnessUp", "brightnessDown",
        ];
        int infraredChecked = 0;
        foreach (SmartHomeDevice remote in samples.Where(
            device => device.Id.StartsWith("switchbot-ir:", StringComparison.Ordinal)))
        {
            foreach (SmartHomeCapability capability in remote.Capabilities)
            {
                if (capability.Control == SmartHomeControl.Reading) continue;
                var request = new SmartHomeRequest(
                    capability,
                    Target: true,
                    Level: capability.Control == SmartHomeControl.Level ? capability.Minimum : null,
                    Option: capability.Control == SmartHomeControl.Choice
                        ? capability.Options.FirstOrDefault()?.Value : null);
                var sentence = SmartHomeCommands.SwitchBotSentence(
                    infrared: true, remote.Id.Split(':')[1], request);
                Expect(sentence != null,
                    remote.Model + " 的「" + capability.Name + "」組不出指令");
                infraredChecked++;
                Expect(infraredVocabulary.Contains(sentence!.Value.Command, StringComparer.Ordinal),
                    remote.Model + " 的「" + capability.Name + "」送出 hub 不認得的指令 "
                        + sentence.Value.Command);
            }
        }
        Expect(infraredChecked > 15, "紅外線指令檢查取樣太少");
        Console.WriteLine($"紅外線指令：{infraredChecked} 個控制項送出的都是 hub 認得的指令");

        // An infrared air conditioner is not a power switch with extra steps.
        SmartHomeDevice airConditioner = samples.First(
            device => device.Model == "Air Conditioner");
        Expect(
            airConditioner.Has("acTemperature") && airConditioner.Has("acMode")
                && airConditioner.Has("acFan"),
            "紅外線冷氣要有溫度、模式與風速");
        SmartHomeDevice television = samples.First(device => device.Model == "TV");
        Expect(
            television.Has("volumeUp") && television.Has("channelUp"),
            "紅外線電視要有音量與頻道");
        Expect(
            !television.Has("acTemperature"),
            "電視不應該有冷氣的溫度控制");

        // A lock must never be a toggle. Which way an unlabelled switch moves is
        // exactly what nobody can tell from across the room.
        SmartHomeDevice lockDevice = samples.First(
            device => device.Model == "Lock");
        Expect(
            !lockDevice.Has(SmartHomeCapabilities.PowerId),
            "門鎖不可以有開關式的電源控制");
        Expect(
            lockDevice.Has("lock") && lockDevice.Has("unlock"),
            "門鎖要有分開且具名的上鎖與解鎖");
        Expect(
            lockDevice.Capabilities.All(capability => capability.Consequential),
            "門鎖的每個動作都要標記為不可逆");

        // A curtain has a position. Calling it brightness sent the wrong word
        // and the wrong command.
        SmartHomeDevice curtain = samples.First(
            device => device.Model == "Curtain3");
        Expect(curtain.Has("position"), "窗簾要有位置控制");
        Expect(
            !curtain.Has(SmartHomeCapabilities.BrightnessId),
            "窗簾不該有亮度");

        // A meter reports and takes no orders, so it must not offer a key —
        // but it does have something to say, and saying nothing at all was the
        // bug: it arrived as a name on a list with no temperature on it.
        SmartHomeDevice thermometer = samples.First(device => device.Model == "Meter");
        Expect(thermometer.ControlCount == 0, "溫濕度計不該有任何可按的控制");
        Expect(
            thermometer.Capabilities.Any(
                capability => capability.Id == "temperature"
                    && capability.Control == SmartHomeControl.Reading),
            "溫濕度計要回報溫度讀數");

        // The spec parser has to produce the feeder's action, which is the whole
        // reason the controls are read from the device rather than hand-written.
        const string feederSpec = """
            {"services":[
              {"iid":1,"description":"Device Information","properties":[
                {"iid":1,"description":"Device Manufacturer","format":"string",
                 "access":["read"]}]},
              {"iid":2,"description":"Pet Feeder","properties":[
                {"iid":5,"description":"Feeding Measure","format":"uint32",
                 "access":["read","write"],"value-range":[1,30,1]}],
               "actions":[{"iid":1,"description":"Pet Food Out"}]},
              {"iid":3,"description":"Light","properties":[
                {"iid":1,"description":"Switch","format":"bool",
                 "access":["read","write"]},
                {"iid":2,"description":"Mode","format":"uint8",
                 "access":["read","write"],
                 "value-list":[{"value":0,"description":"Day"},
                               {"value":1,"description":"Night"}]}]}]}
            """;
        IReadOnlyList<SmartHomeCapability> feeder = MiotSpec.Parse(feederSpec);
        Expect(
            feeder.Any(capability => capability.Control == SmartHomeControl.Action
                && capability.Name.Contains("Pet Food Out", StringComparison.Ordinal)),
            "餵食機的出糧動作要被解析出來");
        Expect(
            feeder.Any(capability => capability.Control == SmartHomeControl.Level
                && capability.Maximum == 30),
            "餵食份數要成為有範圍的數值控制");
        Expect(
            feeder.Any(capability => capability.Control == SmartHomeControl.Toggle),
            "布林屬性要成為開關");
        Expect(
            feeder.Any(capability => capability.Control == SmartHomeControl.Choice
                && capability.Options.Count == 2),
            "列舉屬性要成為具名選項");
        Expect(
            feeder.All(capability => !capability.Name.Contains(
                "Manufacturer",
                StringComparison.Ordinal)),
            "裝置資訊不是控制項，不該出現");
        Expect(
            feeder.Where(capability => capability.Control != SmartHomeControl.Reading)
                .All(capability => SmartHomeCommands.CanExecute(
                    "miio:1c05fb58",
                    capability.Id)),
            "從規格產生的每個控制都要能被執行");

        // A dial always sends 0-100; a colour temperature that took it literally
        // would ask a bulb for 40 kelvin.
        SmartHomeCapability warmth = SmartHomeCapabilities.ColourTemperature(6500, 1700);
        Expect(warmth.FromPercent(0) == 1700, "0% 要對應到最暖");
        Expect(warmth.FromPercent(100) == 6500, "100% 要對應到最冷");
        Expect(
            Math.Abs(warmth.FromPercent(50) - 4100) < 1,
            "中間值要落在範圍中央");

        // Colour conversion, because every bulb wants hue and saturation.
        (double hue, double saturation, double value) = SmartHomeCommands.Hsv("255,0,0");
        Expect(Math.Abs(hue) < 0.001, "紅色的色相是 0");
        Expect(Math.Abs(saturation - 1) < 0.001, "純紅是全飽和");
        Expect(Math.Abs(value - 1) < 0.001, "純紅是全亮度");
        (double greenHue, _, _) = SmartHomeCommands.Hsv("0,255,0");
        Expect(
            Math.Abs(greenHue - (1.0 / 3.0)) < 0.001,
            "綠色的色相在三分之一處");
        Expect(
            SmartHomeCommands.Packed("255,0,0") == 0xFF0000,
            "Yeelight 要的是打包成單一整數的顏色");

        Console.WriteLine(
            "能力涵蓋：" + checkedCount + " 個控制項全部都有指令實作");
    }

    /// <summary>
    /// Nothing shown to an English-speaking user may be in Chinese.
    /// </summary>
    /// <remarks>
    /// These files are shared with the host process, which has no resource
    /// dictionaries, so their strings were written in Chinese and hard-coded.
    /// The result was an English window frame wrapped around Chinese brand
    /// descriptions. Every user-facing string now goes through
    /// <c>SmartHomeText</c>, and this sweeps them all in both settings so the
    /// next one added in one language only is caught here.
    /// </remarks>
    private static void LanguageChecks()
    {
        bool original = SmartHomeText.UseEnglish;
        try
        {
            SmartHomeText.UseEnglish = true;
            foreach (SmartHomeBrand brand in SmartHomeBrand.All)
            {
                NoChinese(brand.Name, "brand name");
                NoChinese(brand.Summary, brand.Id + " summary");
                NoChinese(brand.Note, brand.Id + " note");
            }

            foreach (SmartHomeCapability capability in Vocabulary())
            {
                NoChinese(capability.Name, "capability name");
                foreach (SmartHomeOption option in capability.Options)
                {
                    NoChinese(option.Label, "option label");
                }
            }

            // The status words a scan puts on every row.
            var sample = new SmartHomeDevice(
                "kasa:AA:00",
                "Kasa",
                "Lamp",
                "KP303",
                "192.168.1.2",
                [SmartHomeCapabilities.Power()],
                SmartHomeReadiness.NeedsCredential)
            {
                IsOn = true,
            };
            NoChinese(sample.Describe(), "device description");

            // And the same table has to be complete in Chinese, or a Chinese
            // user sees English instead.
            SmartHomeText.UseEnglish = false;
            foreach (SmartHomeBrand brand in SmartHomeBrand.All)
            {
                Expect(
                    brand.Summary.Length > 0,
                    brand.Id + " 的中文說明不可以是空的");
            }
            Expect(
                SmartHomeCapabilities.Power().Name != "Power",
                "中文模式下電源不應該顯示英文");

            Console.WriteLine("語言檢查：兩種語言都沒有漏字");
        }
        finally
        {
            SmartHomeText.UseEnglish = original;
        }
    }

    /// <summary>Every fixed capability name the app can show.</summary>
    private static IEnumerable<SmartHomeCapability> Vocabulary()
    {
        yield return SmartHomeCapabilities.Power();
        yield return SmartHomeCapabilities.Brightness();
        yield return SmartHomeCapabilities.ColourTemperature();
        yield return SmartHomeCapabilities.Colour();
        foreach (string type in (string[])
            [
                "Bot", "Color Bulb", "Curtain3", "Blind Tilt", "Lock",
                "Humidifier", "Robot Vacuum Cleaner S10",
            ])
        {
            foreach (SmartHomeCapability capability in
                SmartHomeFixtures.SwitchBot(type).Capabilities)
            {
                yield return capability;
            }
        }
    }

    private static void NoChinese(string? text, string where)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }
        foreach (char character in text)
        {
            // The CJK ideograph blocks. A brand name written in Latin letters
            // with a Chinese slash would be caught here too, which is correct:
            // an English user should not see one.
            if (character is >= '一' and <= '鿿'
                or >= '㐀' and <= '䶿'
                or '（' or '）' or '：' or '。' or '，'
                or '／')
            {
                throw new InvalidOperationException(
                    "檢查失敗：英文模式下 " + where + " 仍有中文字「"
                        + character + "」：" + text);
            }
        }
    }



    /// <summary>
    /// A Mi device's controls have to be named in the language the app is in.
    /// </summary>
    /// <remarks>
    /// A MIoT spec is published in English only, so a bulb's controls arrived
    /// as "Switch Status" and "Color Temperature (kelvin)" on a Chinese deck,
    /// next to a SwitchBot whose controls said 電源 and 溫度. The language check
    /// above looks for Chinese leaking into English and never saw it.
    /// </remarks>
    private static void MiotLanguageChecks()
    {
        // A real bulb's spec, trimmed: the standard property URNs are what the
        // names are looked up by.
        const string spec = """
            {"services":[
              {"iid":1,"type":"urn:miot-spec-v2:service:device-information:00007801:yeelink-color5:1",
               "description":"Device Information","properties":[
                {"iid":1,"type":"urn:miot-spec-v2:property:manufacturer:00000001:yeelink-color5:1",
                 "description":"Device Manufacturer","format":"string","access":["read"]}]},
              {"iid":2,"type":"urn:miot-spec-v2:service:light:00007802:yeelink-color5:1",
               "description":"Light","properties":[
                {"iid":1,"type":"urn:miot-spec-v2:property:on:00000006:yeelink-color5:1",
                 "description":"Switch Status","format":"bool","access":["read","write"]},
                {"iid":2,"type":"urn:miot-spec-v2:property:brightness:0000000D:yeelink-color5:1",
                 "description":"Brightness","format":"uint8","access":["read","write"],
                 "unit":"percentage","value-range":[1,100,1]},
                {"iid":3,"type":"urn:miot-spec-v2:property:color-temperature:0000000F:yeelink-color5:1",
                 "description":"Color Temperature","format":"uint32","access":["read","write"],
                 "unit":"kelvin","value-range":[1700,6500,1]},
                {"iid":4,"type":"urn:miot-spec-v2:property:color:0000000E:yeelink-color5:1",
                 "description":"Color","format":"uint32","access":["read","write"],
                 "unit":"rgb","value-range":[1,16777215,1]},
                {"iid":5,"type":"urn:miot-spec-v2:property:mode:00000008:yeelink-color5:1",
                 "description":"Mode","format":"uint8","access":["read","write"],
                 "value-list":[{"value":0,"description":"Color"},{"value":1,"description":"Day"}]}],
               "actions":[{"iid":1,"type":"urn:miot-spec-v2:action:toggle:00002801:yeelink-color5:1",
                 "description":"Toggle"}]}]}
            """;

        bool wasEnglish = SmartHomeText.UseEnglish;
        try
        {
            SmartHomeText.UseEnglish = false;
            IReadOnlyList<SmartHomeCapability> chinese = MiotSpec.Parse(spec);
            Expect(chinese.Count == 6, "\u71c8\u6ce1\u7684\u898f\u683c\u8981\u89e3\u51fa\u516d\u500b\u63a7\u5236\u9805");
            foreach (SmartHomeCapability capability in chinese)
            {
                EnglishCheck(capability.Describe(), "MIoT \u63a7\u5236\u9805\u540d\u7a31");
                foreach (SmartHomeOption option in capability.Options)
                {
                    EnglishCheck(option.Label, "MIoT \u9078\u9805");
                }
            }

            // The service prefix is for telling two same-named controls apart.
            // One service means nothing to tell apart.
            Expect(
                chinese.All(capability => !capability.Name.Contains(
                    '\uff1a',
                    StringComparison.Ordinal)),
                "\u53ea\u6709\u4e00\u500b\u670d\u52d9\u6642\u4e0d\u8a72\u52a0\u670d\u52d9\u540d\u524d\u7db4");

            // A colour is a picker, not a number with a unit on it.
            SmartHomeCapability colour = chinese.First(
                capability => capability.IsColour);
            Expect(colour.Unit == null, "\u984f\u8272\u4e0d\u8a72\u6709\u55ae\u4f4d");

            SmartHomeText.UseEnglish = true;
            IReadOnlyList<SmartHomeCapability> english = MiotSpec.Parse(spec);
            Expect(
                english.Any(capability => capability.Describe() == "Brightness (%)"),
                "\u82f1\u6587\u6a21\u5f0f\u7684\u55ae\u4f4d\u8981\u662f\u7b26\u865f\u800c\u4e0d\u662f spec \u7684\u55ae\u5b57");
            foreach (SmartHomeCapability capability in english)
            {
                NoChinese(capability.Describe(), "MIoT \u63a7\u5236\u9805\u540d\u7a31");
            }
            Console.WriteLine("MIoT \u547d\u540d\uff1a\u5169\u7a2e\u8a9e\u8a00\u90fd\u6b63\u78ba\uff0c\u55ae\u4f4d\u5df2\u7b26\u865f\u5316");
        }
        finally
        {
            SmartHomeText.UseEnglish = wasEnglish;
        }
    }

    /// <summary>No run of Latin letters, which would be an untranslated name.</summary>
    /// <remarks>
    /// A single letter is fine — a unit is K or W, and PM2.5 is a name in both
    /// languages. Two or more in a row is an English word.
    /// </remarks>
    private static void EnglishCheck(string text, string where)
    {
        for (int index = 0; index + 1 < text.Length; index++)
        {
            if (char.IsAsciiLetter(text[index]) && char.IsAsciiLetter(text[index + 1]))
            {
                throw new InvalidOperationException(
                    "\u6aa2\u67e5\u5931\u6557\uff1a\u4e2d\u6587\u6a21\u5f0f\u4e0b " + where + " \u9084\u662f\u82f1\u6587\u300c"
                        + text + "\u300d");
            }
        }
    }


    /// <summary>
    /// Run one control and say how long the press actually took.
    /// </summary>
    /// <remarks>
    /// "There is a big delay" is not something a pass or fail can answer, and
    /// the number is the only way to tell a slow protocol from a slow round
    /// trip. It drives the same ExecuteAsync a key press does.
    /// </remarks>
    private static async Task<int> TimeAsync(string id, string capabilityId, string operation)
    {
        using var window = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        if (SmartHome.Find(id) == null)
        {
            _ = await SmartHome.ScanAsync(window.Token).ConfigureAwait(false);
        }
        SmartHomeDevice? device = SmartHome.Find(id);
        if (device == null)
        {
            Console.WriteLine("\u627e\u4e0d\u5230 " + id);
            return 1;
        }
        Console.WriteLine("\u76ee\u6a19: " + device.Name + "  " + capabilityId
            + (operation.Length > 0 ? "  " + operation : string.Empty));

        for (int round = 1; round <= 3; round++)
        {
            var action = new ScreenBridge.Protocol.VirtualDeckAction
            {
                Type = "smarthome",
                Value = operation.Length > 0 ? operation : "toggle",
            };
            action.Settings["device"] = id;
            action.Settings["capability"] = capabilityId;
            if (operation.Length > 0)
            {
                action.Settings["operation"] = operation;
            }

            // A fader carries the dragged value, the way a drag does.
            int? level = operation is "fader" or "set" ? round * 25 : null;
            var clock = Stopwatch.StartNew();
            ScreenBridge.Protocol.VirtualDeckState? state = await SmartHome
                .ExecuteAsync(action, level, window.Token)
                .ConfigureAwait(false);
            clock.Stop();
            Console.WriteLine(
                "  #{0}  {1,7:0} ms  enabled={2} active={3}  {4}",
                round,
                clock.Elapsed.TotalMilliseconds,
                state?.Enabled,
                state?.Active,
                state?.Title);
            await Task.Delay(TimeSpan.FromMilliseconds(400), window.Token)
                .ConfigureAwait(false);
        }
        return 0;
    }

    private static void Expect(bool condition, string why)
    {
        if (!condition)
        {
            throw new InvalidOperationException("檢查失敗：" + why);
        }
    }
}
