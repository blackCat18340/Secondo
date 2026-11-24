using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using ScreenBridge.App;

internal static class DeviceSmoke
{
    internal static async Task<int> Run(string address, string videoPath, bool usb = false, int port = 28183)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var pairing = await new NetworkPairingService(address, port).PairAsync(
            Guid.NewGuid().ToString(), "", challenge => {
                Console.WriteLine($"PAIR CODE {challenge.Code}; approve this matching code on the receiver (do not remember this test computer).");
                return new PairingDecision(false);
            }, stop.Token);
        Console.WriteLine("PASS: Windows P256 pairing and encrypted token exchange.");
        // Keep the ephemeral pairing token in this process only.
        await Task.Delay(150, stop.Token);
        await using (var session = await Connect(address, pairing, "deck", null, stop.Token, usb, port))
        {
            await session.Json(PacketType.VirtualDeckConfig, new {
                version = 3, name = "Flutter device check", displayLanguage = "en-US", orientation = "landscape",
                columns = 1, rows = 1, reportVisibility = true, pages = new[] { new { id = "test-page", name = "Device check", buttons = new[] {
                    new { id = "test-key", title = "Flutter connected", showTitle = true, column = 0, row = 0,
                        icon = "brightness", action = "hotkey", hasDouble = true, hasLong = true } } } }, assets = Array.Empty<object>(),
            });
            var ready = await session.Read();
            if (ready.Type != PacketType.VirtualDeckResult) throw new Exception($"Expected VirtualDeckResult before visibility or input, got {ready.Type}.");
            using var result = JsonDocument.Parse(ready.Payload);
            if (!result.RootElement.GetProperty("accepted").GetBoolean()) throw new Exception("Deck rejected.");
            var visible = await session.Read();
            using var view = JsonDocument.Parse(visible.Payload);
            if (visible.Type != PacketType.VirtualDeckEvent || view.RootElement.GetProperty("event").GetString() != "view")
                throw new Exception("Deck did not report its initial page after activation.");
            Console.WriteLine("PASS: Deck activation result precedes its initial visibility event.");
            Console.WriteLine("DECK: tap, double tap, then long press the test key.");
            var gestures = new List<string>();
            for (int i = 0; i < 3; i++) {
                var press = await session.Read();
                if (press.Type != PacketType.VirtualDeckEvent) throw new Exception("No Deck event.");
                using var gesture = JsonDocument.Parse(press.Payload);
                gestures.Add(gesture.RootElement.GetProperty("event").GetString()!);
            }
            if (!gestures.SequenceEqual(new[] { "press", "double", "long" })) throw new Exception("Incorrect gestures: " + string.Join(',',gestures));
            Console.WriteLine("PASS: Deck layout, short press, double press and long press.");
        }
        await Task.Delay(150, stop.Token);
        await using (var session = await Connect(address, pairing, "touchpad", null, stop.Token, usb, port))
        {
            Console.WriteLine("TOUCHPAD: swipe in the touchpad area.");
            if ((await session.Read()).Type != PacketType.TouchpadContacts) throw new Exception("No touchpad contacts.");
            Console.WriteLine("PASS: raw touchpad contact packet.");
        }
        await Task.Delay(150, stop.Token);
        foreach (var asset in new[] { (Path: "assets/screenbridge.png", Mime: "image/png"),
            (Path: Path.ChangeExtension(videoPath,"mp4"), Mime: "video/mp4") }) {
        byte[] image = await File.ReadAllBytesAsync(asset.Path, stop.Token);
        var layer = new { mime = asset.Mime, length = image.Length, sha256 = Convert.ToHexString(SHA256.HashData(image)).ToLowerInvariant(),
            centerX = .5, centerY = .5, width = 1.0, cover = true, fit = "fit", opacity = 1.0, rotation = 0 };
        await using (var session = await Connect(address, pairing, "media", new { layers = new[] { layer } }, stop.Token, usb, port))
        {
            await session.Json(PacketType.MediaConfig, new { name = "Flutter media check", orientation = "landscape", layers = new[] { layer }, widgets = Array.Empty<object>() });
            for (int offset = 0; offset < image.Length; offset += 262144)
                await session.Writer.WriteAsync(PacketType.MediaChunk, image.AsMemory(offset, Math.Min(262144, image.Length - offset)), PacketFlags.None, stop.Token);
            await session.Writer.WriteAsync(PacketType.MediaCommit, ReadOnlyMemory<byte>.Empty, PacketFlags.None, stop.Token);
            using var result = JsonDocument.Parse((await session.Read()).Payload);
            if (!result.RootElement.GetProperty("accepted").GetBoolean()) throw new Exception("Media rejected.");
            Console.WriteLine($"MEDIA: {asset.Mime} verified and activated; capture the receiver now.");
            await Task.Delay(5000, stop.Token);
            Console.WriteLine($"PASS: media {asset.Mime} transfer and commit.");
        }
        await Task.Delay(150, stop.Token);
        }
        await using (var session = await Connect(address, pairing, "stream", null, stop.Token, usb, port))
        {
            await session.Json(PacketType.VideoConfig, new { mime = "video/avc", width = 640, height = 360, fps = 30 });
            var units = AccessUnits(await File.ReadAllBytesAsync(videoPath, stop.Token));
            if (usb) {
                Console.WriteLine("DISPLAY: streaming the generated moving test pattern through ADB USB TCP.");
                for (int repeat = 0; repeat < 3; repeat++)
                foreach (byte[] unit in units) {
                    await session.Writer.WriteAsync(PacketType.VideoFrame, unit,
                        IsKey(unit) ? PacketFlags.KeyFrame : PacketFlags.None, stop.Token);
                    await Task.Delay(33,stop.Token);
                }
                if ((await session.Read()).Type != PacketType.TouchFrame) throw new Exception("No USB display touch input.");
                Console.WriteLine("PASS: USB TCP video sent and display touch input returned; screenshot validates the decoded pattern.");
            } else {
            using var udp = new UdpClient();
            using var cipher = new AesGcm(session.Keys.VideoKey, 16);
            if (!NetworkVideoProtocol.TryReadSessionId(session.Caps.RootElement.GetProperty("videoSession"), out ulong id))
                throw new Exception("Invalid video session capability.");
            int udpPort = session.Caps.RootElement.GetProperty("videoPort").GetInt32();
            udp.Connect(IPAddress.Parse(address), udpPort);
            Console.WriteLine("DISPLAY: streaming a generated moving test pattern over encrypted Wi-Fi.");
            uint frameId = 0;
            for (int repeat = 0; repeat < 3; repeat++)
            foreach (byte[] unit in units)
            {
                uint flags = IsKey(unit) ? 1u : 0u;
                long stamp = Stopwatch.GetTimestamp() * 1_000_000L / Stopwatch.Frequency;
                int count = (unit.Length + 16 + 1155) / 1156;
                byte[] nonce = new byte[12], aad = new byte[40], encrypted = new byte[unit.Length + 16];
                NetworkVideoProtocol.FillFrameNonce(nonce, id, frameId);
                NetworkVideoProtocol.FillFrameAssociatedData(aad, id, frameId, unit.Length, stamp, count, flags);
                cipher.Encrypt(nonce, unit, encrypted.AsSpan(0, unit.Length), encrypted.AsSpan(unit.Length), aad);
                for (int i = 0; i < count; i++)
                {
                    int length = Math.Min(1156, encrypted.Length - i * 1156);
                    byte[] datagram = new byte[44 + length];
                    BinaryPrimitives.WriteUInt32LittleEndian(datagram, NetworkVideoProtocol.Magic);
                    BinaryPrimitives.WriteUInt16LittleEndian(datagram.AsSpan(4), 2);
                    BinaryPrimitives.WriteUInt16LittleEndian(datagram.AsSpan(6), 44);
                    BinaryPrimitives.WriteUInt64LittleEndian(datagram.AsSpan(8), id);
                    BinaryPrimitives.WriteUInt32LittleEndian(datagram.AsSpan(16), frameId);
                    BinaryPrimitives.WriteInt32LittleEndian(datagram.AsSpan(20), unit.Length);
                    BinaryPrimitives.WriteInt64LittleEndian(datagram.AsSpan(24), stamp);
                    BinaryPrimitives.WriteUInt16LittleEndian(datagram.AsSpan(32), (ushort)i);
                    BinaryPrimitives.WriteUInt16LittleEndian(datagram.AsSpan(34), (ushort)count);
                    BinaryPrimitives.WriteUInt32LittleEndian(datagram.AsSpan(36), flags);
                    datagram[40] = (byte)Math.Min(16, count - i / 16 * 16); datagram[42] = (byte)(i % 16);
                    encrypted.AsSpan(i * 1156, length).CopyTo(datagram.AsSpan(44));
                    await udp.SendAsync(datagram, stop.Token);
                }
                frameId++; await Task.Delay(33, stop.Token);
            }
            bool decoded = false, touched = false;
            for (int i = 0; i < 40; i++)
            {
                var packet = await session.Read();
                if (packet.Type == PacketType.TouchFrame) { touched = true; }
                if (packet.Type == PacketType.StreamFeedback) {
                using var feedback = JsonDocument.Parse(packet.Payload);
                if (feedback.RootElement.TryGetProperty("decodeLatencyUs", out var duration) && duration.GetInt64() > 0) {
                    if (!decoded) Console.WriteLine($"PASS: native hardware decode; completed frames {feedback.RootElement.GetProperty("completedFrames")}." );
                    decoded = true;
                }
                }
                if (decoded && touched) break;
            }
            if (!decoded) throw new Exception("No native decoding was observed.");
            if (!touched) throw new Exception("No display touch input was received.");
            Console.WriteLine("PASS: display touch input returned over encrypted Wi-Fi.");
            }
        }
        Console.WriteLine($"PASS: all four receiver modes exercised on device over {(usb ? "USB" : "Wi-Fi")}.");
        return 0;
    }
    private static List<byte[]> AccessUnits(byte[] data) {
        var starts = Nals(data).Where(n => (data[n.Payload] & 31) == 9).Select(n => n.Start).ToList();
        if (starts.Count == 0) throw new Exception("Generate Annex-B H.264 with AUD enabled.");
        return starts.Select((start,i) => data[start..(i + 1 < starts.Count ? starts[i+1] : data.Length)]).ToList();
    }
    private static bool IsKey(byte[] unit) => Nals(unit).Any(n => (unit[n.Payload] & 31) == 5);
    private static IEnumerable<(int Start,int Payload)> Nals(byte[] data) {
        for (int i = 0; i + 4 < data.Length; i++) {
            if (data[i] != 0 || data[i+1] != 0) continue;
            int size = data[i+2] == 1 ? 3 : data[i+2] == 0 && data[i+3] == 1 ? 4 : 0;
            if (size > 0) { yield return (i,i+size); i += size - 1; }
        }
    }
    private static async Task<Session> Connect(string address, PairingCredential pairing, string purpose, object? media, CancellationToken ct, bool usb = false, int port = 28183) {
        var client = new TcpClient(); await client.ConnectAsync(address,port,ct);
        var writer = new PacketWriter(client.GetStream()); var reader = new PacketReader(client.GetStream());
        if (usb) {
            await writer.WriteAsync(PacketType.Hello, JsonSerializer.SerializeToUtf8Bytes(new {
                host = "USB device check", hostId = pairing.HostId, purpose,
                pairingToken = pairing.PairingToken, media, touchEnabled = true, touchpad = new { haptics = false },
            }), PacketFlags.None,ct);
            var response = await reader.ReadAsync(ct);
            if (response.Type != PacketType.Capabilities) throw new Exception("USB authentication failed.");
            return new Session(client,writer,reader,JsonDocument.Parse(response.Payload),null,ct);
        }
        byte[] token = Convert.FromBase64String(pairing.PairingToken), nonce = NetworkSecurity.CreateNonce();
        await writer.WriteAsync(PacketType.Hello, JsonSerializer.SerializeToUtf8Bytes(new { host = "Flutter device check", hostId = pairing.HostId,
            purpose, security = NetworkSecurity.SessionScheme, hostNonce = Convert.ToBase64String(nonce),
            authProof = Convert.ToBase64String(NetworkSecurity.ComputeHostProof(token,pairing.HostId,nonce)), media,
            touchEnabled = true, touchpad = new { haptics = false } }), PacketFlags.None,ct);
        var packet = await reader.ReadAsync(ct); if (packet.Type != PacketType.Capabilities) throw new Exception("Authentication failed.");
        var caps = JsonDocument.Parse(packet.Payload);
        var root = caps.RootElement;
        byte[] dn = Convert.FromBase64String(root.GetProperty("deviceNonce").GetString()!);
        if (!NetworkSecurity.FixedTimeEquals(Convert.FromBase64String(root.GetProperty("deviceProof").GetString()!),
            NetworkSecurity.ComputeDeviceProof(token,pairing.HostId,pairing.DeviceId,nonce,dn))) throw new Exception("Receiver proof mismatch.");
        var keys = NetworkSecurity.DeriveSessionKeys(token,pairing.HostId,pairing.DeviceId,nonce,dn);
        writer.EnableEncryption(keys.HostToDeviceControlKey); reader.EnableEncryption(keys.DeviceToHostControlKey);
        return new Session(client,writer,reader,caps,keys,ct);
    }
    private sealed class Session(TcpClient client, PacketWriter writer, PacketReader reader, JsonDocument caps, NetworkSessionKeys? keys, CancellationToken ct) : IAsyncDisposable {
        internal PacketWriter Writer => writer;
        internal JsonDocument Caps => caps;
        internal NetworkSessionKeys Keys => keys ?? throw new InvalidOperationException("USB does not use video session keys.");
        internal ValueTask<Packet> Read() => reader.ReadAsync(ct);
        internal ValueTask Json(PacketType type, object data) => writer.WriteAsync(type,JsonSerializer.SerializeToUtf8Bytes(data),PacketFlags.None,ct);
        public async ValueTask DisposeAsync() {
            try { await writer.WriteAsync(PacketType.SessionEnd, ReadOnlyMemory<byte>.Empty,PacketFlags.None,CancellationToken.None); }
            finally { client.Dispose(); writer.Dispose(); reader.Dispose(); caps.Dispose(); }
        }
    }
}
