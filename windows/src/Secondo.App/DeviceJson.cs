namespace Secondo.App;

internal static class DeviceJson
{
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

    internal static string OptionalString(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
    }

    internal static string RequiredString(JsonElement root, string name)
    {
        string value = OptionalString(root, name);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidDataException(
                $"Android did not provide {name}.")
            : value;
    }

    internal static bool OptionalBoolean(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement value)
            && value.ValueKind is JsonValueKind.True;
    }

    internal static int OptionalInt(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement value)
            && value.TryGetInt32(out int result)
                ? result
                : 0;
    }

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
