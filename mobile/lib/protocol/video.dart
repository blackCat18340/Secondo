import 'dart:async';
import 'dart:developer';
import 'dart:io';
import 'dart:isolate';
import 'dart:math';
import 'dart:typed_data';

import 'security.dart';

/// Systematic Vandermonde Reed-Solomon, matching the Windows wire format.
abstract final class VideoFec {
  static final _multiply = _table();
  static final Map<int, List<List<int>>> _matrices = {};
  static List<Uint8List> _table() {
    final table = List.generate(256, (_) => Uint8List(256));
    for (var a = 0; a < 256; a++) {
      for (var b = 0; b < 256; b++) {
        var x = a, y = b, result = 0;
        while (y > 0) {
          if ((y & 1) != 0) result ^= x;
          y >>= 1;
          x <<= 1;
          if ((x & 256) != 0) x ^= 0x11d;
        }
        table[a][b] = result;
      }
    }
    return table;
  }

  static List<List<int>> _invert(List<List<int>> input) {
    final n = input.length;
    final a = List.generate(
      n,
      (i) => [...input[i], ...List.generate(n, (j) => i == j ? 1 : 0)],
    );
    for (var column = 0; column < n; column++) {
      var pivot = column;
      while (pivot < n && a[pivot][column] == 0) {
        pivot++;
      }
      if (pivot == n) throw const FormatException('Singular FEC matrix.');
      final swap = a[pivot];
      a[pivot] = a[column];
      a[column] = swap;
      final coefficient = a[column][column];
      if (coefficient != 1) {
        final inverse = List.generate(
          255,
          (i) => i + 1,
        ).firstWhere((value) => _multiply[coefficient][value] == 1);
        for (var j = 0; j < 2 * n; j++) {
          a[column][j] = _multiply[inverse][a[column][j]];
        }
      }
      for (var row = 0; row < n; row++) {
        if (row == column) continue;
        final factor = a[row][column];
        if (factor == 0) continue;
        for (var j = 0; j < 2 * n; j++) {
          a[row][j] ^= _multiply[factor][a[column][j]];
        }
      }
    }
    return a.map((row) => row.sublist(n)).toList();
  }

  static List<List<int>> matrix(int data, int parity) =>
      _matrices.putIfAbsent(data * 8 + parity, () {
        final vandermonde = List.generate(data + parity, (row) {
          var value = 1;
          return List.generate(data, (_) {
            final next = value;
            value = _multiply[value][row];
            return next;
          });
        });
        final inverse = _invert(vandermonde.take(data).toList());
        return List.generate(
          data + parity,
          (row) => List.generate(data, (col) {
            var value = 0;
            for (var i = 0; i < data; i++) {
              value ^= _multiply[vandermonde[row][i]][inverse[i][col]];
            }
            return value;
          }),
        );
      });

  static int recover(List<Uint8List?> shards, int data, int parity, int size) {
    final available = <int>[];
    for (var i = 0; i < shards.length && available.length < data; i++) {
      if (shards[i] != null) available.add(i);
    }
    if (available.length < data) return 0;
    final generator = matrix(data, parity);
    final inverse = _invert(available.map((i) => generator[i]).toList());
    var recovered = 0;
    for (var row = 0; row < data; row++) {
      if (shards[row] != null) continue;
      final output = Uint8List(size);
      for (var i = 0; i < data; i++) {
        final factor = inverse[row][i];
        if (factor == 0) continue;
        final source = shards[available[i]]!;
        for (var j = 0; j < size; j++) {
          output[j] ^= _multiply[factor][source[j]];
        }
      }
      shards[row] = output;
      recovered++;
    }
    return recovered;
  }
}

final class NetworkVideo {
  NetworkVideo._(
    this._isolate,
    this._messages,
    this._commands,
    this.port,
    this.session,
  );
  final Isolate _isolate;
  final ReceivePort _messages;
  final SendPort _commands;
  final int port, session;
  void Function(Uint8List data, Map<String, dynamic> metadata)? onFrame;
  void Function(Map<String, dynamic> feedback)? onFeedback;
  StreamSubscription<dynamic>? _subscription;

  static Future<NetworkVideo> open(InternetAddress peer) async {
    final messages = ReceivePort();
    final first = Completer<Map>();
    final backlog = <dynamic>[];
    NetworkVideo? receiver;
    final subscription = messages.listen((message) {
      if (!first.isCompleted) {
        first.complete(message as Map);
      } else {
        if (receiver == null) {
          backlog.add(message);
        } else {
          receiver._handle(message);
        }
      }
    });
    final random = BridgeSecurity.randomBytes(8)..[7] &= 0x7f;
    final session = ByteData.sublistView(random).getUint64(0, Endian.little);
    final isolate = await Isolate.spawn(_videoWorker, [
      messages.sendPort,
      peer.address,
      session,
    ]);
    Map ready;
    try {
      ready = await first.future.timeout(const Duration(seconds: 8));
    } catch (_) {
      isolate.kill();
      messages.close();
      rethrow;
    }
    final result = NetworkVideo._(
      isolate,
      messages,
      ready['commands'] as SendPort,
      ready['port'] as int,
      session,
    );
    receiver = result;
    result._subscription = subscription;
    result._pending = backlog;
    return result;
  }

