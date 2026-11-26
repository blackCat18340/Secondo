import 'dart:convert';
import 'dart:io';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';
import 'package:flutter/rendering.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:screenbridge_receiver/main.dart';
import 'package:screenbridge_receiver/receiver/controller.dart';
import 'package:screenbridge_receiver/receiver/models.dart';
import 'package:screenbridge_receiver/ui/color_picker.dart';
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

Future<void> evidence(
  WidgetTester tester,
  GlobalKey boundary,
  String name,
  Size size,
) async {
  if (Platform.environment['SB_CAPTURE_UI'] != '1') return;
  await tester.runAsync(() async {
    final dir = Directory('../artifacts/deck-render-review')
      ..createSync(recursive: true);
    final root =
        boundary.currentContext!.findRenderObject()! as RenderRepaintBoundary;
    final image = await root.toImage();
    final bytes = await image.toByteData(format: ui.ImageByteFormat.png);
    File('${dir.path}/fixture-$name.png')
        .writeAsBytesSync(bytes!.buffer.asUint8List());
    image.dispose();
    final children = find.byType(DeckKey).evaluate().map((element) {
      final box = element.renderObject! as RenderBox,
          widget = element.widget as DeckKey;
      final at = box.localToGlobal(Offset.zero);
      return {
        'type': widget.spec['control'] == 'fader' ? 'Slider' : 'Button',
        'label': widget.spec['title'],
        'frame': {
          'x': at.dx,
          'y': at.dy,
          'width': box.size.width,
          'height': box.size.height,
        },
      };
    }).toList();
    for (final label in ['Home', 'Previous page', 'Next page']) {
      final target = find.bySemanticsLabel(label);
      if (target.evaluate().isEmpty) continue;
      final rect = tester.getRect(target);
      children.add({
        'type': 'Button',
        'label': label,
        'frame': {
          'x': rect.left,
          'y': rect.top,
          'width': rect.width,
          'height': rect.height,
        },
      });
    }
    File('${dir.path}/fixture-$name.json').writeAsStringSync(
      jsonEncode([
        {
          'type': 'Application',
          'frame': {'x': 0, 'y': 0, 'width': size.width, 'height': size.height},
          'children': children,
        },
      ]),
    );
  });
}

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

  testWidgets(
    '8 by 3 deck paints full palettes, configured monitors and hidden Spotify labels',
    (tester) async {
      final receiver = ReceiverController()
        ..ready = true
        ..mode = ReceiverMode.deck;
      final pages = [
        {
          'id': 'main',
          'buttons': [
            key('GPU usage', 5, 0, width: 2, title: true),
            key('Temp', 7, 0, title: true),
            key('CPU usage', 5, 1, width: 2, title: true),
            key('Memory usage', 5, 2, width: 2, title: true),
          ],
        },
        {
          'id': 'sfx',
          'buttons': [
            for (var i = 0; i < 5; i++)
              key(
                ['fahhh', 'pipe', 'jojo', 'DC call', 'line'][i],
                i,
                0,
                title: true,
              ),
            // Knobs sit on the panel with no cap, square at 1x1 and 2x2; a
            // picture fills its key.
            key('Knob', 6, 0, control: 'dial', title: true),
            key('Master', 5, 1, control: 'dial', width: 2, height: 2, title: true),
            {...key('Photo', 0, 1, title: true), 'icon': 'asset:photo'},
          ],
        },
        {
          'id': 'spotify',
          'buttons': [
            key('Now playing', 0, 0, width: 3, height: 2),
            key('Previous', 0, 2),
            key('Play/pause', 1, 2, toggle: true),
            key('Next', 2, 2),
            key('Tracks', 3, 0, control: 'trackList', width: 3, height: 3),
            key('Playlist', 6, 0),
            key('Volume', 7, 0, control: 'fader', height: 2, title: true),
            key('Repeat', 7, 2, toggle: true),
          ],
        },
        {
          'id': 'lights',
          'buttons': [
            for (final col in [0, 4]) ...[
              key('Power $col', col, 0, toggle: true),
              {
                ...key('Mode $col', col, 1),
                'actions': [
                  {
                    'Type': 'smarthome',
                    'Settings': {'capability': 'lightMode'},
                  },
                ],
              },
              key(
                'Colour $col',
                col + 1,
                0,
                control: 'color',
                width: 2,
                height: 3,
              ),
              key('Brightness $col', col, 2, control: 'fader'),
              {
                ...key(
                  'Temperature $col',
                  col + 3,
                  0,
                  control: 'fader',
                  height: 3,
                ),
                'colorMode': 'temperature',
                'minimum': 2700,
                'maximum': 6500,
              },
            ],
          ],
        },
      ];
      // One of each kept style: bar, history, the arc a saved ring now
      // draws as, and plain text.
      const kinds = {
        'GPU usage': 'linear-bar',
        'CPU usage': 'sparkline',
        'Memory usage': 'ring',
        'Temp': 'text',
      };
      for (final label in kinds.keys) {
        receiver.states[label] = {
          'title': label == 'Temp' ? '36°C' : '48%',
          'monitor': {
            'label': label,
            'metric': label.startsWith('GPU') ? 'gpu.usage' : 'cpu.usage',
            'visualization': kinds[label],
            'history': [20, 26, 25, 49, 43, 70, 55, 76, 66, 58, 61, 73, 68, 42, 47, 55, 50, 62, 58, 64, 60, 52, 57, 48],
            'value': label == 'Temp' ? 36 : 48,
            'unit': label == 'Temp' ? '°C' : '%',
            'color': '#34D6C4',
            'minimum': 0,
            'maximum': 100,
          },
        };
      }
      receiver.states['Now playing'] = {
        'title': 'Remember Me (from the series Arcane League of Legends)',
        'subtitle': 'd4vd',
        'progress': .45,
        'active': true,
      };
      receiver.states['Play/pause'] = {
        'title': 'Spotify play/pause',
        'active': true,
        'stateKnown': true,
        'icon': 'pause',
      };
      receiver.states['Volume'] = {'level': .72, 'enabled': true};
      receiver.states['Repeat'] = {'active': false, 'stateKnown': true};
      receiver.states['Tracks'] = {
        'trackList': {'message': 'loading', 'rows': <dynamic>[]},
      };
      for (final col in [0, 4]) {
        receiver.states['Power $col'] = {
          'active': col == 0,
          'stateKnown': true,
        };
        receiver.states['Mode $col'] = {
          'title': col == 0 ? 'Colour' : 'White',
          'active': col == 0,
          'stateKnown': true,
          'icon': col == 0 ? 'palette' : 'brightness',
        };
        receiver.states['Colour $col'] = {
          'color': '#1DB954',
          'enabled': col == 0,
          'stateKnown': true,
        };
        receiver.states['Brightness $col'] = {
          'level': .65,
          'active': true,
          'stateKnown': true,
        };
        receiver.states['Temperature $col'] = {
          'level': col == 0 ? .25 : .8,
          'active': true,
          'stateKnown': true,
        };
      }
      receiver.states['Knob'] = {'level': .65, 'enabled': true};
      receiver.states['Master'] = {'level': .72, 'enabled': true};
      receiver.content = ActiveComposition({
        'columns': 8,
        'rows': 3,
        'frameColor': '#000000',
        'panelOpacity': .65,
        'displayLanguage': 'en-US',
        'pages': pages,
        'assets': [
          {'id': 'photo', 'art': 'photo'},
        ],
      }, {'photo': File('../artifacts/mp-templates/bg1.jpg')});
      for (final size in [const Size(844, 390), const Size(1024, 768)]) {
        // Both LCD looks get drawn: glass at the phone size, pixels at the
        // tablet size.
        receiver.content!.layout['lcdStyle'] = size.width > 900 ? 'pixels' : 'glass';
        await tester.binding.setSurfaceSize(size);
        final boundary = GlobalKey();
        await tester.pumpWidget(
          RepaintBoundary(
            key: boundary,
            child: ScreenBridgeApp(controller: receiver, start: false),
          ),
        );
        await tester.pumpAndSettle();
        for (final name in ['main', 'sfx', 'spotify', 'lights']) {
          expect(tester.takeException(), isNull);
          // File images decode off the test clock; let them land before
          // the capture so a picture key shows its picture.
          await tester.runAsync(() async {
            for (final element in find.byType(Image).evaluate()) {
              final image = (element.widget as Image).image;
              if (image is! FileImage) continue;
              await precacheImage(image, element)
                  .timeout(const Duration(seconds: 5), onTimeout: () {});
            }
          });
          await tester.pump();
          await evidence(tester, boundary, '$name-${size.width.toInt()}', size);
          for (final element in find.byType(DeckKey).evaluate()) {
            final box = element.renderObject! as RenderBox;
            expect(box.size.shortestSide, greaterThan(44));
          }
          if (name == 'main') {
            // Name and reading are both painted on the key's LCD, once.
            expect(find.text('48%'), findsNothing);
            final painter = tester
                .widgetList<CustomPaint>(find.byType(CustomPaint))
                .map((w) => w.painter)
                .whereType<DeckMetricPainter>()
                .first;
            expect(painter.label, 'GPU usage');
            expect(monitorKind(painter.spec['visualization']), 'linear-bar');
          }
          if (name == 'spotify') {
            expect(find.text('Spotify play/pause'), findsNothing);
            expect(find.text('Loading tracks…'), findsOneWidget);
            expect(find.byType(Slider), findsNothing);
            final playback = tester.widget<DeckPlaybackFace>(
              find.byType(DeckPlaybackFace),
            );
            expect(playback.wide, isTrue);
            expect(playback.progress, .45);
          }
          if (name == 'lights') {
            // The light-mode key is its art and title; no MODE caption.
            expect(find.text('MODE'), findsNothing);
            expect(find.text('Colour'), findsOneWidget);
            expect(find.text('White'), findsOneWidget);
            final palettes = find.byWidgetPredicate(
              (w) => w is CustomPaint && w.painter is DeckColorPainter,
            );
            expect(palettes, findsNWidgets(2));
            for (final element in palettes.evaluate()) {
              expect(
                (element.renderObject! as RenderBox).size.shortestSide,
                greaterThan(100),
              );
            }
            await tester.runAsync(() async {
              final root =
                  boundary.currentContext!.findRenderObject()!
                      as RenderRepaintBoundary;
              final image = await root.toImage();
              final bytes = (await image.toByteData(
                format: ui.ImageByteFormat.rawRgba,
              ))!.buffer.asUint8List();
              final rect = tester.getRect(palettes.first);
              int channel(double fx, double fy, int c) =>
                  bytes[((rect.top + rect.height * fy).toInt() * image.width +
                              (rect.left + rect.width * fx).toInt()) *
                          4 +
                      c];
              // A real sized palette paints different hue columns, rather than a zero-size canvas.
              expect(channel(.05, .15, 0), greaterThan(channel(.05, .15, 1)));
              expect(channel(.35, .15, 1), greaterThan(channel(.35, .15, 0)));
              image.dispose();
            });
          }
          if (name != 'lights') {
            await tester.tap(find.bySemanticsLabel('Next page'));
            await tester.pumpAndSettle();
          }
        }
        await tester.pumpWidget(const SizedBox());
      }
      await tester.binding.setSurfaceSize(null);
    },
  );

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
