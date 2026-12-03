import 'dart:math' as math;

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:secondo_receiver/ui/deck.dart';

void main() {
  // A knob turns with the finger going round it; a fader follows a straight line.
  testWidgets('a knob follows the angle swept round its centre', (tester) async {
    double? ended;
    await tester.pumpWidget(MaterialApp(
      home: Center(
        child: SizedBox.square(
          dimension: 200,
          child: DeckLevelControl(
            cell: 200,
            level: .5,
            enabled: true,
            accent: Colors.green,
            vertical: false,
            dial: true,
            onChanged: (_) {},
            onEnd: (value) => ended = value,
          ),
        ),
      ),
    ));
    final box = tester.getTopLeft(find.byType(DeckLevelControl));
    final centre = box + knobCentre(const Size.square(200), false);
    Offset at(double degrees) =>
        centre + Offset(math.cos(degrees * math.pi / 180), math.sin(degrees * math.pi / 180)) * 60;

    // A quarter turn clockwise, left to top: a third of the 270-degree range.
    var gesture = await tester.startGesture(at(180));
    for (var degrees = 185.0; degrees <= 270; degrees += 5) {
      await gesture.moveTo(at(degrees));
    }
    await gesture.up();
    expect(ended, greaterThan(.75));
    expect(ended, lessThan(.85));

    // Back the other way the value comes down again, with no jump at the touch.
    final raised = ended!;
    gesture = await tester.startGesture(at(270));
    for (var degrees = 265.0; degrees >= 180; degrees -= 5) {
      await gesture.moveTo(at(degrees));
    }
    await gesture.up();
    expect(ended, lessThan(raised - .25));
  });
}
