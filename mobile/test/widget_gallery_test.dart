import 'dart:io';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';
import 'package:flutter/rendering.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:screenbridge_receiver/ui/media_widget.dart';

/// Every monitor widget kind, built the way the editor builds a new one,
/// drawn by the real painter. SB_CAPTURE_UI=1 writes the board to
/// `artifacts/mp-widgets/<SB_GALLERY_NAME>.png` for review.
Map<String, dynamic> spec(String kind, String metric, {String secondary = '', String look = 'instrument'}) => {
      'kind': kind,
      'metric': metric,
      'secondaryMetric': secondary,
      'title': const {
        'gpu.usage': 'GPU',
        'gpu.temperature': 'GPU temp',
        'memory.usage': 'Memory',
        'cpu.usage': 'CPU',
      }[metric],
      'secondaryTitle': secondary.isEmpty ? '' : 'CPU',
      'color': '#f2a93b',
      'showBorder': false,
      'showTitle': true,
      'showLegend': true,
      'minimum': 0,
      'maximum': 100,
      'strokeWidth': switch (kind) {
        'ring' => .06,
        'dual-ring' || 'arc' => .04,
        'bar' => .10,
        'chart' => 3 / 180,
        _ => .06,
      },
      'innerStrokeWidth': 5 / 150,
      'text': kind == 'text' ? 'ScreenBridge' : '',
      'style': {
        'look': look,
        'alignment': const ['ring', 'dual-ring', 'arc'].contains(kind) ? 'center' : 'left',
        if (kind == 'dual-ring') 'centerMetric': 'gpu.temperature',
        if (kind == 'dual-ring') 'centerLabel': 'GPU temp',
      },
    };

void main() {
  setUpAll(() async {
    final font = FontLoader('Roboto')
      ..addFont(Future.value(ByteData.sublistView(
          File('../windows/src/ScreenBridge.App/Assets/Fonts/NotoSansTC-Regular.ttf').readAsBytesSync())));
    await font.load();
    // Android resolves 'monospace' to its system mono face; the test host has
    // none, so lend it Consolas to lay the mono looks out with real glyphs.
    final mono = FontLoader('monospace')
      ..addFont(Future.value(ByteData.sublistView(File('C:/Windows/Fonts/consola.ttf').readAsBytesSync())));
    await mono.load();
  });

  for (final look in const ['instrument', 'matrix', 'minimal', 'analog', 'segment', 'terminal']) {
    testWidgets('monitor widget gallery: $look', (tester) async {
      const values = <String, Object?>{
        'gpu.usage': 73.0,
        'gpu.temperature': 67.0,
        'memory.usage': 58.0,
        'cpu.usage': 42.0,
      };
      final history = [20, 26, 25, 49, 43, 70, 55, 76, 66, 58, 61, 73, 68, 42, 47, 55]
          .map((v) => v.toDouble())
          .toList();
      // Width 0.4 of a 1080 panel; heights from the editor's FitWidget ratios.
      const w = 432.0;
      final cells = <(Map<String, dynamic>, double)>[
        (spec('ring', 'gpu.usage', look: look), w),
        (spec('dual-ring', 'gpu.usage', secondary: 'cpu.usage', look: look), w),
        (spec('arc', 'gpu.temperature', look: look), w * 105 / 200),
        (spec('value', 'cpu.usage', look: look), w * .25),
        (spec('bar', 'memory.usage', look: look), w * .28),
        (spec('chart', 'cpu.usage', look: look), w * .5),
        (spec('text', '', look: look), w * .16),
      ];
      final boundary = GlobalKey();
      await tester.binding.setSurfaceSize(const Size(1080, 1500));
      await tester.pumpWidget(
        RepaintBoundary(
          key: boundary,
          child: Container(
            color: const Color(0xff0b0b0c),
            padding: const EdgeInsets.all(72),
            child: Wrap(
              textDirection: TextDirection.ltr,
              spacing: 72,
              runSpacing: 64,
              children: [
                for (final (widget, height) in cells)
                  SizedBox(
                    width: w,
                    height: height,
                    child: CustomPaint(
                      painter: MediaWidgetPainter(spec: widget, values: values, history: history),
                    ),
                  ),
              ],
            ),
          ),
        ),
      );
      await tester.pumpAndSettle();
      expect(tester.takeException(), isNull);
      if (Platform.environment['SB_CAPTURE_UI'] != '1') return;
      await tester.runAsync(() async {
        final root = boundary.currentContext!.findRenderObject()! as RenderRepaintBoundary;
        final image = await root.toImage();
        final png = await image.toByteData(format: ui.ImageByteFormat.png);
        final out = Directory('../artifacts/mp-widgets')..createSync(recursive: true);
        File('${out.path}/after-$look.png').writeAsBytesSync(png!.buffer.asUint8List());
        image.dispose();
      });
    });
  }
}
