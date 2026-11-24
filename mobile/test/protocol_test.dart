import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:pointycastle/export.dart';
import 'package:screenbridge_receiver/protocol/packet.dart';
import 'package:screenbridge_receiver/protocol/security.dart';
import 'package:screenbridge_receiver/protocol/video.dart';
import 'package:screenbridge_receiver/receiver/models.dart';
import 'package:screenbridge_receiver/receiver/storage.dart';

void main() {
  final fixture = jsonDecode(
    File('test/fixtures/protocol.json').readAsStringSync(),
  ) as Map<String, dynamic>;
  Uint8List b(String name) => base64Decode(fixture[name] as String);
  Uint8List bytes(int start, [int length = 32]) =>
      Uint8List.fromList(List.generate(length, (i) => (i + start) & 255));
  test('P256 raw agreement matches the Windows ECDH implementation', () {
    final scalar = BigInt.parse(
      b('ecdhPrivate').map((v) => v.toRadixString(16).padLeft(2, '0')).join(),
      radix: 16,
    );
    expect(
      BridgeSecurity.sharedSecret(
        ECPrivateKey(scalar, BridgeSecurity.domain),
        b('ecdhPublic'),
      ),
      b('ecdhSecret'),
    );
  });
  test('PSK transcript, proofs and all three keys match Windows', () {
    final transcript = BridgeSecurity.sessionTranscript(
      'fixture-host',
      'fixture-device',
      bytes(32),
      bytes(64),
    );
    expect(
      BridgeSecurity.hostProof(bytes(0), 'fixture-host', bytes(32)),
      b('hostProof'),
    );
    expect(BridgeSecurity.deviceProof(bytes(0), transcript), b('deviceProof'));
    final keys = BridgeSecurity.sessionKeys(bytes(0), transcript);
    expect(keys.incoming, b('incoming'));
    expect(keys.outgoing, b('outgoing'));
    expect(keys.video, b('video'));
  });
  test('SAS pairing code and confirmation match Windows', () {
    final transcript = BridgeSecurity.pairingTranscript(
      'fixture-host',
      'fixture-device',
      bytes(32),
      bytes(1, 91),
      bytes(64),
      bytes(2, 91),
    );
    expect(transcript, b('pairingTranscript'));
    final keys = BridgeSecurity.pairingKeys(bytes(96), transcript);
    expect(
      BridgeSecurity.pairingCode(keys.code, transcript),
      fixture['pairingCode'],
    );
    expect(BridgeSecurity.hmac(keys.confirm, transcript), b('confirmation'));
  });
  test('control AES-GCM matches Windows and rejects a modified header', () {
    expect(
      PacketCodec.crypt(true, b('incoming'), b('header'), bytes(0, 8)),
      b('encrypted'),
    );
    expect(
      PacketCodec.crypt(false, b('incoming'), b('header'), b('encrypted')),
      bytes(0, 8),
    );
    final changed = b('header')..[24] ^= 1;
    expect(
      () => PacketCodec.crypt(false, b('incoming'), changed, b('encrypted')),
      throwsA(isA<InvalidCipherTextException>()),
    );
  });
  test(
    'Reed-Solomon reconstructs Windows parity, including four lost data shards',
    () {
      final original = (fixture['fec'] as List)
          .map((v) => base64Decode(v as String))
          .toList();
      for (final lost in [
        [0],
        [15],
        [0, 1, 2, 3],
        [3, 7, 11, 15],
        [0, 15, 16, 19],
      ]) {
        final shards = original
            .map<Uint8List?>((s) => Uint8List.fromList(s))
            .toList();
        for (final index in lost) {
          shards[index] = null;
        }
        VideoFec.recover(shards, 16, 4, 128);
        for (var i = 0; i < 16; i++) {
          expect(shards[i], original[i]);
        }
      }
    },
  );
  test('packet parser handles partial TCP reads and rejects replay', () async {
    final server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0);
    final accepted = server.first;
    final client = await Socket.connect(
      InternetAddress.loopbackIPv4,
      server.port,
    );
    final receiver = PacketConnection(await accepted);
    try {
      final first = receiver.read();
      final data = [...PacketCodec.header(22, 3, 0), 1, 2, 3];
      for (final byte in data) {
        client.add([byte]);
        await client.flush();
      }
      expect((await first).payload, [1, 2, 3]);
      final next = receiver.read();
      final rejected = expectLater(next, throwsFormatException);
      client.add(PacketCodec.header(22, 0, 0));
      await client.flush();
      await rejected;
    } finally {
      await receiver.close();
      client.destroy();
      await server.close();
    }
  });
  test('Deck state ordering is per key, scoped to a session', () {
    final order = DeckStateOrder();
    expect(
      order.accept({'stateSession': 'a', 'sequence': 2, 'buttonId': 'light'}),
      true,
    );
    expect(
      order.accept({'stateSession': 'a', 'sequence': 1, 'buttonId': 'light'}),
      false,
    );
    expect(
      order.accept({'stateSession': 'a', 'sequence': 1, 'buttonId': 'volume'}),
      true,
    );
    expect(
      order.accept({'stateSession': 'b', 'sequence': 3, 'buttonId': 'light'}),
      false,
    );
    expect(order.accept({'sequence': 4, 'buttonId': 'light'}), false);
  });
  test('assets are activated only after verified length and SHA-256', () async {
    final directory = await Directory.systemTemp.createTemp(
      'screenbridge-assets-',
    );
    final store = ReceiverAssets();
    final content = bytes(0, 1024);
    final hash = BridgeSecurity.hash(content)
        .map((v) => v.toRadixString(16).padLeft(2, '0'))
        .join();
    final asset = IncomingAsset({
      'id': 'image',
      'mime': 'image/png',
      'length': content.length,
      'sha256': hash,
    });
    try {
      await store.initialize(directory: directory);
      await store.begin(asset);
      await store.append(content.sublist(0, 500));
      await store.append(content.sublist(500));
      await store.commit();
      expect(await store.contains(asset), true);
      await store.begin(asset);
      await store.append(bytes(1, 1024));
      await expectLater(store.commit(), throwsFormatException);
      expect(await store.contains(asset), true);
    } finally {
      await store.abort();
      await directory.delete(recursive: true);
    }
  });
}
