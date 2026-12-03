import 'dart:ui' as ui;

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:secondo_receiver/ui/media_widget.dart';

Future<int> _inked(String kind, String look, double stroke) async {
  final recorder = ui.PictureRecorder();
  MediaWidgetPainter(
    spec: {
      'kind': kind,
      'metric': 'cpu.usage',
      'strokeWidth': stroke,
      'showTitle': false,
      'style': {'look': look},
    },
    values: {'cpu.usage': 100},
    history: const [10, 90, 10, 90, 10, 90],
  ).paint(Canvas(recorder), const Size(200, 200));
  final image = await recorder.endRecording().toImage(200, 200);
  final bytes = (await image.toByteData())!;
  var inked = 0;
  for (var i = 3; i < bytes.lengthInBytes; i += 4) {
    if (bytes.getUint8(i) > 128) inked++;
  }
  return inked;
}

void main() {
  test('line thickness thickens the main line of every look', () async {
    for (final (kind, standard) in [('ring', .06), ('arc', .04), ('chart', 3 / 180)]) {
      for (final look in ['instrument', 'minimal', 'matrix', 'segment', 'terminal', 'analog']) {
        final thin = await _inked(kind, look, standard);
        final thick = await _inked(kind, look, standard * 2);
        expect(thick, greaterThan(thin), reason: '$kind $look');
      }
    }
  });
}
