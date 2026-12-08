import 'dart:async';
import 'dart:convert';
import 'dart:developer';
import 'dart:io';
import 'dart:typed_data';

import 'package:pointycastle/export.dart';

import 'control_crypto.dart';

abstract final class PacketType {
  static const hello = 1, capabilities = 2, videoConfig = 3, videoFrame = 4;
  static const pairingRequired = 5, pairingConfirm = 6, pairingResult = 7;
  static const touch = 8, feedback = 9, timeSync = 10;
  static const updatePackage = 11, updateResult = 12, touchpad = 14;
  static const touchpadFeedback = 15, sessionEnd = 16, mediaConfig = 17;
  static const mediaChunk = 18, mediaCommit = 19, mediaResult = 20;
  static const mediaMetrics = 21, deckConfig = 22, deckEvent = 23;
  static const deckResult = 24, deckState = 25;
}

final class WirePacket {
  const WirePacket(this.type, this.payload, this.flags, this.timestampUs);
  final int type, flags, timestampUs;
  final Uint8List payload;

  Map<String, dynamic> get json {
    final value = jsonDecode(utf8.decode(payload));
    if (value is! Map<String, dynamic>) {
      throw const FormatException('Expected a JSON object.');
    }
    return value;
  }
}

abstract final class PacketCodec {
  static const headerSize = 32;
  static const maximumPayload = 16 * 1024 * 1024;
  static const magic = 0x31474253;

  static Uint8List header(
    int type,
    int length,
    int sequence, {
    int flags = 0,
    int timestampUs = 0,
  }) {
    if (length < 0 || length > maximumPayload + 16) {
      throw const FormatException('Packet is too large.');
    }
    final data = ByteData(headerSize)
      ..setUint32(0, magic, Endian.little)
      ..setUint16(4, 1, Endian.little)
      ..setUint16(6, type, Endian.little)
      ..setUint32(8, flags, Endian.little)
      ..setUint32(12, length, Endian.little)
      ..setUint64(16, sequence, Endian.little)
      ..setUint64(24, timestampUs, Endian.little);
    return data.buffer.asUint8List();
  }

  static Uint8List crypt(
    bool encrypt,
    Uint8List key,
    Uint8List header,
    Uint8List payload,
  ) {
    if (key.length != 32 || header.length != headerSize) {
      throw const FormatException('Invalid packet key or header.');
    }
    final nonce = Uint8List(12)..setRange(4, 12, header, 16);
    final cipher = GCMBlockCipher(AESEngine())
      ..init(encrypt, AEADParameters(KeyParameter(key), 128, nonce, header));
    return cipher.process(payload);
  }
}

final class PacketConnection {
  PacketConnection(this.socket) : _input = StreamIterator(socket) {
    socket.setOption(SocketOption.tcpNoDelay, true);
  }
  final Socket socket;
  final StreamIterator<Uint8List> _input;
  Uint8List _chunk = Uint8List(0);
  int _offset = 0, _receiveSequence = 0, _sendSequence = 0;
  Uint8List? receiveKey, sendKey;
  ControlCryptoBackend? cryptoBackend;
  Future<void> _writes = Future.value();
  bool _closed = false;

  Future<void> setCryptoBackend(ControlCryptoBackend? backend) async {
    final prev = cryptoBackend;
    cryptoBackend = backend;
    if (prev != null && !identical(prev, backend)) {
      await prev.close();
    }
  }

  Future<Uint8List> _cryptPacket(
    bool encrypt,
    Uint8List key,
    Uint8List header,
    Uint8List payload,
  ) {
    final backend = cryptoBackend;
    if (backend == null) {
      return Future.value(PacketCodec.crypt(encrypt, key, header, payload));
    }
    return backend.crypt(encrypt, key, header, payload);
  }

  Future<Uint8List> _read(int length) async {
    final result = Uint8List(length);
    var written = 0;
    while (written < length) {
      if (_offset == _chunk.length) {
        if (!await _input.moveNext()) {
          throw const SocketException('The computer disconnected.');
        }
        _chunk = _input.current;
        _offset = 0;
        if (_chunk.isEmpty) continue;
      }
      final count = (length - written).clamp(0, _chunk.length - _offset);
      result.setRange(written, written + count, _chunk, _offset);
      _offset += count;
      written += count;
    }
    return result;
  }

  Future<Uint8List> readBytes(int length) => _read(length);

  Future<WirePacket> read() async {
    final header = await _read(PacketCodec.headerSize);
    final fields = ByteData.sublistView(header);
    final length = fields.getUint32(12, Endian.little);
    if (fields.getUint32(0, Endian.little) != PacketCodec.magic ||
        fields.getUint16(4, Endian.little) != 1 ||
        fields.getUint64(16, Endian.little) != _receiveSequence ||
        length > PacketCodec.maximumPayload + (receiveKey == null ? 0 : 16) ||
        (receiveKey != null && length < 16)) {
      throw const FormatException('Invalid Secondo packet.');
    }
    var payload = await _read(length);
    if (receiveKey case final key?) {
      payload = await _cryptPacket(false, key, header, payload);
    }
    _receiveSequence++;
    return WirePacket(
      fields.getUint16(6, Endian.little),
      payload,
      fields.getUint32(8, Endian.little),
      fields.getUint64(24, Endian.little),
    );
  }

  Future<void> send(int type, List<int> bytes, {int flags = 0}) {
    final data = Uint8List.fromList(bytes);
    final key = sendKey;
    _writes = _writes.then((_) async {
      if (_closed) throw const SocketException('Connection is closed.');
      if (data.length > PacketCodec.maximumPayload) {
        throw const FormatException('Packet is too large.');
      }
      final header = PacketCodec.header(
        type,
        data.length + (key == null ? 0 : 16),
        _sendSequence++,
        flags: flags,
        timestampUs: Timeline.now,
      );
      final payload = key == null
          ? data
          : await _cryptPacket(true, key, header, data);
      socket.add(header);
      socket.add(payload);
      await socket.flush();
    });
    return _writes;
  }

  Future<void> json(int type, Map<String, dynamic> value) =>
      send(type, utf8.encode(jsonEncode(value)));

  Future<void> close() async {
    if (_closed) return;
    _closed = true;
    final backend = cryptoBackend;
    cryptoBackend = null;
    if (backend != null) {
      unawaited(backend.close());
    }
    socket.destroy();
    await _input.cancel();
  }
}
