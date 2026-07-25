using System.Text.Json;

namespace ScreenBridge.Host;

internal static class CapabilitySelector
{
    internal static void Validate(
        JsonDocument capabilities,
        HostOptions options)
    {
        _ = options;
        const string Mime = "video/avc";
        bool decoderFound = false;

        if (capabilities.RootElement.TryGetProperty(
                "decoders",
                out JsonElement decoders))
        {
            foreach (JsonElement decoder in decoders.EnumerateArray())
            {
                if (!decoder.TryGetProperty("mime", out JsonElement decoderMime)
                    || decoderMime.GetString() != Mime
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
            throw new InvalidOperationException(
                "The Android device has no hardware H.264 decoder.");
        }
    }
}
