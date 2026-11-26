using System.Diagnostics;

namespace ScreenBridge.Protocol;

/// <summary>The clock the wire timestamps and the host's latency figures share.</summary>
public static class Monotonic
{
    public static long Microseconds() => Stopwatch.GetTimestamp() * 1_000_000L / Stopwatch.Frequency;
}
