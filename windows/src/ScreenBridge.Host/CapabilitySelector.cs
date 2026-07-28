using System.Text.Json;

namespace ScreenBridge.Host;

internal static class CapabilitySelector
{
    internal static void Validate(
        JsonDocument capabilities,
        HostOptions options)
    {
        string mime = options.Codec == VideoCodec.Hevc
            ? "video/hevc"
            : "video/avc";
        bool decoderFound = false;

        if (capabilities.RootElement.TryGetProperty(
                "decoders",
                out JsonElement decoders))
        {
            foreach (JsonElement decoder in decoders.EnumerateArray())
            {
                if (!decoder.TryGetProperty("mime", out JsonElement decoderMime)
                    || !string.Equals(
                        decoderMime.GetString(),
                        mime,
                        StringComparison.OrdinalIgnoreCase)
                    || !decoder.TryGetProperty(
                        "hardwareAccelerated",
                        out JsonElement hardware)
                    || !hardware.GetBoolean())
                {
                    continue;
                }

                decoderFound = true;
            }
        }

        if (!decoderFound)
        {
            string codecName = options.Codec == VideoCodec.Hevc
                ? "HEVC"
                : "H.264";
            throw new InvalidOperationException(
                $"The Android device has no hardware {codecName} decoder.");
        }
    }
}
