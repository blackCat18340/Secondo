import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:secondo_receiver/protocol/control_crypto.dart';
import 'package:secondo_receiver/protocol/packet.dart';

Uint8List _goldenKey() => Uint8List.fromList(
  List<int>.generate(32, (i) => (i * 11 + 5) & 0xFF),
);

Uint8List _goldenHeader(int sequence, int payloadLenWithTag) =>
    PacketCodec.header(
      PacketType.feedback,
      payloadLenWithTag,
      sequence,
      flags: 0,
      timestampUs: 123456789,
    );

Uint8List _goldenPayload(int length) => Uint8List.fromList(
  List<int>.generate(length, (i) => (i * 31 + 17) & 0xFF),
);

String _hex(Uint8List bytes) => bytes
    .map((b) => b.toRadixString(16).padLeft(2, '0'))
    .join();

void main() {
  test('Golden Test Vectors match across payload sizes and Java JCA', () {
    final key = _goldenKey();
    for (final size in [0, 32, 3500, 16384]) {
      final plain = _goldenPayload(size);
      final header = _goldenHeader(42 + size, size + 16);

      final enc = PacketCodec.crypt(true, key, header, plain);
      expect(enc.length, size + 16);
      final dec = PacketCodec.crypt(false, key, header, enc);
      expect(dec, equals(plain));

      if (size == 32) {
        final encSeq0 = PacketCodec.crypt(
          true,
          key,
          _goldenHeader(0, 32 + 16),
          plain,
        );
        expect(encSeq0.length, 48);
        expect(
          _hex(encSeq0),
          equals(
            '2e2508f9a6a4b88364c0e485ccd785e2549e333c645da1c4544d8b646a7cfe617faa3a4a967eabf94912076d3c53f9d5',
          ),
        );
      }
    }
  });

  test('Rejects wrong tag, wrong nonce/sequence, wrong AAD, and truncated packets', () {
    final key = _goldenKey();
    final plain = _goldenPayload(128);
    final header = _goldenHeader(7, plain.length + 16);
    final cipher = PacketCodec.crypt(true, key, header, plain);

    final badTag = Uint8List.fromList(cipher);
    badTag[badTag.length - 1] ^= 0x01;
    expect(() => PacketCodec.crypt(false, key, header, badTag), throwsA(anything));

    final wrongSeqHeader = _goldenHeader(8, plain.length + 16);
    expect(
      () => PacketCodec.crypt(false, key, wrongSeqHeader, cipher),
      throwsA(anything),
    );

    final badAad = Uint8List.fromList(header);
    badAad[24] ^= 0x80;
    expect(() => PacketCodec.crypt(false, key, badAad, cipher), throwsA(anything));

    for (final truncLen in [0, 8, 15, cipher.length - 1]) {
      final trunc = Uint8List.sublistView(cipher, 0, truncLen);
      expect(() => PacketCodec.crypt(false, key, header, trunc), throwsA(anything));
    }
  });

  test('PlatformJcaControlCrypto enforces header/key validation and delegates cleanly', () async {
    final key = _goldenKey();
    final plain = _goldenPayload(64);
    final header = _goldenHeader(99, plain.length + 16);
    final backend = PlatformJcaControlCrypto(
      (enc, k, h, p) async => PacketCodec.crypt(enc, k, h, p),
    );
    final enc = await backend.crypt(true, key, header, plain);
    final dec = await backend.crypt(false, key, header, enc);
    expect(dec, equals(plain));

    await expectLater(
      () => backend.crypt(true, Uint8List(16), header, plain),
      throwsA(isA<FormatException>()),
    );
  });

  test('PacketConnection enforces replay protection and auth failure with async crypto backend', () async {
    final key = _goldenKey();
    final server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0);
    try {
      final serverSockFuture = server.first;
      final clientSock = await Socket.connect(InternetAddress.loopbackIPv4, server.port);
      final serverSock = await serverSockFuture;
      final receiver = PacketConnection(clientSock)..receiveKey = key;
      await receiver.setCryptoBackend(
        PlatformJcaControlCrypto(
          (enc, k, h, p) async => PacketCodec.crypt(enc, k, h, p),
        ),
      );

      try {
        final msg = _goldenPayload(64);
        final hdr0 = PacketCodec.header(PacketType.feedback, msg.length + 16, 0);
        final ct0 = PacketCodec.crypt(true, key, hdr0, msg);

        serverSock.add(hdr0);
        serverSock.add(ct0);
        await serverSock.flush();
        final p0 = await receiver.read();
        expect(p0.payload, equals(msg));

        serverSock.add(hdr0);
        serverSock.add(ct0);
        await serverSock.flush();
        await expectLater(receiver.read(), throwsA(isA<FormatException>()));
      } finally {
        await receiver.close();
        serverSock.destroy();
      }
    } finally {
      await server.close();
    }
  });
}
