import 'dart:typed_data';

import 'packet.dart';

abstract interface class ControlCryptoBackend {
  Future<Uint8List> crypt(
    bool encrypt,
    Uint8List key,
    Uint8List header,
    Uint8List payload,
  );

  Future<void> close();
}

typedef PlatformAesGcmInvoker =
    Future<Uint8List> Function(
      bool encrypt,
      Uint8List key,
      Uint8List header,
      Uint8List payload,
    );

final class PlatformJcaControlCrypto implements ControlCryptoBackend {
  PlatformJcaControlCrypto(this._invoker);

  final PlatformAesGcmInvoker _invoker;

  @override
  Future<Uint8List> crypt(
    bool encrypt,
    Uint8List key,
    Uint8List header,
    Uint8List payload,
  ) {
    if (key.length != 32 || header.length != PacketCodec.headerSize) {
      throw const FormatException('Invalid packet key or header.');
    }
    return _invoker(encrypt, key, header, payload);
  }

  @override
  Future<void> close() async {}
}
