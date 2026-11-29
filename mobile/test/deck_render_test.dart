import 'dart:io';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:screenbridge_receiver/receiver/controller.dart';
import 'package:screenbridge_receiver/receiver/models.dart';
import 'package:screenbridge_receiver/ui/deck.dart';

Map<String, dynamic> key(
  String id,
  int col,
  int row, {
  String control = 'key',
  int width = 1,
  int height = 1,
  bool title = false,
  bool toggle = false,
}) => {
  'id': id,
  'title': id,
  'icon': 'spotify',
  'showTitle': title,
  'column': col,
  'row': row,
  'columnSpan': width,
  'rowSpan': height,
  'control': control,
  'toggle': toggle,
  'color': '#1DB954',
};

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  setUpAll(() async {
    final font = FontLoader('Roboto')
      ..addFont(
        Future.value(
          ByteData.sublistView(
            File(
              '../windows/src/ScreenBridge.App/Assets/Fonts/NotoSansTC-Regular.ttf',
            ).readAsBytesSync(),
          ),
        ),
      );
    await font.load();
    // Monitor readings are set in the monospace family.
    final mono = FontLoader('monospace')
      ..addFont(
        Future.value(
          ByteData.sublistView(File('C:/Windows/Fonts/consola.ttf').readAsBytesSync()),
        ),
      );
    await mono.load();
    await DeckArtwork.icons;
  });
  setUp(() {
    TestWidgetsFlutterBinding
        .instance
        .platformDispatcher
        .accessibilityFeaturesTestValue = FakeAccessibilityFeatures(
      disableAnimations: true,
    );
  });
  tearDown(() {
    TestWidgetsFlutterBinding.instance.platformDispatcher
        .clearAccessibilityFeaturesTestValue();
  });

  test('toggle state shows on the LCD and sensor identity follows the rules', () {
    final off = DeckAppearance(
      {'toggle': true, 'color': '#FFB02E'},
      {'stateKnown': true, 'active': false},
    );
    final on = DeckAppearance(
      {'toggle': true, 'color': '#FFB02E'},
      {'stateKnown': true, 'active': true},
    );
    // Off greys the mark on a plain LCD; on keeps the key's colour and
    // lights the LCD with it. The cap's LED is green on, dark off.
    expect(off.ink, DeckStyle.glyphOff);
    expect(off.center, DeckStyle.lcd);
    expect(off.shown, isTrue);
    expect(off.led, isNull);
    expect(on.ink, const Color(0xffffb02e));
    expect(on.center, isNot(DeckStyle.lcd));
    expect(on.led, DeckStyle.switchOn);
    final fader = DeckAppearance(
      {'control': 'fader'},
      {'stateKnown': true, 'active': true},
    );
    expect(fader.center, DeckStyle.lcd);
    expect(fader.shown, isFalse);
    // A colour key's LED is the colour the light is set to.
    final picker = DeckAppearance(
      {'control': 'colorPicker', 'color': '#00FF00'},
      {'stateKnown': true, 'color': '#FF00A0'},
    );
    expect(picker.led, const Color(0xffff00a0));
    expect(DeckAppearance(const {}, const {}).center, DeckStyle.lcdEmpty);
    expect(deckColor('#FF1F4E63'), const Color(0xff1f4e63));
    expect(monitorKind('linear-bar'), 'linear-bar');
    expect(monitorKind('mini-chart'), 'sparkline');
    // The host says how a key image is drawn; a built-in mark has no kind.
    final images = ReceiverController()
      ..content = ActiveComposition({
        'assets': [
          {'id': 'logo', 'art': 'logo'},
          {'id': 'shot', 'art': 'photo'},
        ],
      }, {});
    expect(deckArt(images, 'asset:logo'), 'logo');
    expect(deckArt(images, 'asset:shot'), 'photo');
    expect(deckArt(images, 'play'), '');
    // Ring and dual ring were dropped; saved keys draw as the arc.
    expect(monitorKind('circle'), 'arc');
    expect(monitorKind('dual-ring'), 'arc');
    expect(monitorKind('text'), 'text');
    expect(monitorIcon('gpu.temperature'), 'gpu');
    expect(monitorIcon('memory.used'), 'memory');
    expect(
      trackListCaption('idle', ReceiverController()),
      'Start playback on this PC',
    );
  });

  test(
    'every shared Windows glyph parses, including palette and sun',
    () async {
      final icons = await DeckArtwork.icons;
      for (final name in icons.keys) {
        expect(DeckIconPainter.forName(name), isNotNull, reason: name);
      }
      expect(
        DeckIconPainter.forName('NEXT'),
        same(DeckIconPainter.forName('next')),
      );
      // A drawing once shared by two different functions is split: each
      // key says what it does.
      for (final (a, b) in [
        ('lightmode', 'palette'),
        ('volumeup', 'volume'),
        ('appvolume', 'volume'),
        ('desktop', 'displayinternal'),
        ('displayextend', 'displayduplicate'),
        ('preview', 'visibility'),
        ('smarthome', 'home'),
      ]) {
        expect(DeckArtwork.pathFor(a), isNot(DeckArtwork.pathFor(b)), reason: a);
      }
      expect(
        DeckArtwork.pathFor('brightness'),
        isNot(DeckArtwork.pathFor('palette')),
      );
      expect(DeckIconPainter.forName('missing-icon'), isNull);
      expect(
        deckIsLightMode({
          'actions': [
            {
              'Type': 'smarthome',
              'Settings': {'capability': 'lightMode'},
            },
          ],
        }),
        isTrue,
      );
      expect(
        deckIsLightMode({
          'actions': [
            {
              'type': 'smarthome',
              'settings': {'capability': 'lightMode'},
            },
          ],
        }),
        isTrue,
      );
    },
  );

  testWidgets('a track row shows the cover the PC sent, offline', (tester) async {
    // A phone on USB alone has no internet: the PC sends the cover with
    // the row, and the row must draw that rather than fetch the URL.
    const pixel =
        'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=';
    await tester.pumpWidget(
      MaterialApp(
        home: Center(
          child: SizedBox(
            width: 480,
            height: 480,
            child: DeckKey(
              spec: key('Tracks', 0, 0, control: 'trackList', width: 3, height: 3),
              state: const {
                'trackList': {
                  'rows': [
                    {
                      'id': 'a',
                      'title': 'Full Speed Ahead',
                      'artist': 'Jorge Rivera-Herrans',
                      'imageUrl': 'https://i.scdn.co/image/cover',
                      'imageData': pixel,
                    },
                  ],
                },
              },
              receiver: ReceiverController(),
              activate: (_) {},
            ),
          ),
        ),
      ),
    );
    await tester.pump();
    final images = tester.widgetList<Image>(find.byType(Image)).map((image) => image.image).toList();
    expect(images.whereType<MemoryImage>(), hasLength(1));
    expect(images.whereType<NetworkImage>(), isEmpty);
  });

  testWidgets('a key draws its icon at its own size', (tester) async {
    Future<Size> glyphAt(double? scale) async {
      await tester.pumpWidget(
        MaterialApp(
          home: Center(
            child: SizedBox.square(
              dimension: 160,
              child: DeckKey(
                spec: {
                  ...key('Previous', 0, 0),
                  'iconScale': ?scale,
                },
                state: const {},
                receiver: ReceiverController(),
                activate: (_) {},
              ),
            ),
          ),
        ),
      );
      await tester.pumpAndSettle();
      final glyph = find.byWidgetPredicate(
        (w) => w is CustomPaint && w.painter is DeckIconPainter,
      );
      return tester.getSize(glyph);
    }

    final normal = await glyphAt(null);
    expect((await glyphAt(1.5)).width, closeTo(normal.width * 1.5, .5));
    expect((await glyphAt(.5)).width, closeTo(normal.width * .5, .5));
    // Out of range clamps to the slider's ends.
    expect((await glyphAt(9)).width, closeTo(normal.width * 1.5, .5));
  });

  testWidgets(
    'inactive glyphs keep configured colour and sliders commit drag intent',
    (tester) async {
      final values = <double>[], commits = <double>[];
      await tester.pumpWidget(
        MaterialApp(
          home: Center(
            child: SizedBox.square(
              dimension: 160,
              child: DeckKey(
                spec: key('Previous', 0, 0),
                state: const {'active': false},
                receiver: ReceiverController(),
                activate: (_) {},
              ),
            ),
          ),
        ),
      );
      await tester.pumpAndSettle();
      final glyph = tester
          .widgetList<CustomPaint>(find.byType(CustomPaint))
          .map((w) => w.painter)
          .whereType<DeckIconPainter>()
          .single;
      expect(glyph.color, const Color(0xff1db954));
      await tester.pumpWidget(
        MaterialApp(
          home: Center(
            child: SizedBox.square(
              dimension: 160,
              child: DeckLevelControl(
                cell: 160,
                level: .3,
                enabled: true,
                accent: Colors.green,
                vertical: true,
                onChanged: values.add,
                onEnd: commits.add,
              ),
            ),
          ),
        ),
      );
      final center = tester.getCenter(find.byType(DeckLevelControl));
      final drag = await tester.startGesture(center);
      await drag.moveBy(
        const Offset(0, -20),
      ); // Cross touch slop, then move in the same direction.
      await drag.moveBy(const Offset(0, -40));
      await tester.pump();
      await drag.up();
      await tester.pump();
      expect(values, isNotEmpty);
      expect(values.last, greaterThan(.3));
      expect(commits.single, values.last);
    },
  );
}
