import 'dart:ui' as ui;

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:secondo_receiver/ui/media_widget.dart';

Future<int> _litPixels(double glow) async {
  final recorder = ui.PictureRecorder();
  MediaWidgetPainter(
    spec: {
      'kind': 'ring',
      'metric': 'cpu.usage',
      'color': '#ff2bd6',
      'style': {'look': 'minimal', 'glow': glow},
    },
    values: {'cpu.usage': 72},
    history: const [],
  ).paint(Canvas(recorder), const Size(200, 200));
  final image = await recorder.endRecording().toImage(200, 200);
  final bytes = (await image.toByteData())!;
  var lit = 0;
  for (var i = 3; i < bytes.lengthInBytes; i += 4) {
    if (bytes.getUint8(i) > 8) lit++;
  }
  return lit;
}

void main() {
  test('a glowing widget spreads light past its own strokes', () async {
    final plain = await _litPixels(0);
    final glowing = await _litPixels(1);
    expect(plain, greaterThan(0));
    expect(glowing, greaterThan(plain * 1.3));
  });

  testWidgets('a new reading re-blurs the glows a widget per frame and settles',
      (tester) async {
    Widget panel(double reading) => Directionality(
          textDirection: TextDirection.ltr,
          child: Wrap(children: [
            for (var i = 0; i < 6; i++)
              SizedBox(
                width: 120,
                height: 120,
                child: CustomPaint(
                  painter: MediaWidgetPainter(
                    spec: {
                      'kind': 'ring',
                      'metric': 'cpu.usage',
                      'width': .3,
                      'style': {'look': 'minimal', 'glow': 1.0},
                    },
                    values: {'cpu.usage': reading},
                    history: const [],
                  ),
                ),
              ),
          ]),
        );
    await tester.pumpWidget(panel(20));
    await tester.pumpWidget(panel(60));
    // One widget took this frame's turn; the other five still owe a frame.
    expect(tester.binding.hasScheduledFrame, isTrue);
    expect(await tester.pumpAndSettle(), 5);
    expect(tester.takeException(), isNull);
  });

  test('glow is read as a fraction and kept between none and full', () {
    double glow(Object? value) => MediaWidgetStyle({'glow': value}, 'ring').glow;
    expect(glow(null), 0);
    expect(glow(0.5), 0.5);
    expect(glow(3), 1);
    expect(glow(-1), 0);
  });
}
