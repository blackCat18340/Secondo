using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Secondo.App;

namespace Secondo.DeckPreview;

internal static partial class Program
{
    private static int CheckSettingsStore()
    {
        int checks = 0;
        int failures = 0;

        void Check(string what, bool ok, string detail = "")
        {
            checks++;
            if (!ok) failures++;
            Console.WriteLine("  {0}  {1}{2}", ok ? "PASS" : "FAIL", what,
                ok || detail.Length == 0 ? string.Empty : "   <- " + detail);
        }

        string folder = Path.Combine(Path.GetTempPath(), "secondo-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "settings.json");
            string[] Kept() => Directory.GetFiles(folder, "settings.json.unusable-*");

            File.WriteAllText(path, "{ not json");
            Check("a corrupt file reads as absent", JsonStore.Read<Sample>(path) == null);
            JsonStore.Write(path, new Sample { Value = 1 });
            Check("writing after a bad read keeps the old file beside the new one",
                Kept().Length == 1 && File.ReadAllText(Kept()[0]) == "{ not json",
                string.Join(", ", Kept()));
            Check("the new settings are written", JsonStore.Read<Sample>(path)?.Value == 1);

            JsonStore.Write(path, new Sample { Value = 2 });
            Check("a file that read fine is simply replaced",
                Kept().Length == 1 && JsonStore.Read<Sample>(path)?.Value == 2);

            JsonStore.Reject(path, "format version 99");
            JsonStore.Write(path, new Sample { Value = 3 });
            Check("a file in a format the store refused is kept too",
                Kept().Length == 2 && JsonStore.Read<Sample>(path)?.Value == 3,
                string.Join(", ", Kept()));
            Check("no temporary file is left behind", !File.Exists(path + ".tmp"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        Type pairing = typeof(PairingStore).GetNestedType("StoredPairing", BindingFlags.NonPublic)!;
        Type device = typeof(PairingStore).GetNestedType("StoredDevice", BindingFlags.NonPublic)!;
        const string Legacy = """{"HostId":"h","Devices":{"R58N":{"DeviceId":"d","DeviceName":"A71","PairingToken":"secret"}}}""";
        object read = JsonSerializer.Deserialize(Legacy, pairing)!;
        IDictionary devices = (IDictionary)pairing.GetProperty("Devices")!.GetValue(read)!;
        object? legacy = devices["R58N"];
        Check("a 1.0.0 pairing file still reads, token and all",
            legacy != null && (string?)device.GetProperty("PairingToken")!.GetValue(legacy) == "secret");
        object rewritten = Activator.CreateInstance(device, "d", "A71", null)!;
        string written = JsonSerializer.Serialize(rewritten, device);
        Check("a device is written back without its token",
            !written.Contains("PairingToken", StringComparison.Ordinal) && written.Contains("A71", StringComparison.Ordinal),
            written);

        Console.WriteLine("{0} checks, {1} failed", checks, failures);
        return failures == 0 ? 0 : 1;
    }

    private sealed class Sample
    {
        public int Value { get; set; }
    }
}
