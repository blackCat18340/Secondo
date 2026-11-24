using System.Text.Json;
using ScreenBridge.Protocol;

internal static class StartupChecks
{
    internal static int Run()
    {
        foreach (var (json, expected) in new (string, ulong)[] {
            ("\"0102030405060708\"",0x0102030405060708),
            ("\"ffffffffffffffff\"",ulong.MaxValue),
            ("18446744073709551615",ulong.MaxValue),
            ("72623859790382856",0x0102030405060708), ("0",0), ("\"0\"",0),
        }) {
            using var value = JsonDocument.Parse(json);
            if (!NetworkVideoProtocol.TryReadSessionId(value.RootElement, out ulong actual) || actual != expected)
                throw new Exception($"Video session failed: {json}");
        }
        foreach (string json in new[] {"-1","1.5","18446744073709551616","true","null","{}","[]","\"not-hex\"","\"\""}) {
            using var value = JsonDocument.Parse(json);
            if (NetworkVideoProtocol.TryReadSessionId(value.RootElement, out _))
                throw new Exception($"Invalid video session accepted: {json}");
        }
        Console.WriteLine("PASS: Windows video session IDs accept hexadecimal strings and exact unsigned numbers; malformed values are rejected (15 cases).");
        return 0;
    }
}
