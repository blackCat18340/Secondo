using System.Text.Json;
using ScreenBridge.AudioAgent;
using RegValue = ScreenBridge.AudioAgent.ApoAttachment.RegValue;

internal static class ApoRegistrationChecks
{
    private const string Foreign = "{11111111-1111-1111-1111-111111111111}";
    private const string NewForeign = "{22222222-2222-2222-2222-222222222222}";
    private const string DefaultMode = "{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}";
    private const string RawMode = "{9E90EA20-B493-4FD1-A1A8-7E1361A956CF}";

    internal static void Run()
    {
        var empty = Empty();
        var fresh = new ApoAttachment.Entry();
        fresh.Applied = ApoAttachment.PlanAttachment(fresh, empty);
        Check(!Contains(fresh.Applied, ApoAttachment.StreamSingle) && !Contains(fresh.Applied, ApoAttachment.StreamComposite)
            && fresh.Applied[ApoAttachment.Composite].Data.SequenceEqual([ApoAttachment.Clsid])
            && fresh.Applied[ApoAttachment.Modes].Data.Contains(RawMode),
            "Fresh attachment injects once at EFX for RAW and processed capture");
        Check(Same(ApoAttachment.PlanDetachment(fresh, fresh.Applied), empty),
            "Fresh EFX removal restores every property and value kind exactly");

        var original = Empty();
        original[ApoAttachment.StreamSingle] = Text(Foreign);
        original[ApoAttachment.StreamModes] = List(DefaultMode);
        original[ApoAttachment.Single] = Text(NewForeign);
        original[ApoAttachment.Modes] = List(RawMode);
        var old = new ApoAttachment.Entry
        {
            Original = original.Where(pair => pair.Key is ApoAttachment.StreamSingle or ApoAttachment.StreamComposite or ApoAttachment.StreamModes)
                .ToDictionary(pair => pair.Key, pair => pair.Value),
            Applied = new()
            {
                [ApoAttachment.StreamSingle] = Text(Foreign),
                [ApoAttachment.StreamComposite] = List(Foreign, ApoAttachment.Clsid),
                [ApoAttachment.StreamModes] = List(DefaultMode, "{98951333-B9CD-48B1-A0A3-FF40682D73F7}"),
            },
        };
        var installedOld = new Dictionary<string, RegValue>(original);
        foreach (var pair in old.Applied) installedOld[pair.Key] = pair.Value;
        // Exercise a persisted SFX-only journal, not just a new object.
        old = JsonSerializer.Deserialize<ApoAttachment.Entry>(JsonSerializer.Serialize(old))!;
        old.Applied = ApoAttachment.PlanAttachment(old, installedOld);
        Check(SameValue(old.Applied[ApoAttachment.StreamSingle], original[ApoAttachment.StreamSingle])
            && !old.Applied[ApoAttachment.StreamComposite].Exists
            && old.Applied[ApoAttachment.StreamModes].Data.SequenceEqual([DefaultMode])
            && old.Applied[ApoAttachment.Composite].Data.SequenceEqual([NewForeign, ApoAttachment.Clsid]),
            "SFX journal migration preserves manufacturer effects and removes duplicate injection");
        Check(old.Original.Count == ApoAttachment.Keys.Length && Same(ApoAttachment.PlanDetachment(old, old.Applied), original),
            "Migration captures previously unjournaled EFX properties and fully restores them");
        Check(Same(ApoAttachment.PlanAttachment(old, old.Applied), old.Applied),
            "Repeated maintenance does not duplicate effects or change modes");

        var later = new Dictionary<string, RegValue>(old.Applied)
        {
            [ApoAttachment.Composite] = List(NewForeign, ApoAttachment.Clsid, Foreign),
            [ApoAttachment.Modes] = List(RawMode, DefaultMode, Foreign),
        };
        var removed = ApoAttachment.PlanDetachment(old, later);
        Check(removed[ApoAttachment.Composite].Data.SequenceEqual([NewForeign, Foreign])
            && SameValue(removed[ApoAttachment.Modes], later[ApoAttachment.Modes])
            && !Contains(removed, ApoAttachment.Single),
            "Removal preserves effects and shared modes added by another installer");

        var refreshed = Empty();
        refreshed[ApoAttachment.Single] = Text(Foreign);
        refreshed[ApoAttachment.Composite] = List(Foreign);
        refreshed[ApoAttachment.Modes] = List(DefaultMode);
        old.Applied = ApoAttachment.PlanAttachment(old, refreshed);
        Check(Same(ApoAttachment.PlanDetachment(old, old.Applied), refreshed),
            "Driver refresh becomes the new rollback baseline instead of reviving stale effects");

        var interrupted = Empty();
        interrupted[ApoAttachment.Single] = fresh.Applied[ApoAttachment.Single];
        Check(Same(ApoAttachment.PlanDetachment(fresh, interrupted), empty),
            "Removal recovers an interrupted EFX apply with only the single property written");

        var legacy = new ApoAttachment.Entry
        {
            Original = new() { [ApoAttachment.StreamSingle] = Text(Foreign) },
            Applied = new() { [ApoAttachment.StreamSingle] = Text(ApoAttachment.Clsid) },
        };
        var legacyStore = new Dictionary<string, RegValue>(original) { [ApoAttachment.StreamSingle] = Text(ApoAttachment.Clsid) };
        Check(Same(ApoAttachment.PlanDetachment(legacy, legacyStore), original),
            "Detaching an old journal before upgrade leaves unowned EFX values untouched");

        var resetLegacy = Empty();
        resetLegacy[ApoAttachment.StreamSingle] = Text(NewForeign);
        legacy.Applied = ApoAttachment.PlanAttachment(legacy, resetLegacy);
        Check(Same(ApoAttachment.PlanDetachment(legacy, legacy.Applied), resetLegacy),
            "A replaced legacy driver store is preserved during migration and removal");
    }

    private static Dictionary<string, RegValue> Empty() => ApoAttachment.Keys.ToDictionary(key => key, _ => new RegValue(false, "String", []));
    private static RegValue Text(string value) => new(true, "String", [value]);
    private static RegValue List(params string[] values) => new(true, "MultiString", values);
    private static bool Contains(Dictionary<string, RegValue> values, string key) => values[key].Data.Contains(ApoAttachment.Clsid, StringComparer.OrdinalIgnoreCase);
    private static bool Same(Dictionary<string, RegValue> left, Dictionary<string, RegValue> right) => left.Count == right.Count
        && left.All(pair => right.TryGetValue(pair.Key, out RegValue? value) && SameValue(pair.Value, value));
    private static bool SameValue(RegValue left, RegValue right) => left.Exists == right.Exists && left.Kind == right.Kind && left.Data.SequenceEqual(right.Data);
    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine("PASS: " + description);
    }
}