  List<dynamic> _pending = [];

  void listen() {
    for (final message in _pending) {
      _handle(message);
    }
    _pending = [];
  }

  void _handle(dynamic message) {
    final value = Map<String, dynamic>.from(message as Map);
    if (value['kind'] == 'frame') {
      final data = (value.remove('data') as TransferableTypedData)
          .materialize()
          .asUint8List();
      onFrame?.call(data, value);
    } else if (value['kind'] == 'feedback') {
      onFeedback?.call(value);
    }
  }

  void frameDone({bool accepted = true}) =>
      _commands.send({'done': true, 'accepted': accepted});
  void setFps(int fps) => _commands.send({'fps': fps});
  void close() {
    _commands.send({'close': true});
    _subscription?.cancel();
    _messages.close();
    _isolate.kill();
  }
}

final class _FrameAssembly {
  _FrameAssembly(this.id, this.length, this.count, this.timestamp, this.flags)
    : created = Timeline.now,
      blocks = List.generate(
        (count + 15) ~/ 16,
        (_) => List<Uint8List?>.filled(20, null),
      );
  final int id, length, count, timestamp, flags, created;
  final List<List<Uint8List?>> blocks;
  final Map<int, int> parity = {};
  int received = 0;
  int get bytes => count * 1156 + blocks.length * 4 * 1156;
  bool get complete => received == count;
}

