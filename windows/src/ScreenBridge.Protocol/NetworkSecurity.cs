using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace ScreenBridge.Protocol;

public static class NetworkSecurity
{
    public const string PairingScheme = "sb-ecdh-p256-aes256-gcm-v2";
    public const string SessionScheme = "sb-psk-aes256-gcm-v2";
    public const int NonceSize = 32;
    public const int KeySize = 32;
    public const int GcmNonceSize = 12;
    public const int GcmTagSize = 16;

    private static readonly byte[] HostProofLabel =
        Encoding.UTF8.GetBytes("ScreenBridge host proof v2\n");
    private static readonly byte[] DeviceProofLabel =
        Encoding.UTF8.GetBytes("ScreenBridge device proof v2\n");
    private static readonly byte[] PairingTranscriptLabel =
        Encoding.UTF8.GetBytes("ScreenBridge pairing v2\n");
    private static readonly byte[] SessionTranscriptLabel =
        Encoding.UTF8.GetBytes("ScreenBridge session v2\n");

    public static byte[] CreateNonce()
    {
        return RandomNumberGenerator.GetBytes(NonceSize);
    }

    public static byte[] DecodePairingToken(string token)
    {
        try
        {
            byte[] decoded = Convert.FromBase64String(token);
            if (decoded.Length != KeySize)
            {
                throw new InvalidDataException(
                    "The ScreenBridge pairing token has an invalid length.");
            }
            return decoded;
        }
        catch (FormatException error)
        {
            throw new InvalidDataException(
                "The ScreenBridge pairing token is not valid Base64.",
                error);
        }
    }

    public static byte[] ComputeHostProof(
        ReadOnlySpan<byte> pairingToken,
        string hostId,
        ReadOnlySpan<byte> hostNonce)
    {
        byte[] message = Join(
            HostProofLabel,
            Utf8Line(hostId),
            Utf8Line(Convert.ToBase64String(hostNonce)));
        return HMACSHA256.HashData(pairingToken, message);
    }

    public static byte[] ComputeDeviceProof(
        ReadOnlySpan<byte> pairingToken,
        string hostId,
        string deviceId,
        ReadOnlySpan<byte> hostNonce,
        ReadOnlySpan<byte> deviceNonce)
    {
        byte[] transcript = BuildSessionTranscript(
            hostId,
            deviceId,
            hostNonce,
            deviceNonce);
        return HMACSHA256.HashData(
            pairingToken,
            Join(DeviceProofLabel, transcript));
    }

