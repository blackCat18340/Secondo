import 'dart:io';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:secondo_receiver/receiver/controller.dart';
import 'package:secondo_receiver/receiver/models.dart';
import 'package:secondo_receiver/ui/media.dart';

void main() {
  test('a phone layout on a tablet keeps its proportion, centred', () {
    final area = mediaDesignArea(const Size(1840, 2944), 2400 / 1080, true);
    expect(area.height, closeTo(2944, 1e-6));
    expect(area.width, closeTo(2944 * 1080 / 2400, 1e-6));
    expect(area.left, closeTo((1840 - area.width) / 2, 1e-6));
    expect(area.top, closeTo(0, 1e-6));
  });

  test('a layout without a recorded proportion fills the screen', () {
    expect(mediaDesignArea(const Size(1840, 2944), 0, true),
        const Rect.fromLTWH(0, 0, 1840, 2944));
  });

  testWidgets('a full-screen background stays with the centred design', (
    tester,
  ) async {
    await tester.binding.setSurfaceSize(const Size(920, 1472));
    addTearDown(() => tester.binding.setSurfaceSize(null));
    final receiver = ReceiverController()
      ..content = ActiveComposition(
        {
          'orientation': 'portrait',
          'designAspect': 2400 / 1080,
          'layers': [
            {'cover': true},
          ],
        },
        {'0': File('background.png')},
      );
    await tester.pumpWidget(MaterialApp(home: MediaView(receiver: receiver)));
    expect(
      tester.getRect(find.byKey(const ValueKey('background.png:0'))),
      mediaDesignArea(const Size(920, 1472), 2400 / 1080, true),
    );
  });
}
