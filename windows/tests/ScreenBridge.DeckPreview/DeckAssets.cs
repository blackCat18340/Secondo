using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void TestDeckAssets(string output)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        string hostPath = Path.Combine(AppContext.BaseDirectory, "ScreenBridge.Host.dll");
        Assembly host = Assembly.LoadFrom(hostPath);
        Type session = host.GetType("ScreenBridge.Host.ScreenBridgeSession", throwOnError: true)!;
        MethodInfo load = session.GetMethod("LoadVirtualDeckLayout", flags)!;
        using var fixture = new DeckAssetFixture(output);
        string fixtureRoot = fixture.Path;
        var layout = (VirtualDeckLayout)load.Invoke(null, [fixture.LayoutPath])!;
        if (layout.Assets.Count(asset => asset.IsImage) != 7
            || layout.Assets.Count(asset => asset.IsAudio) != 4)
            throw new InvalidOperationException("The layout lost image or sound library entries.");
        Console.WriteLine("PASS  mixed layout loads all 7 images and 4 MP3s with file size and SHA-256 checks intact");

        using var outgoing = new MemoryStream();
        using var incoming = new DelayedDeckEndStream();
        using var writer = new PacketWriter(outgoing);
        using var reader = new PacketReader(incoming);
        using JsonDocument capabilities = JsonDocument.Parse("{\"virtualDeckColorPicker\":true}");
        object options = host.GetType("ScreenBridge.Host.HostOptions")!.GetMethod("Defaults", flags)!.Invoke(null, null)!;
        var run = (Task)session.GetMethod("RunVirtualDeckAsync", flags)!.Invoke(null,
            [writer, reader, layout, options, capabilities.RootElement, CancellationToken.None])!;
        try { run.GetAwaiter().GetResult(); }
        catch (EndOfStreamException) { }
        outgoing.Position = 0;
        using var packets = new PacketReader(outgoing);
        Packet configPacket = packets.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
        if (configPacket.Type != PacketType.VirtualDeckConfig)
            throw new InvalidOperationException("No VirtualDeckConfig was written.");
        using JsonDocument config = JsonDocument.Parse(configPacket.Payload);
        var assets = config.RootElement.GetProperty("assets").EnumerateArray().ToArray();
        if (assets.Length == 0 || assets.Any(asset => !asset.GetProperty("mime").GetString()!.StartsWith("image/")))
            throw new InvalidOperationException("Audio was sent to the Android key image renderer.");
        long transmitted = 0;
        int commits = 0;
        while (outgoing.Position < outgoing.Length)
        {
            Packet packet = packets.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
            if (packet.Type == PacketType.MediaChunk) transmitted += packet.Payload.Length;
            else if (packet.Type == PacketType.MediaCommit) commits++;
            else throw new InvalidOperationException("Unexpected packet while transferring deck images.");
        }
        if (commits != assets.Length || transmitted != assets.Sum(asset => asset.GetProperty("length").GetInt64()))
            throw new InvalidOperationException("The image transfer contains extra or missing bytes.");
        File.WriteAllBytes(output, configPacket.Payload);
        Console.WriteLine($"PASS  production config and transfer include {assets.Length} images only; MP3s stay on Windows");

        void VerifyCachedTransfer(string name, string[] hashes)
        {
            using var cachedOutput = new MemoryStream();
            using var cachedInput = new DelayedDeckEndStream();
            using var cachedWriter = new PacketWriter(cachedOutput);
            using var cachedReader = new PacketReader(cachedInput);
            using JsonDocument cachedCapabilities = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                virtualDeckColorPicker = true,
                mediaCachedHashes = hashes,
            }));
            var cachedRun = (Task)session.GetMethod("RunVirtualDeckAsync", flags)!.Invoke(null,
                [cachedWriter, cachedReader, layout, options, cachedCapabilities.RootElement, CancellationToken.None])!;
            try { cachedRun.GetAwaiter().GetResult(); }
            catch (EndOfStreamException) { }
            cachedOutput.Position = 0;
            using var cachedPackets = new PacketReader(cachedOutput);
            using JsonDocument cachedConfig = JsonDocument.Parse(
                cachedPackets.ReadAsync(CancellationToken.None).GetAwaiter().GetResult().Payload);
            var cachedAssets = cachedConfig.RootElement.GetProperty("assets").EnumerateArray().ToArray();
            long bytes = 0;
            int completions = 0;
            while (cachedOutput.Position < cachedOutput.Length)
            {
                Packet packet = cachedPackets.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                if (packet.Type == PacketType.MediaChunk) bytes += packet.Payload.Length;
                else if (packet.Type == PacketType.MediaCommit) completions++;
                else throw new InvalidOperationException("Unexpected packet during cached image transfer.");
            }
            if (cachedAssets.Any(asset => asset.GetProperty("cached").GetBoolean()
                    != hashes.Contains(asset.GetProperty("sha256").GetString(), StringComparer.OrdinalIgnoreCase)))
                throw new InvalidOperationException("The key image cache declarations do not match receiver capabilities.");
            var missing = cachedAssets.Where(asset => !asset.GetProperty("cached").GetBoolean()).ToArray();
            if (completions != missing.Length || bytes != missing.Sum(asset => asset.GetProperty("length").GetInt64()))
                throw new InvalidOperationException("The cache declaration and image transfer diverged.");
            Console.WriteLine($"PASS  {name}: {cachedAssets.Length - missing.Length} cached images, {completions} image transfers");
        }
        string[] imageHashes = layout.Assets.Where(asset => asset.IsImage).Select(asset => asset.Sha256).ToArray();
        VerifyCachedTransfer("fully cached deck", imageHashes);
        VerifyCachedTransfer("partially cached deck", imageHashes.Take(3).ToArray());

        using (var acceptance = new MemoryStream())
        {
            using (var replyWriter = new PacketWriter(acceptance))
                replyWriter.WriteAsync(PacketType.VirtualDeckResult,
                    JsonSerializer.SerializeToUtf8Bytes(new { accepted = true }),
                    PacketFlags.None, CancellationToken.None).GetAwaiter().GetResult();
            acceptance.Position = 0;
            using var acceptedReader = new PacketReader(acceptance);
            using var slowOutput = new DelayedDeckWriteStream();
            using var acceptedWriter = new PacketWriter(slowOutput);
            var acceptedTransfer = (Task)session.GetMethod("TransferDeckAssetsAsync", flags)!.Invoke(null,
                [acceptedWriter, acceptedReader, layout.Assets.Where(asset => asset.IsImage), CancellationToken.None])!;
            acceptedTransfer.GetAwaiter().GetResult();
            Console.WriteLine("PASS  activation arriving before the final write completes is not rejected");
        }

        void Reject(string name, Action<VirtualDeckAsset> mutate, string reason)
        {
            var invalid = JsonSerializer.Deserialize<VirtualDeckLayout>(JsonSerializer.Serialize(layout))!;
            VirtualDeckAsset asset = invalid.Assets.First(entry => entry.IsAudio);
            mutate(asset);
            string file = Path.Combine(fixtureRoot, name + ".json");
            File.WriteAllText(file, JsonSerializer.Serialize(invalid));
            try { load.Invoke(null, [file]); }
            catch (TargetInvocationException error) when (error.InnerException is InvalidDataException inner
                && inner.Message.Contains(asset.Id) && inner.Message.Contains(reason))
            { Console.WriteLine("PASS  reject " + name + " with the affected asset identity"); return; }
            throw new InvalidOperationException("Invalid asset was accepted or lacked a useful diagnosis: " + name);
        }
        Reject("unsupported-mime", asset => asset.Mime = "audio/unknown", "unsupported format");
        Reject("wrong-length", asset => asset.Length++, "file size");
        Reject("wrong-hash", asset => asset.Sha256 = new string('0', 64), "SHA-256");
        Reject("missing-file", asset => asset.Path = Path.Combine(fixtureRoot, "missing.mp3"), "is missing");
        foreach (string mime in new[] { "audio/wav", "audio/x-wav", "audio/mpeg", "audio/ogg",
            "audio/flac", "audio/mp4", "audio/aac", "audio/x-ms-wma" })
        {
            var audio = new VirtualDeckAsset { Mime = mime.ToUpperInvariant() };
            if (!audio.IsAudio || audio.IsImage) throw new InvalidOperationException("Unrecognized supported sound format: " + mime);
        }
        foreach (var (path, mime, art) in new[]
        {
            (@"C:\deck\deck-icons\app.png", "image/png", "appicon"),
            (@"C:\deck\deck-images\cover.jpg", "image/jpeg", "photo"),
            (@"C:\deck\deck-images\youtube.png", "image/png", "logo"),
            (@"C:\deck\deck-images\line.webp", "image/webp", "logo"),
            (@"C:\deck\deck-images\horn.mp3", "audio/mpeg", ""),
        })
        {
            if (new VirtualDeckAsset { Path = path, Mime = mime }.Art != art)
                throw new InvalidOperationException("Key image drawn at the wrong size: " + path);
        }
        if (assets.Any(asset => asset.GetProperty("art").GetString() != "logo"))
            throw new InvalidOperationException("The receiver was not told how large to draw a key image.");
        Console.WriteLine("PASS  logos draw at mark size, app icons in the icon box, photos fill the key");
        string serialized = JsonSerializer.Serialize(layout);
        if (serialized.Contains("IsImage") || serialized.Contains("IsAudio") || serialized.Contains("\"Art\""))
            throw new InvalidOperationException("Asset classification changed the saved layout format.");
        Console.WriteLine("PASS  supported audio formats and unchanged layout JSON schema");

        using var rejection = new MemoryStream();
        using (var replyWriter = new PacketWriter(rejection))
            replyWriter.WriteAsync(PacketType.VirtualDeckResult,
                JsonSerializer.SerializeToUtf8Bytes(new { accepted = false, reason = "Invalid key image cache" }),
                PacketFlags.None, CancellationToken.None).GetAwaiter().GetResult();
        rejection.Position = 0;
        using var rejectionReader = new PacketReader(rejection);
        using var rejectedOutput = new MemoryStream();
        using var rejectedWriter = new PacketWriter(rejectedOutput);
        var rejectedTransfer = (Task)session.GetMethod("TransferDeckAssetsAsync", flags)!.Invoke(null,
            [rejectedWriter, rejectionReader, layout.Assets.Where(asset => asset.IsImage), CancellationToken.None])!;
        try { rejectedTransfer.GetAwaiter().GetResult(); }
        catch (InvalidOperationException error) when (error.Message == "Invalid key image cache")
        {
            Console.WriteLine("PASS  receiver rejection is preserved during key image transfer");
            return;
        }
        throw new InvalidOperationException("The receiver rejection was masked by a transport error.");
    }

    private sealed class DeckAssetFixture : IDisposable
    {
        internal string Path { get; }
        internal string LayoutPath => System.IO.Path.Combine(Path, "layout.json");

        internal DeckAssetFixture(string output)
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(output))!,
                "asset-validation-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
            var page = new VirtualDeckPage();
            var layout = new VirtualDeckLayout { Columns = 4, Rows = 3, Pages = [page] };
            for (int index = 0; index < 11; index++)
            {
                bool image = index < 7;
                string name = (image ? "image-" : "sound-") + index;
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(name);
                string file = System.IO.Path.Combine(Path, name + (image ? ".png" : ".mp3"));
                File.WriteAllBytes(file, bytes);
                layout.Assets.Add(new VirtualDeckAsset
                {
                    Id = name,
                    DisplayName = name,
                    Mime = image ? "image/png" : "audio/mpeg",
                    Path = file,
                    Length = bytes.Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
                });
                page.Buttons.Add(new VirtualDeckButton
                {
                    Id = name,
                    Column = index % layout.Columns,
                    Row = index / layout.Columns,
                    Icon = "asset:" + name,
                });
            }
            File.WriteAllText(LayoutPath, JsonSerializer.Serialize(layout));
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private sealed class DelayedDeckEndStream : MemoryStream
    {
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            return 0;
        }
    }

    private sealed class DelayedDeckWriteStream : MemoryStream
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(1, cancellationToken).ConfigureAwait(false);
            await base.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
    }
}
