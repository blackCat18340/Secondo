import 'dart:convert';
import 'dart:io';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';
import 'package:flutter/rendering.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:screenbridge_receiver/ui/deck.dart';
import 'package:screenbridge_receiver/ui/media_widget.dart';

/// Renders artifacts/mp-templates/templates.json -- each template in every
/// look, drawn by the real painter -- to artifacts/mp-templates/render.
/// Only runs with SB_CAPTURE_UI=1; it is a review tool, not a check.
void main() {
  final source = File('../artifacts/mp-templates/templates.json');
  if (Platform.environment['SB_CAPTURE_UI'] != '1' || !source.existsSync()) return;
  final data = jsonDecode(source.readAsStringSync()) as Map<String, dynamic>;
  final values = (data['values'] as Map<String, dynamic>)
      .map((k, v) => MapEntry(k, (v as num).toDouble() as Object?));
  final history = (data['history'] as Map<String, dynamic>).map((k, v) =>
      MapEntry(k, [for (final n in v as List) (n as num).toDouble()]));

  setUpAll(() async {
    final font = FontLoader('Roboto')
      ..addFont(Future.value(ByteData.sublistView(
          File('../windows/src/ScreenBridge.App/Assets/Fonts/NotoSansTC-Regular.ttf').readAsBytesSync())));
    await font.load();
    final mono = FontLoader('monospace')
      ..addFont(Future.value(ByteData.sublistView(File('C:/Windows/Fonts/consola.ttf').readAsBytesSync())));
    await mono.load();
  });

  const size = Size(540, 1200);
  for (final template in (data['templates'] as List).cast<Map<String, dynamic>>()) {
    testWidgets('template ${template['id']}', (tester) async {
      await tester.binding.setSurfaceSize(size);
      final photo = template['photo'] as String?;
      final bytes = photo == null ? null : File('../artifacts/mp-templates/$photo').readAsBytesSync();
      for (final look in MediaWidgetStyle.looks) {
        final boundary = GlobalKey();
        await tester.pumpWidget(
          Directionality(
            textDirection: TextDirection.ltr,
            child: RepaintBoundary(
              key: boundary,
              child: SizedBox.fromSize(
                size: size,
                child: Stack(children: [
                  Positioned.fill(child: ColoredBox(color: deckColor(template['background']))),
                  if (bytes != null) Positioned.fill(child: Image.memory(bytes, fit: BoxFit.cover)),
                  if (bytes != null)
                    Positioned.fill(
                        child: ColoredBox(
                            color: Colors.black.withAlpha(((template['dim'] as num) * 255).round()))),
                  for (final widget in (template['widgets'] as List).cast<Map<String, dynamic>>())
                    _place(widget, look, size, values, history),
                ]),
              ),
            ),
          ),
        );
        if (bytes != null) {
          await tester.runAsync(() async {
            for (final element in find.byType(Image).evaluate()) {
              await precacheImage((element.widget as Image).image, element);
            }
          });
        }
        await tester.pump();
        expect(tester.takeException(), isNull);
        await tester.runAsync(() async {
          final root = boundary.currentContext!.findRenderObject()! as RenderRepaintBoundary;
          final image = await root.toImage();
          final png = await image.toByteData(format: ui.ImageByteFormat.png);
          final out = Directory('../artifacts/mp-templates/render')..createSync(recursive: true);
          File('${out.path}/${template['id']}-$look.png').writeAsBytesSync(png!.buffer.asUint8List());
          image.dispose();
        });
      }
    });
  }
}

/// A widget's box comes off the panel's short edge, centred on its point.
Widget _place(Map<String, dynamic> spec, String look, Size panel,
    Map<String, Object?> values, Map<String, List<double>> history) {
  final edge = panel.shortestSide;
  final w = (spec['width'] as num) * edge, h = (spec['height'] as num) * edge;
  final styled = {
    ...spec,
    'style': {...(spec['style'] as Map<String, dynamic>), 'look': look},
  };
  return Positioned(
    left: (spec['centerX'] as num) * panel.width - w / 2,
    top: (spec['centerY'] as num) * panel.height - h / 2,
    width: w,
    height: h,
    child: CustomPaint(
      painter: MediaWidgetPainter(
        spec: styled,
        values: values,
        history: history[spec['metric']] ?? const [],
      ),
    ),
  );
}
