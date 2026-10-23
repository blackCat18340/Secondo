using Microsoft.Win32;
using NAudio.CoreAudioApi;
using ScreenBridge.Audio;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenBridge.AudioAgent;

/// <summary>Repairs only our CLSID membership; never replaces a driver or a device.</summary>
internal sealed class ApoAttachment
{
    internal const string Clsid = "{974E8C7F-1B61-4352-AE25-0B2940BC6BE4}";
    private const string CaptureRoot = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\";
    private const string EndpointPrefix = "{0.0.1.00000000}.";
    private const string ComRoot = @"SOFTWARE\Classes\CLSID\" + Clsid;
    private const string ApoRoot = @"SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\" + Clsid;
    internal const string StreamSingle = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},5";
    internal const string StreamComposite = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},13";
    internal const string StreamModes = "{d3993a3f-99c2-4402-b5ec-a92a0367664b},5";
    internal const string Single = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},7";
    internal const string Composite = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},15";
    internal const string Modes = "{d3993a3f-99c2-4402-b5ec-a92a0367664b},7";
    private static readonly string[][] Slots = [[StreamSingle, StreamComposite, StreamModes], [Single, Composite, Modes]];
    internal static readonly string[] Keys = [.. Slots.SelectMany(slot => slot)];
    private static readonly string[] SupportedModes = ["{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}", "{98951333-B9CD-48B1-A0A3-FF40682D73F7}", "{9E90EA20-B493-4FD1-A1A8-7E1361A956CF}"];
    private readonly string _dll = Path.Combine(AppContext.BaseDirectory, "ScreenBridge.MicApo.dll");
    private readonly string _statePath;
    private readonly object _gate = new();
    private State _state;
    private string _endpointName = "";
    private string _endpointId = "";
    private string? _error;
    private bool _attached;
    private int _repairs;

    internal ApoAttachment()
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ScreenBridge", "Audio");
        Directory.CreateDirectory(folder);
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The audio state directory must not be a link.");
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        foreach (string sid in new[] { "S-1-5-18", "S-1-5-32-544" })
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(folder).SetAccessControl(security);
        _statePath = Path.Combine(folder, "attachment.json");
        _state = File.Exists(_statePath)
            ? JsonSerializer.Deserialize<State>(File.ReadAllText(_statePath)) ?? throw new InvalidDataException("Missing audio recovery state.")
            : new State();
    }

    internal ApoAudioStatus Status(InjectionTimeline timeline)
    {
        lock (_gate) return new(true, _attached, _endpointId, _endpointName, _error, _repairs, timeline.Produced, timeline.Consumed);
    }

    internal void Configure(string endpointId)
    {
        if (endpointId.Length > 256 || endpointId.Length != 0 && !ValidEndpoint(endpointId))
            throw new InvalidDataException("Invalid original microphone endpoint.");
        lock (_gate)
        {
            // Validate before detaching the working microphone. An unplug
            // between opening a picker and applying it must not discard it.
            using (var enumerator = new MMDeviceEnumerator())
            using (MMDevice requested = endpointId.Length == 0
                ? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console)
                : enumerator.GetDevice(endpointId))
            {
                if (requested.State != DeviceState.Active)
                    throw new InvalidOperationException("The requested original microphone is unavailable.");
            }
            if (_state.PreferredEndpoint != endpointId)
            {
                DetachEntries();
                _state.PreferredEndpoint = endpointId;
                _state.MediaIdentity = "";
                Save();
            }
            MaintainCore();
        }
    }

    internal void Maintain()
    {
        lock (_gate)
        {
            try { MaintainCore(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidOperationException)
            { _attached = false; _error = error.Message; }
        }
    }

    private void MaintainCore()
    {
        EnsureRegistration();
        using var enumerator = new MMDeviceEnumerator();
        string defaultId = "";
        try { using MMDevice device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console); defaultId = device.ID; }
        catch (System.Runtime.InteropServices.COMException) { }
        var candidates = new List<Capture>();
        foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (device)
            {
                if (!ValidEndpoint(device.ID)) continue;
                string guid = device.ID[EndpointPrefix.Length..];
                using RegistryKey? properties = Registry.LocalMachine.OpenSubKey(CaptureRoot + guid + @"\Properties");
                string media = properties?.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},2") as string ?? "";
                candidates.Add(new(device.ID, device.FriendlyName, media));
            }
        }
        Capture? target = candidates.FirstOrDefault(value => value.Id.Equals(_state.PreferredEndpoint, StringComparison.OrdinalIgnoreCase));
        if (target is null && _state.PreferredEndpoint.Length != 0 && _state.MediaIdentity.Length != 0)
            target = candidates.FirstOrDefault(value => value.Media.Equals(_state.MediaIdentity, StringComparison.OrdinalIgnoreCase));
        if (target is null && _state.PreferredEndpoint.Length == 0)
            target = candidates.FirstOrDefault(value => value.Id.Equals(defaultId, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            _attached = false;
            _error = "The original microphone is unavailable. Its Windows or voice-app selection has not been changed.";
            return;
        }
        if (_state.MediaIdentity.Length == 0 && target.Media.Length != 0) { _state.MediaIdentity = target.Media; Save(); }
        if (_state.Entries.Any(value => value.EndpointId != target.Id)) DetachEntries();
        // Complete the old journal's rollback before recording an EFX apply.
        // A service interruption between these steps can leave pass-through,
        // but cannot lose the SFX rollback or enable both injection stages.
        if (_state.Entries.Any(entry => Owns(entry.Applied, Slots[0]))) DetachEntries();
        string guidPart = target.Id[EndpointPrefix.Length..];
        using RegistryKey fx = OpenFx(guidPart)
            ?? throw new InvalidOperationException("The original microphone has no effects property store.");
        using RegistryKey? endpointProperties = Registry.LocalMachine.OpenSubKey(CaptureRoot + guidPart + @"\Properties");
        if (Convert.ToInt32(endpointProperties?.GetValue("{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5")
            ?? fx.GetValue("{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5") ?? 0) != 0)
        {
            _attached = false;
            _error = "Windows has disabled microphone audio enhancements. Soundboard injection is unavailable until enhancements are enabled.";
            return;
        }
        Entry? entry = _state.Entries.FirstOrDefault(value => value.EndpointId == target.Id);
        if (entry is null)
        {
            entry = new Entry { EndpointId = target.Id, Original = Keys.ToDictionary(key => key, key => Read(fx, key)) };
            _state.Entries.Add(entry);
        }
        var current = Keys.ToDictionary(key => key, key => Read(fx, key));
        entry.Applied = PlanAttachment(entry, current);
        bool changed = false;
        foreach (string key in Keys)
            if (!Equal(current[key], entry.Applied[key])) changed = true;
        if (changed)
        {
            Save(); // Recovery information reaches disk before any registry mutation.
            foreach (string key in Keys) if (!Equal(current[key], entry.Applied[key])) Write(fx, key, entry.Applied[key]);
        }
        if (changed) _repairs++;
        _endpointId = target.Id;
        _endpointName = target.Name;
        _attached = true;
        _error = null;
    }

    internal void Detach()
    {
        lock (_gate)
        {
            DetachEntries();
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(ComRoot + @"\InprocServer32");
            string? registered = key?.GetValue("") as string;
            if (registered is not null && !Path.GetFullPath(registered).Equals(Path.GetFullPath(_dll), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Another installer owns the APO registration; it was preserved.");
            Registry.LocalMachine.DeleteSubKeyTree(ComRoot, false);
            Registry.LocalMachine.DeleteSubKeyTree(ApoRoot, false);
            _attached = false;
        }
    }

    private void DetachEntries()
    {
        foreach (Entry entry in _state.Entries)
        {
            if (!ValidEndpoint(entry.EndpointId)) throw new InvalidDataException("Invalid endpoint in audio recovery state.");
            using RegistryKey? fx = OpenFx(entry.EndpointId[EndpointPrefix.Length..]);
            if (fx is null) continue;
            var current = Keys.ToDictionary(key => key, key => Read(fx, key));
            Dictionary<string, RegValue> restored = PlanDetachment(entry, current);
            foreach (string key in Keys) if (!Equal(current[key], restored[key])) Write(fx, key, restored[key]);
        }
        _state.Entries.Clear();
        Save();
    }

    private void EnsureRegistration()
    {
        if (!File.Exists(_dll)) throw new FileNotFoundException("The microphone APO is missing from ScreenBridge Setup.", _dll);
        using (RegistryKey? existing = Registry.LocalMachine.OpenSubKey(ComRoot + @"\InprocServer32"))
        {
            if (existing?.GetValue("") is string value && !Path.GetFullPath(value).Equals(Path.GetFullPath(_dll), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("A different installation owns the microphone APO CLSID.");
        }
        using (RegistryKey key = Registry.LocalMachine.CreateSubKey(ComRoot + @"\InprocServer32"))
        { key.SetValue("", _dll); key.SetValue("ThreadingModel", "Both"); }
        using RegistryKey apo = Registry.LocalMachine.CreateSubKey(ApoRoot);
        apo.SetValue("FriendlyName", "ScreenBridge microphone soundboard");
        apo.SetValue("Copyright", "ScreenBridge");
        foreach (string name in new[] { "MajorVersion", "MinorVersion", "MinInputConnections", "MaxInputConnections", "MinOutputConnections", "MaxOutputConnections" })
            apo.SetValue(name, name == "MinorVersion" ? 0 : 1, RegistryValueKind.DWord);
        apo.SetValue("Flags", 15, RegistryValueKind.DWord);
        apo.SetValue("MaxInstances", -1, RegistryValueKind.DWord);
        string[] interfaces = ["{FD7F2B29-24D0-4B5C-B177-592C39F9CA10}", "{9E1D6A6D-DDBC-4E95-A4C7-AD64BA37846C}", "{0E5ED805-ABA6-49C3-8F9A-2B8C889C4FA8}", "{BAFE99D2-7436-44CE-9E0E-4D89AFBFFF56}"];
        apo.SetValue("NumAPOInterfaces", interfaces.Length, RegistryValueKind.DWord);
        for (int i = 0; i < interfaces.Length; ++i) apo.SetValue("APOInterface" + i, interfaces[i]);
    }

    internal static Dictionary<string, RegValue> PlanAttachment(Entry entry, Dictionary<string, RegValue> current)
    {
        foreach (string[] slot in Slots)
        {
            // Older journals contain only SFX keys. Snapshot the EFX store
            // before migrating, and adopt a fresh baseline after driver reset.
            bool reset = !Owns(current, slot) && (Owns(entry.Applied, slot) || slot == Slots[0]);
            foreach (string key in slot)
                if (reset || !entry.Original.ContainsKey(key)) entry.Original[key] = current[key];
        }
        // RAW clients skip SFX. Inject once at EFX, before Windows fans out
        // capture to default, communications and RAW clients. Retire our old
        // SFX membership while preserving the manufacturer's effects.
        Dictionary<string, RegValue> desired = PlanDetachment(entry, current, [Slots[0]]);
        var classes = current[Composite].Data.Where(value => !value.Equals(Clsid, StringComparison.OrdinalIgnoreCase)).ToList();
        if (classes.Count == 0 && current[Single].Data.FirstOrDefault() is { Length: > 0 } single
            && single != Guid.Empty.ToString("B") && !single.Equals(Clsid, StringComparison.OrdinalIgnoreCase)) classes.Add(single);
        classes.Add(Clsid);
        var modes = current[Modes].Data.ToList();
        foreach (string mode in SupportedModes) if (!modes.Contains(mode, StringComparer.OrdinalIgnoreCase)) modes.Add(mode);
        desired[Single] = current[Single].Exists ? current[Single] : new(true, "String", [Clsid]);
        desired[Composite] = new(true, "MultiString", [.. classes]);
        desired[Modes] = new(true, "MultiString", [.. modes]);
        return desired;
    }

    internal static Dictionary<string, RegValue> PlanDetachment(Entry entry, Dictionary<string, RegValue> current)
        => PlanDetachment(entry, current, Slots);

    private static Dictionary<string, RegValue> PlanDetachment(Entry entry, Dictionary<string, RegValue> current, string[][] slots)
    {
        var restored = new Dictionary<string, RegValue>(current);
        foreach (string[] slot in slots)
        {
            bool foreignChange = slot.Any(key => entry.Applied.TryGetValue(key, out RegValue? applied) && !Equal(current[key], applied));
            bool foreignEffect = slot.Take(2).Any(key => current[key].Data.Any(value => value.Length != 0
                && value != Guid.Empty.ToString("B") && !value.Equals(Clsid, StringComparison.OrdinalIgnoreCase)));
            foreach (string key in slot)
            {
                if (key == slot[2] && foreignChange && foreignEffect) continue;
                if (entry.Applied.TryGetValue(key, out RegValue? applied) && Equal(current[key], applied)
                    && entry.Original.TryGetValue(key, out RegValue? original)) restored[key] = original;
                else if (key != slot[2] && current[key].Data.Contains(Clsid, StringComparer.OrdinalIgnoreCase))
                {
                    string[] remaining = current[key].Data.Where(value => !value.Equals(Clsid, StringComparison.OrdinalIgnoreCase)).ToArray();
                    restored[key] = remaining.Length == 0 ? new(false, "String", []) : current[key] with { Data = remaining };
                }
            }
        }
        return restored;
    }

    private static bool Owns(Dictionary<string, RegValue> values, string[] slot)
        => slot.Take(2).Any(key => values.TryGetValue(key, out RegValue? value) && value.Data.Contains(Clsid, StringComparer.OrdinalIgnoreCase));

    private void Save()
    {
        string temporary = _statePath + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        { JsonSerializer.Serialize(stream, _state, new JsonSerializerOptions { WriteIndented = true }); stream.Flush(true); }
        File.Move(temporary, _statePath, true);
    }

    private static bool ValidEndpoint(string id) => Regex.IsMatch(id, @"^\{0\.0\.1\.00000000\}\.\{[0-9a-fA-F-]{36}\}$");
    private static RegistryKey? OpenFx(string guid) => Registry.LocalMachine.OpenSubKey(CaptureRoot + guid + @"\FxProperties",
        RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.QueryValues | RegistryRights.SetValue | RegistryRights.ReadPermissions);
    private static RegValue Read(RegistryKey key, string name) => key.GetValue(name) switch
    {
        null => new(false, "String", []),
        string text => new(true, "String", [text]),
        string[] list => new(true, "MultiString", list),
        _ => throw new InvalidDataException("Unexpected microphone effect property type: " + name),
    };
    private static bool Equal(RegValue left, RegValue right) => left.Exists == right.Exists && left.Kind == right.Kind && left.Data.SequenceEqual(right.Data);
    private static void Write(RegistryKey key, string name, RegValue value)
    {
        if (!value.Exists) key.DeleteValue(name, false);
        else if (value.Kind == "MultiString") key.SetValue(name, value.Data, RegistryValueKind.MultiString);
        else key.SetValue(name, value.Data.FirstOrDefault() ?? "", RegistryValueKind.String);
    }
    private sealed record Capture(string Id, string Name, string Media);
    public sealed record RegValue(bool Exists, string Kind, string[] Data);
    public sealed class Entry { public string EndpointId { get; set; } = ""; public Dictionary<string, RegValue> Original { get; set; } = []; public Dictionary<string, RegValue> Applied { get; set; } = []; }
    public sealed class State { public string PreferredEndpoint { get; set; } = ""; public string MediaIdentity { get; set; } = ""; public List<Entry> Entries { get; set; } = []; }
}