Future<void> _videoWorker(List<dynamic> args) async {
  final initial = args[0] as SendPort;
  var delivery = initial;
  final peer = args[1] as String;
  final session = args[2] as int;
  final socket = await RawDatagramSocket.bind(InternetAddress.anyIPv4, 0);
  final commands = ReceivePort();
  initial.send({'commands': commands.sendPort, 'port': socket.port});
  final frames = <int, _FrameAssembly>{};
  var fps = 60, completed = 0, dropped = 0, queueDrops = 0;
  var received = 0, lost = 0, recovered = 0, invalid = 0;
  var needsKey = true, busy = false;
  int? lastFrame;
  Map<String, dynamic>? pending;
  var senderTimestamp = 0, readyTimestamp = 0, assemblyUs = 0;
  final assemblySamples = <int>[], jitterSamples = <int>[];
  bool newer(int a, int b) => a != b && ((a - b) & 0xffffffff) < 0x80000000;
  int percentile(List<int> values) {
    if (values.isEmpty) return 0;
    final sorted = values.toList()..sort();
    return sorted[((sorted.length - 1) * .95).ceil()];
  }

  void sample(List<int> values, int value) {
    if (values.length == 64) values.removeAt(0);
    values.add(value);
  }

  void deliver(Map<String, dynamic> message) {
    if (needsKey && ((message['flags'] as int) & 1) == 0) {
      queueDrops++;
      return;
    }
    if (busy) {
      if (pending != null) {
        queueDrops++;
        needsKey = true;
      }
      pending = message;
      return;
    }
    busy = true;
    delivery.send(message);
  }

  void drop(_FrameAssembly frame) {
    frames.remove(frame.id);
    dropped++;
    lost += frame.count - frame.received;
    needsKey = true;
  }

  void finish(_FrameAssembly frame) {
    frames.remove(frame.id);
    if (lastFrame != null && !newer(frame.id, lastFrame!)) return;
    if (lastFrame != null && ((frame.id - lastFrame!) & 0xffffffff) != 1) {
      needsKey = true;
    }
    if (needsKey && (frame.flags & 1) == 0) {
      dropped++;
      return;
    }
    if ((frame.flags & 1) != 0) needsKey = false;
    final data = Uint8List(frame.length + 16);
    for (var index = 0; index < frame.count; index++) {
      final shard = frame.blocks[index ~/ 16][index % 16]!;
      final start = index * 1156;
      data.setRange(start, min(start + 1156, data.length), shard);
    }
    lastFrame = frame.id;
    completed++;
    final now = Timeline.now;
    if (readyTimestamp > 0) {
      sample(
        jitterSamples,
        ((now - readyTimestamp) - (frame.timestamp - senderTimestamp)).abs(),
      );
    }
    senderTimestamp = frame.timestamp;
    readyTimestamp = now;
    assemblyUs = readyTimestamp - frame.created;
    sample(assemblySamples, assemblyUs);
    deliver({
      'kind': 'frame',
      'data': TransferableTypedData.fromList([data]),
      'encrypted': true,
      'session': session,
      'frameId': frame.id,
      'length': frame.length,
      'timestampUs': frame.timestamp,
      'fragments': frame.count,
      'flags': frame.flags,
    });
  }

  // The host consumes interval deltas, as the original native receiver does.
  // Repeating cumulative drops keeps requesting IDRs after the loss is over.
  final timer = Timer.periodic(const Duration(seconds: 1), (_) {
    for (final frame in frames.values.toList()) {
      if (Timeline.now - frame.created > 100000) drop(frame);
    }
    delivery.send({
      'kind': 'feedback',
      'completedFrames': completed,
      'droppedFrames': dropped,
      'queueDrops': queueDrops,
      'receivedFragments': received,
      'lostFragments': lost,
      'recoveredFragments': recovered,
      'invalidPackets': invalid,
      'assemblyP95Us': percentile(assemblySamples),
      'jitterP95Us': percentile(jitterSamples),
      'senderTimestampUs': senderTimestamp,
      'readyTimestampUs': readyTimestamp,
      'requestKeyFrame': needsKey,
    });
    completed = dropped = queueDrops = 0;
    received = lost = recovered = invalid = 0;
    assemblySamples.clear();
    jitterSamples.clear();
  });
  commands.listen((dynamic command) {
    if (command['delivery'] case final SendPort port) {
      delivery = port;
    }
    if (command['fps'] case final int value) {
      fps = value.clamp(1, 240);
    }
    if (command['done'] == true) {
      busy = false;
      if (command['accepted'] == false) needsKey = true;
      final next = pending;
      pending = null;
      if (next != null) deliver(next);
    }
    if (command['close'] == true) {
      timer.cancel();
      socket.close();
      commands.close();
    }
  });
  socket.listen((event) {
    if (event != RawSocketEvent.read) return;
    Datagram? packet;
    while ((packet = socket.receive()) != null) {
      if (packet!.address.address != peer) continue;
      final data = packet.data;
      if (data.length < 44 || data.length > 1200) {
        invalid++;
        continue;
      }
      final h = ByteData.sublistView(data);
      if (h.getUint32(0, Endian.little) != 0x314e4253 ||
          h.getUint16(4, Endian.little) != 2 ||
          h.getUint16(6, Endian.little) != 44 ||
          h.getUint64(8, Endian.little) != session) {
        continue;
      }
      final id = h.getUint32(16, Endian.little);
      final length = h.getUint32(20, Endian.little);
      final timestamp = h.getUint64(24, Endian.little);
      final index = h.getUint16(32, Endian.little);
      final count = h.getUint16(34, Endian.little);
      final rawFlags = h.getUint32(36, Endian.little);
      final parityPacket = (rawFlags & 0x80000000) != 0;
      final flags = rawFlags & 0x7fffffff;
      final dataCount = h.getUint8(40), parityCount = h.getUint8(41);
      final local = h.getUint8(42);
      final start = parityPacket ? index : index ~/ 16 * 16;
      if (length < 1 ||
          length > 16 * 1024 * 1024 ||
          count != (length + 16 + 1155) ~/ 1156 ||
          index >= count ||
          dataCount != min(16, count - start) ||
          parityCount > 4 ||
          start % 16 != 0 ||
          local >= dataCount + parityCount ||
          h.getUint8(43) != 0 ||
          (parityPacket && (local < dataCount || data.length != 1200)) ||
          (!parityPacket &&
              (local != index - start ||
                  data.length != 44 + min(1156, length + 16 - index * 1156)))) {
        invalid++;
        continue;
      }
      if (lastFrame != null && !newer(id, lastFrame!)) continue;
      var frame = frames[id];
      if (frame == null) {
        while (frames.isNotEmpty &&
            (frames.length >= 4 ||
                frames.values.fold(0, (n, f) => n + f.bytes) + count * 1450 >
                    32 * 1024 * 1024)) {
          drop(frames.values.first);
        }
        frame = _FrameAssembly(id, length, count, timestamp, flags);
        frames[id] = frame;
      }
      if (frame.length != length ||
          frame.count != count ||
          frame.timestamp != timestamp ||
          frame.flags != flags ||
          (frame.parity[start] != null && frame.parity[start] != parityCount)) {
        invalid++;
        continue;
      }
      frame.parity[start] = parityCount;
      final block = frame.blocks[start ~/ 16];
      if (block[local] != null) continue;
      block[local] = Uint8List(1156)..setRange(0, data.length - 44, data, 44);
      received++;
      if (!parityPacket) frame.received++;
      if (!frame.complete &&
          block
                  .take(dataCount + parityCount)
                  .where((shard) => shard != null)
                  .length >=
              dataCount) {
        final rebuilt = block.sublist(0, dataCount + parityCount);
        final amount = VideoFec.recover(rebuilt, dataCount, parityCount, 1156);
        if (amount > 0) {
          for (var i = 0; i < dataCount; i++) {
            block[i] = rebuilt[i];
          }
          frame.received += amount;
          recovered += amount;
        }
      }
      while (frames.isNotEmpty) {
        final ordered = frames.values.toList()
          ..sort(
            (a, b) => a.id == b.id
                ? 0
                : newer(a.id, b.id)
                ? 1
                : -1,
          );
        final oldest = ordered.first;
        if (oldest.complete) {
          finish(oldest);
          continue;
        }
        if (frames.length > 1 &&
            Timeline.now - oldest.created > (500000 ~/ fps).clamp(2000, 8000)) {
          drop(oldest);
          continue;
        }
        break;
      }
    }
  });
}
