using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using ScreenBridge.Protocol;

// Public deterministic inputs only. Regenerate after a wire-format change.
byte[] Bytes(int start, int length = 32) => Enumerable.Range(start, length).Select(i => (byte)i).ToArray();
string B(byte[] data) => Convert.ToBase64String(data);
var token = Bytes(0); var hn = Bytes(32); var dn = Bytes(64);
var keys = NetworkSecurity.DeriveSessionKeys(token, "fixture-host", "fixture-device", hn, dn);
var transcript = NetworkSecurity.BuildPairingTranscript("fixture-host", "fixture-device", hn, Bytes(1, 91), dn, Bytes(2, 91));
var pairing = NetworkSecurity.DerivePairingKeys(Bytes(96), transcript);
var shards = Enumerable.Range(0, 20).Select(i => i < 16 ? Bytes(i * 13, 128) : new byte[128]).ToArray();
ReedSolomon.EncodeParity(shards, 16, 4, 128);
using var host = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
using var device = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
byte[] secret = host.DeriveRawSecretAgreement(device.PublicKey);
var header = new byte[32];
BinaryPrimitives.WriteUInt32LittleEndian(header, 0x31474253);
BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 1);
BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 23);
BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), 24);
BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16), 7);
BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(24), 123456);
var nonce = new byte[12]; BinaryPrimitives.WriteUInt64LittleEndian(nonce.AsSpan(4), 7);
var encrypted = new byte[24];
using (var aes = new AesGcm(keys.HostToDeviceControlKey, 16))
  aes.Encrypt(nonce, Bytes(0, 8), encrypted.AsSpan(0, 8), encrypted.AsSpan(8), header);
var output = new {
  hostProof = B(NetworkSecurity.ComputeHostProof(token, "fixture-host", hn)),
  deviceProof = B(NetworkSecurity.ComputeDeviceProof(token, "fixture-host", "fixture-device", hn, dn)),
  incoming = B(keys.HostToDeviceControlKey), outgoing = B(keys.DeviceToHostControlKey), video = B(keys.VideoKey),
  pairingTranscript = B(transcript), pairingCode = NetworkSecurity.ComputePairingCode(pairing.CodeKey, transcript),
  confirmation = B(NetworkSecurity.ComputePairingConfirmation(pairing.ConfirmationKey, transcript)),
  fec = shards.Select(B), header = B(header), encrypted = B(encrypted),
  ecdhPrivate = B(device.ExportParameters(true).D!), ecdhPublic = B(host.ExportSubjectPublicKeyInfo()), ecdhSecret = B(secret)
};
string path = Path.GetFullPath(args.Single());
Directory.CreateDirectory(Path.GetDirectoryName(path)!);
File.WriteAllText(path, JsonSerializer.Serialize(output, new JsonSerializerOptions { WriteIndented = true }) + "\n");
