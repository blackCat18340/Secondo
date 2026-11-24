import 'dart:convert';
import 'dart:math';
import 'dart:typed_data';

import 'package:pointycastle/export.dart';

typedef SessionKeys = ({
  Uint8List incoming,
  Uint8List outgoing,
  Uint8List video,
});
typedef PairingKeys = ({
  Uint8List code,
  Uint8List confirm,
  Uint8List token,
  Uint8List result,
});

abstract final class BridgeSecurity {
  static const pairingScheme = 'sb-ecdh-p256-aes256-gcm-v2';
  static const sessionScheme = 'sb-psk-aes256-gcm-v2';
  static final _random = Random.secure();
  static final domain = ECDomainParameters('prime256v1');
  static final _spkiPrefix = Uint8List.fromList([
    0x30,
    0x59,
    0x30,
    0x13,
    0x06,
    0x07,
    0x2a,
    0x86,
    0x48,
    0xce,
    0x3d,
    0x02,
    0x01,
    0x06,
    0x08,
    0x2a,
    0x86,
    0x48,
    0xce,
    0x3d,
    0x03,
    0x01,
    0x07,
    0x03,
    0x42,
    0x00,
  ]);

  static Uint8List randomBytes(int count) =>
      Uint8List.fromList(List.generate(count, (_) => _random.nextInt(256)));
  static Uint8List bytes(List<int> value) => Uint8List.fromList(value);
  static Uint8List hash(List<int> value) =>
      SHA256Digest().process(bytes(value));
  static Uint8List hmac(List<int> key, List<int> value) {
    final algorithm = HMac(SHA256Digest(), 64)..init(KeyParameter(bytes(key)));
    return algorithm.process(bytes(value));
  }

  static Uint8List decode(String value, {int? length}) {
    final result = base64Decode(value);
    if (length != null && result.length != length) {
      throw const FormatException('Invalid authentication value.');
    }
    return result;
  }

  static bool equal(List<int> a, List<int> b) {
    if (a.length != b.length) return false;
    var difference = 0;
    for (var i = 0; i < a.length; i++) {
      difference |= a[i] ^ b[i];
    }
    return difference == 0;
  }

  static Uint8List _expand(List<int> key, String info) =>
      hmac(key, [...utf8.encode(info), 1]);

  static Uint8List sessionTranscript(
    String host,
    String device,
    List<int> hostNonce,
    List<int> deviceNonce,
  ) => bytes(
    utf8.encode(
      'ScreenBridge session v2\n$host\n$device\n'
      '${base64Encode(hostNonce)}\n${base64Encode(deviceNonce)}',
    ),
  );

  static Uint8List hostProof(List<int> token, String host, List<int> nonce) =>
      hmac(
        token,
        utf8.encode(
          'ScreenBridge host proof v2\n$host\n'
          '${base64Encode(nonce)}\n',
        ),
      );

  static Uint8List deviceProof(List<int> token, Uint8List transcript) => hmac(
    token,
    [...utf8.encode('ScreenBridge device proof v2\n'), ...transcript],
  );

  static SessionKeys sessionKeys(List<int> token, Uint8List transcript) {
    final key = hmac(hash(transcript), token);
    return (
      incoming: _expand(key, 'ScreenBridge host to device control v2'),
      outgoing: _expand(key, 'ScreenBridge device to host control v2'),
      video: _expand(key, 'ScreenBridge video v2'),
    );
  }

  static AsymmetricKeyPair<ECPublicKey, ECPrivateKey> keyPair() {
    final random = FortunaRandom()..seed(KeyParameter(randomBytes(32)));
    final generator = ECKeyGenerator()
      ..init(ParametersWithRandom(ECKeyGeneratorParameters(domain), random));
    return generator.generateKeyPair();
  }

  static Uint8List publicKey(ECPublicKey key) =>
      bytes([..._spkiPrefix, ...key.Q!.getEncoded(false)]);

  static Uint8List sharedSecret(ECPrivateKey key, Uint8List publicBytes) {
    if (publicBytes.length != 91 ||
        !equal(publicBytes.sublist(0, 26), _spkiPrefix)) {
      throw const FormatException('Unsupported pairing public key.');
    }
    final point = domain.curve.decodePoint(publicBytes.sublist(26));
    if (point == null || point.isInfinity) {
      throw const FormatException('Invalid pairing public key.');
    }
    final agreement = ECDHBasicAgreement()..init(key);
    final secret = agreement.calculateAgreement(ECPublicKey(point, domain));
    final value = secret.toRadixString(16).padLeft(64, '0');
    return Uint8List.fromList(
      List.generate(
        32,
        (i) => int.parse(value.substring(i * 2, i * 2 + 2), radix: 16),
      ),
    );
  }

  static Uint8List pairingTranscript(
    String host,
    String device,
    List<int> hostNonce,
    List<int> hostKey,
    List<int> deviceNonce,
    List<int> deviceKey,
  ) => bytes(
    utf8.encode(
      'ScreenBridge pairing v2\n$host\n$device\n'
      '${base64Encode(hostNonce)}\n${base64Encode(hostKey)}\n'
      '${base64Encode(deviceNonce)}\n${base64Encode(deviceKey)}',
    ),
  );

  static PairingKeys pairingKeys(List<int> secret, Uint8List transcript) {
    final key = hmac(hash(transcript), secret);
    return (
      code: _expand(key, 'ScreenBridge pairing code v2'),
      confirm: _expand(key, 'ScreenBridge pairing confirm v2'),
      token: _expand(key, 'ScreenBridge pairing token v2'),
      result: _expand(key, 'ScreenBridge pairing result v2'),
    );
  }

  static String pairingCode(List<int> key, Uint8List transcript) =>
      (ByteData.sublistView(hmac(key, transcript)).getUint32(0) % 1000000)
          .toString()
          .padLeft(6, '0');

  static Uint8List encryptToken(
    List<int> token,
    List<int> key,
    Uint8List nonce,
    Uint8List transcript,
  ) {
    final cipher = GCMBlockCipher(AESEngine())
      ..init(
        true,
        AEADParameters(KeyParameter(bytes(key)), 128, nonce, transcript),
      );
    return cipher.process(bytes(token));
  }
}
