using Secondo.Windows;

namespace Secondo.App;

internal sealed class PairingStore
{
    private static readonly string StorePath =
        JsonStore.PathFor("pairing.json");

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
            CredentialVault.Write(
                TokenTarget(serial),
                Encoding.UTF8.GetBytes(pairingToken));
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
            CredentialVault.Delete(TokenTarget(serial));
        }
    }

    private static string TokenTarget(string serial) =>
        "Secondo.Pairing." + serial.ToLowerInvariant();

    private static PairingData Load()
    {
        StoredPairing? loaded = JsonStore.Read<StoredPairing>(StorePath);
        if (loaded == null)
        {
            return new PairingData
            {
                HostId = Guid.NewGuid().ToString("D"),
            };
        }
        var data = new PairingData { HostId = loaded.HostId };
        bool clearText = false;
        foreach ((string serial, StoredDevice device) in
                 loaded.Devices ?? new Dictionary<string, StoredDevice>())
        {
            string? token = device.PairingToken;
            if (!string.IsNullOrEmpty(token))
            {
                CredentialVault.Write(TokenTarget(serial), Encoding.UTF8.GetBytes(token));
                clearText = true;
            }
            else if (CredentialVault.Read(TokenTarget(serial)) is { } stored)
            {
                token = Encoding.UTF8.GetString(stored);
            }
            if (!string.IsNullOrEmpty(token))
            {
                data.Devices[serial] = new TrustedAndroidDevice(
                    device.DeviceId,
                    device.DeviceName,
                    token);
            }
        }
        if (clearText)
        {
            Write(data);
        }
        return data;
    }

    private void Save() => Write(_data);

    private static void Write(PairingData data)
    {
        JsonStore.Write(StorePath, new StoredPairing
        {
            HostId = data.HostId,
            Devices = data.Devices.ToDictionary(
                pair => pair.Key,
                pair => new StoredDevice(pair.Value.DeviceId, pair.Value.DeviceName),
                StringComparer.OrdinalIgnoreCase),
        });
    }

    private sealed class PairingData
    {
        public string HostId { get; set; } = string.Empty;

        public Dictionary<string, TrustedAndroidDevice> Devices { get; } =
            new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class StoredPairing
    {
        public string HostId { get; set; } = string.Empty;

        public Dictionary<string, StoredDevice>? Devices { get; set; }
    }

    private sealed record StoredDevice(
        string DeviceId,
        string DeviceName,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string? PairingToken = null);
}

internal sealed record TrustedAndroidDevice(
    string DeviceId,
    string DeviceName,
    string PairingToken);
