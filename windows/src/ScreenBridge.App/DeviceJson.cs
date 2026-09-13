using System.Security.Cryptography;
using System.Text.Json;

namespace ScreenBridge.App;

/// <summary>
/// Reading the JSON payloads the Android app sends over the pairing, update,
/// and discovery channels. Every field is untrusted, so each accessor states
/// what it accepts and what it does when the value is missing or the wrong
/// kind.
/// </summary>
internal static class DeviceJson
{
    /// <summary>
    /// Reads one packet, converting the timeout into a
    /// <see cref="TimeoutException"/> carrying <paramref name="timeoutMessage"/>
    /// so the caller can say which exchange stalled.
    /// </summary>
    internal static async Task<Packet> ReadWithTimeoutAsync(
        PacketReader reader,
        TimeSpan timeout,
        string timeoutMessage,
        CancellationToken cancellationToken)
    {
        using var timeoutSource =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            return await reader
                .ReadAsync(timeoutSource.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(timeoutMessage);
        }
    }

    /// <summary>Empty when absent or not a string.</summary>
    internal static string OptionalString(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
    }

    /// <summary>Throws when absent, not a string, or blank.</summary>
    internal static string RequiredString(JsonElement root, string name)
    {
        string value = OptionalString(root, name);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidDataException(
                $"Android did not provide {name}.")
            : value;
    }

    /// <summary>False unless the value is literally true.</summary>
    internal static bool OptionalBoolean(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement value)
            && value.ValueKind is JsonValueKind.True;
    }

    /// <summary>Zero when absent or not a 32-bit integer.</summary>
    internal static int OptionalInt(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement value)
            && value.TryGetInt32(out int result)
                ? result
                : 0;
    }

    /// <summary>
    /// Decodes a Base64 field of exactly <paramref name="expectedLength"/>
    /// bytes, or of any length from 16 to 1024 when the expected length is
    /// zero. A wrong length is wiped before throwing, because these fields
    /// carry key material.
    /// </summary>
    internal static byte[] RequiredBase64(
        JsonElement root,
        string name,
        int expectedLength)
    {
        string encoded = RequiredString(root, name);
        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(encoded);
        }
        catch (FormatException error)
        {
            throw new InvalidDataException(
                $"Android returned invalid Base64 for {name}.",
                error);
        }
        bool acceptable = expectedLength > 0
            ? decoded.Length == expectedLength
            : decoded.Length is >= 16 and <= 1_024;
        if (!acceptable)
        {
            CryptographicOperations.ZeroMemory(decoded);
            throw new InvalidDataException(
                $"Android returned an invalid {name} length.");
        }
        return decoded;
    }
}
