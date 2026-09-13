namespace ScreenBridge.App;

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
        PairingData? loaded = JsonStore.Read<PairingData>(StorePath);
        if (loaded == null)
        {
            return new PairingData
            {
                HostId = Guid.NewGuid().ToString("D"),
            };
        }
        // Serials arrive with inconsistent casing, so the lookup is rebuilt
        // case-insensitively on every load.
        loaded.Devices = new Dictionary<string, TrustedAndroidDevice>(
            loaded.Devices ?? new Dictionary<string, TrustedAndroidDevice>(),
            StringComparer.OrdinalIgnoreCase);
        return loaded;
    }

    private void Save()
    {
        JsonStore.Write(StorePath, _data);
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