    public static NetworkSessionKeys DeriveSessionKeys(
        ReadOnlySpan<byte> pairingToken,
        string hostId,
        string deviceId,
        ReadOnlySpan<byte> hostNonce,
        ReadOnlySpan<byte> deviceNonce)
    {
        byte[] transcript = BuildSessionTranscript(
            hostId,
            deviceId,
            hostNonce,
            deviceNonce);
        byte[] salt = SHA256.HashData(transcript);
        byte[] pseudoRandomKey = HMACSHA256.HashData(
            salt,
            pairingToken);
        try
        {
            return new NetworkSessionKeys(
                HkdfExpand(
                    pseudoRandomKey,
                    "ScreenBridge host to device control v2",
                    KeySize),
                HkdfExpand(
                    pseudoRandomKey,
                    "ScreenBridge device to host control v2",
                    KeySize),
                HkdfExpand(
                    pseudoRandomKey,
                    "ScreenBridge video v2",
                    KeySize));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pseudoRandomKey);
        }
    }

    public static byte[] BuildPairingTranscript(
        string hostId,
        string deviceId,
        ReadOnlySpan<byte> hostNonce,
        ReadOnlySpan<byte> hostPublicKey,
        ReadOnlySpan<byte> deviceNonce,
        ReadOnlySpan<byte> devicePublicKey)
    {
        return Join(
            PairingTranscriptLabel,
            Utf8Line(hostId),
            Utf8Line(deviceId),
            Utf8Line(Convert.ToBase64String(hostNonce)),
            Utf8Line(Convert.ToBase64String(hostPublicKey)),
            Utf8Line(Convert.ToBase64String(deviceNonce)),
            Encoding.UTF8.GetBytes(
                Convert.ToBase64String(devicePublicKey)));
    }

    public static NetworkPairingKeys DerivePairingKeys(
        ReadOnlySpan<byte> sharedSecret,
        ReadOnlySpan<byte> transcript)
    {
        byte[] salt = SHA256.HashData(transcript);
        byte[] pseudoRandomKey = HMACSHA256.HashData(
            salt,
            sharedSecret);
        try
        {
            return new NetworkPairingKeys(
                HkdfExpand(
                    pseudoRandomKey,
                    "ScreenBridge pairing code v2",
                    KeySize),
                HkdfExpand(
                    pseudoRandomKey,
                    "ScreenBridge pairing confirm v2",
                    KeySize),
                HkdfExpand(
                    pseudoRandomKey,
                    "ScreenBridge pairing token v2",
                    KeySize),
                HkdfExpand(
                    pseudoRandomKey,
                    "ScreenBridge pairing result v2",
                    KeySize));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pseudoRandomKey);
        }
    }

    public static string ComputePairingCode(
        ReadOnlySpan<byte> codeKey,
        ReadOnlySpan<byte> transcript)
    {
        byte[] digest = HMACSHA256.HashData(codeKey, transcript);
        uint value = BinaryPrimitives.ReadUInt32BigEndian(digest);
        return (value % 1_000_000).ToString("D6");
    }

    public static byte[] ComputePairingConfirmation(
        ReadOnlySpan<byte> confirmationKey,
        ReadOnlySpan<byte> transcript)
    {
        return HMACSHA256.HashData(confirmationKey, transcript);
    }

    public static byte[] ComputePairingResultProof(
        ReadOnlySpan<byte> resultKey,
        ReadOnlySpan<byte> transcript,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> encryptedToken)
    {
        return HMACSHA256.HashData(
            resultKey,
            Join(
                transcript.ToArray(),
                nonce.ToArray(),
                encryptedToken.ToArray()));
    }

    public static byte[] EncryptPairingToken(
        ReadOnlySpan<byte> tokenKey,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> transcript,
        ReadOnlySpan<byte> pairingToken)
    {
        if (nonce.Length != GcmNonceSize)
        {
            throw new ArgumentException(
                "AES-GCM requires a 12-byte nonce.",
                nameof(nonce));
        }
        byte[] result = new byte[pairingToken.Length + GcmTagSize];
        using var cipher = new AesGcm(tokenKey, GcmTagSize);
        cipher.Encrypt(
            nonce,
            pairingToken,
            result.AsSpan(0, pairingToken.Length),
            result.AsSpan(pairingToken.Length, GcmTagSize),
            transcript);
        return result;
    }

    public static byte[] DecryptPairingToken(
        ReadOnlySpan<byte> tokenKey,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> transcript,
        ReadOnlySpan<byte> encryptedToken)
    {
        if (nonce.Length != GcmNonceSize
            || encryptedToken.Length < GcmTagSize)
        {
            throw new InvalidDataException(
                "The encrypted pairing token is malformed.");
        }
        int plaintextLength = encryptedToken.Length - GcmTagSize;
        byte[] plaintext = new byte[plaintextLength];
        using var cipher = new AesGcm(tokenKey, GcmTagSize);
        try
        {
            cipher.Decrypt(
                nonce,
                encryptedToken[..plaintextLength],
                encryptedToken[plaintextLength..],
                plaintext,
                transcript);
            return plaintext;
        }
        catch (AuthenticationTagMismatchException error)
        {
            throw new UnauthorizedAccessException(
                "The Android pairing response could not be authenticated.",
                error);
        }
    }

    public static bool FixedTimeEquals(
        ReadOnlySpan<byte> left,
        ReadOnlySpan<byte> right)
    {
        return left.Length == right.Length
            && CryptographicOperations.FixedTimeEquals(left, right);
    }

    private static byte[] BuildSessionTranscript(
        string hostId,
        string deviceId,
        ReadOnlySpan<byte> hostNonce,
        ReadOnlySpan<byte> deviceNonce)
    {
        return Join(
            SessionTranscriptLabel,
            Utf8Line(hostId),
            Utf8Line(deviceId),
            Utf8Line(Convert.ToBase64String(hostNonce)),
            Encoding.UTF8.GetBytes(Convert.ToBase64String(deviceNonce)));
    }

    private static byte[] HkdfExpand(
        ReadOnlySpan<byte> pseudoRandomKey,
        string info,
        int length)
    {
        byte[] infoBytes = Encoding.UTF8.GetBytes(info);
        byte[] result = new byte[length];
        byte[] previous = Array.Empty<byte>();
        int offset = 0;
        byte counter = 1;
        while (offset < length)
        {
            byte[] input = new byte[
                previous.Length + infoBytes.Length + 1];
            previous.CopyTo(input, 0);
            infoBytes.CopyTo(input, previous.Length);
            input[^1] = counter++;
            byte[] block = HMACSHA256.HashData(
                pseudoRandomKey,
                input);
            int copied = Math.Min(block.Length, length - offset);
            block.AsSpan(0, copied).CopyTo(result.AsSpan(offset));
            offset += copied;
            CryptographicOperations.ZeroMemory(previous);
            previous = block;
        }
        CryptographicOperations.ZeroMemory(previous);
        return result;
    }

    private static byte[] Utf8Line(string value)
    {
        return Encoding.UTF8.GetBytes(value + "\n");
    }

    private static byte[] Join(params byte[][] values)
    {
        int length = values.Sum(value => value.Length);
        byte[] result = new byte[length];
        int offset = 0;
        foreach (byte[] value in values)
        {
            value.CopyTo(result, offset);
            offset += value.Length;
        }
        return result;
    }
}

public sealed record NetworkSessionKeys(
    byte[] HostToDeviceControlKey,
    byte[] DeviceToHostControlKey,
    byte[] VideoKey);

public sealed record NetworkPairingKeys(
    byte[] CodeKey,
    byte[] ConfirmationKey,
    byte[] TokenKey,
    byte[] ResultKey);
