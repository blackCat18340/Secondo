using System.Diagnostics;

namespace Secondo.Protocol;

public static class Monotonic
{
    public static long Microseconds() => Stopwatch.GetTimestamp() * 1_000_000L / Stopwatch.Frequency;
}
