import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:secondo_receiver/ui/media_widget.dart';

void main() {
  // A painter that takes over a reading queues its glow by frame.
  TestWidgetsFlutterBinding.ensureInitialized();

  test('the glow is the editor\'s to the byte', () {
    // The same coverage and sigmas through the editor's MediaGlow.Alpha give
    // exactly these bytes (windows/tests/Secondo.DeckPreview/MediaPanelChecks.cs).
    final mask = Uint8List(24 * 24);
    for (var y = 0; y < 24; y++) {
      for (var x = 0; x < 24; x++) {
        mask[y * 24 + x] = x >= 8 && x < 16 && y >= 8 && y < 16
            ? 255
            : x >= 7 && x < 17 && y >= 7 && y < 17
                ? 128
                : 0;
      }
    }
    final glow = glowAlpha(mask, 24, 24, .6, tight: 1, wide: 2.5);
    expect(glow.fold<int>(0, (sum, b) => sum + b), 31284);
    expect([
      glow[12 * 24 + 12],
      glow[12 * 24 + 5],
      glow[12 * 24 + 2],
      glow[0],
      glow[20 * 24 + 20],
      glow[3 * 24 + 12],
    ], [233, 77, 14, 0, 4, 28]);
  });

  test('a glowing widget spreads light past its own strokes once worked out',
      () async {
    Future<int> litPixels(double glow) async {
      final painter = MediaWidgetPainter(
        spec: {
          'kind': 'ring',
          'metric': 'cpu.usage',
          'color': '#ff2bd6',
          'width': .5,
          'style': {'look': 'minimal', 'glow': glow},
        },
        values: {'cpu.usage': 72},
        history: const [],
      );
      Future<int> paint() async {
        final recorder = ui.PictureRecorder();
        painter.paint(Canvas(recorder), const Size(200, 200));
        final image = await recorder.endRecording().toImage(200, 200);
        final bytes = (await image.toByteData())!;
        var lit = 0;
        for (var i = 3; i < bytes.lengthInBytes; i += 4) {
          if (bytes.getUint8(i) > 8) lit++;
        }
        return lit;
      }

      // The first paint starts the glow off the UI thread; a later one shows it.
      await paint();
      await Future<void>.delayed(const Duration(milliseconds: 500));
      return paint();
    }

    final plain = await litPixels(0);
    final glowing = await litPixels(1);
    expect(plain, greaterThan(0));
    expect(glowing, greaterThan(plain * 1.3));
  });

  test('a new reading waits for its glow, so number and glow change together',
      () async {
    MediaWidgetPainter painter(double reading) => MediaWidgetPainter(
          spec: {
            'kind': 'ring',
            'metric': 'cpu.usage',
            'width': .5,
            'style': {'look': 'minimal', 'glow': 1.0},
          },
          values: {'cpu.usage': reading},
          history: const [],
        );
    Future<List<int>> shot(MediaWidgetPainter painter) async {
      final recorder = ui.PictureRecorder();
      painter.paint(Canvas(recorder), const Size(200, 200));
      final image = await recorder.endRecording().toImage(200, 200);
      return (await image.toByteData())!.buffer.asUint8List();
    }

    const settle = Duration(milliseconds: 500);
    final old = painter(20);
    await shot(old);
    await Future<void>.delayed(settle);
    final before = await shot(old);
    final next = painter(80)..shouldRepaint(old);
    expect(await shot(next), before, reason: 'the old reading stays up, glow and all');
    await Future<void>.delayed(settle);
    expect(await shot(next), isNot(before));
  });

  test('glow is read as a fraction and kept between none and full', () {
    double glow(Object? value) => MediaWidgetStyle({'glow': value}, 'ring').glow;
    expect(glow(null), 0);
    expect(glow(0.5), 0.5);
    expect(glow(3), 1);
    expect(glow(-1), 0);
  });
}
