import 'dart:async';
import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:screenbridge_receiver/protocol/video.dart';

void main() {
  test('UDP receiver reorders fragments and waits for an IDR after a missing frame', () async {
    final video = await NetworkVideo.open(InternetAddress.loopbackIPv4);
    final sender = await RawDatagramSocket.bind(
      InternetAddress.loopbackIPv4,
      0,
    );
    final got = <int>[],
        first = Completer<Uint8List>(),
        recovered = Completer<void>();
    Map<String, dynamic> feedback = {};
    final lossReported = Completer<Map<String, dynamic>>();
    final recoveredInterval = Completer<Map<String, dynamic>>();
    video.onFeedback = (value) {
      feedback = value;
      if (!lossReported.isCompleted && (value['droppedFrames'] as int) > 0) {
        lossReported.complete(value);
      } else if (lossReported.isCompleted && !recoveredInterval.isCompleted) {
        recoveredInterval.complete(value);
      }
    };
    video.onFrame = (bytes, meta) {
      got.add(meta['frameId'] as int);
      if (meta['frameId'] == 1) first.complete(bytes);
      if (meta['frameId'] == 4) recovered.complete();
      video.frameDone();
    };
    video.listen();
    final encrypted = Uint8List.fromList(List.generate(2300, (i) => i & 255));
    void frame(int id, int flags) {
      for (final i in [1, 0]) {
        final body = encrypted.sublist(
          i * 1156,
          i == 0 ? 1156 : encrypted.length,
        );
        final packet = ByteData(44)
          ..setUint32(0, 0x314e4253, Endian.little)
          ..setUint16(4, 2, Endian.little)
          ..setUint16(6, 44, Endian.little)
          ..setUint64(8, video.session, Endian.little)
          ..setUint32(16, id, Endian.little)
          ..setUint32(20, encrypted.length - 16, Endian.little)
          ..setUint64(24, id * 16666, Endian.little)
          ..setUint16(32, i, Endian.little)
          ..setUint16(34, 2, Endian.little)
          ..setUint32(36, flags, Endian.little)
          ..setUint8(40, 2)
          ..setUint8(41, 0)
          ..setUint8(42, i);
        final sent = sender.send(
          [...packet.buffer.asUint8List(), ...body],
          InternetAddress.loopbackIPv4,
          video.port,
        );
        expect(
          sent,
          44 + body.length,
          reason: 'The test UDP sender must queue the complete datagram.',
        );
      }
    }

    try {
      frame(1, 1);
      expect(
        await first.future.timeout(
          const Duration(seconds: 5),
          onTimeout: () => throw StateError(
            'First frame timed out. Frames: $got; feedback: $feedback',
          ),
        ),
        encrypted,
      );
      frame(3, 0); // Frame 2 was entirely lost; decoding frame 3 would use a broken reference.
      frame(4, 1);
      await recovered.future.timeout(
        const Duration(seconds: 5),
        onTimeout: () => throw StateError(
          'Recovery timed out. Frames: $got; feedback: $feedback',
        ),
      );
      expect(got, [1, 4]);
      final loss = await lossReported.future.timeout(
        const Duration(seconds: 5),
      );
      expect(loss['droppedFrames'], 1);
      expect(loss['requestKeyFrame'], false);
      final healthy = await recoveredInterval.future.timeout(
        const Duration(seconds: 5),
      );
      // The old loss must not make the host request another IDR forever.
      expect(healthy['droppedFrames'], 0);
      expect(healthy['queueDrops'], 0);
      expect(healthy['completedFrames'], 0);
      expect(healthy['receivedFragments'], 0);
      expect(healthy['recoveredFragments'], 0);
      expect(healthy['requestKeyFrame'], false);
    } finally {
      sender.close();
      video.close();
    }
  });
}
