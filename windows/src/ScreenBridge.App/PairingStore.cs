using System.IO;
using System.Text.Json;

namespace ScreenBridge.App;

internal sealed class PairingStore
{
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScreenBridge",
        "pairing.json");

    private readonly object _gate = new();
    private PairingData _data;

    internal PairingStore()
    {
        _data = Load();
        if (!Guid.TryParse(_data.HostId, out _))
        {
            _data.HostId = Guid.NewGuid().ToString("D");
            Save();
        }
    }

    internal string HostId
    {
        get
        {
            lock (_gate)
            {
                return _data.HostId;
            }
        }
    }

    internal TrustedAndroidDevice? Find(string serial)
    {
        lock (_gate)
        {
            return _data.Devices.TryGetValue(
                serial,
                out TrustedAndroidDevice? device)
                ? device
                : null;
        }
    }

    internal TrustedAndroidDevice? FindByDeviceId(string deviceId)
    {
        lock (_gate)
        {
            return _data.Devices.Values.FirstOrDefault(device =>
                device.DeviceId.Equals(
                    deviceId,
                    StringComparison.OrdinalIgnoreCase));
        }
    }

    internal void Remember(
        string serial,
        string deviceId,
        string deviceName,
        string pairingToken)
    {
        lock (_gate)
        {
            _data.Devices[serial] = new TrustedAndroidDevice(
                deviceId,
                deviceName,
                pairingToken);
            Save();
        }
    }

    internal void Forget(string serial)
    {
        lock (_gate)
        {
            if (_data.Devices.Remove(serial))
            {
                Save();
            }
        }
    }

    private static PairingData Load()
    {
        try
        {
            if (File.Exists(StorePath))
            {
                string json = File.ReadAllText(StorePath);
                PairingData? loaded =
                    JsonSerializer.Deserialize<PairingData>(json);
                if (loaded != null)
                {
                    loaded.Devices ??=
                        new Dictionary<string, TrustedAndroidDevice>();
                    loaded.Devices = new Dictionary<
                        string,
                        TrustedAndroidDevice>(
                        loaded.Devices,
                        StringComparer.OrdinalIgnoreCase);
                    return loaded;
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        catch (JsonException)
        {
        }
        return new PairingData
        {
            HostId = Guid.NewGuid().ToString("D"),
        };
    }

    private void Save()
    {
        string? directory = Path.GetDirectoryName(StorePath);
        if (directory == null)
        {
            throw new InvalidOperationException(
                "無法建立 ScreenBridge 配對資料路徑。");
        }
        Directory.CreateDirectory(directory);
        string temporaryPath = StorePath + ".tmp";
        string json = JsonSerializer.Serialize(
            _data,
            new JsonSerializerOptions
            {
                WriteIndented = true,
            });
        File.WriteAllText(temporaryPath, json);
        File.Move(temporaryPath, StorePath, overwrite: true);
    }

    private sealed class PairingData
    {
        public PairingData()
        {
        }

        public string HostId { get; set; } = string.Empty;

        public Dictionary<string, TrustedAndroidDevice> Devices { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);
    }
}

internal sealed record TrustedAndroidDevice(
    string DeviceId,
    string DeviceName,
    string PairingToken);
