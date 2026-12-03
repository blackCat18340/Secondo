import 'dart:convert';
import 'dart:io';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';
import 'package:flutter/rendering.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:secondo_receiver/main.dart';
import 'package:secondo_receiver/receiver/controller.dart';
import 'package:secondo_receiver/receiver/models.dart';

import 'dart:math' as math;

import 'package:secondo_receiver/ui/deck.dart';
import 'package:secondo_receiver/ui/color_picker.dart';
import 'package:secondo_receiver/ui/media_widget.dart';

Future<void> captureReceiver(
  WidgetTester tester,
  GlobalKey boundary,
  String name,
  Size size,
) async {
  if (Platform.environment['SB_CAPTURE_UI'] != '1') return;
  final prefix = Platform.environment['SB_CAPTURE_UI_PREFIX'];
  if (prefix != null && !name.startsWith(prefix)) return;
  // Asset decoding can outlive pumpAndSettle's scheduled frames. Wait for the
  // actual image before saving the production render.
  await tester.runAsync(() async {
    for (final element in find.byType(Image).evaluate()) {
      await precacheImage((element.widget as Image).image, element);
    }
  });
  await tester.pump();
  await tester.runAsync(() async {
    final root =
        boundary.currentContext!.findRenderObject()! as RenderRepaintBoundary;
    final rendered = await root.toImage();
    final png = await rendered.toByteData(format: ui.ImageByteFormat.png);
    final output = Directory(
      Platform.environment['SB_UI_OUTPUT'] ??
          '../artifacts/flutter-migration/ui',
    )..createSync(recursive: true);
    final path = '${output.path}/$name-${size.width.toInt()}';
    File('$path.png').writeAsBytesSync(png!.buffer.asUint8List());
    rendered.dispose();
    final elements = <Map<String, dynamic>>[];
    for (final element
        in find
            .byWidgetPredicate(
              (w) =>
                  w is Text ||
                  w is Image ||
                  w is PopupMenuButton<String> ||
                  w is FilledButton ||
                  w is OutlinedButton ||
                  w is TextButton ||
                  w is CheckboxListTile,
            )
            .evaluate()) {
      final box = element.renderObject;
      if (box is! RenderBox || !box.hasSize || box.size.isEmpty) continue;
      final at = box.localToGlobal(Offset.zero), w = element.widget;
      final label = switch (w) {
        Text() => w.data ?? '',
        PopupMenuButton<String>() => w.tooltip ?? '',
        CheckboxListTile() => (w.title as Text?)?.data ?? '',
        ButtonStyleButton() =>
          find
              .descendant(of: find.byWidget(w), matching: find.byType(Text))
              .evaluate()
              .map((child) => (child.widget as Text).data ?? '')
              .join(' '),
        _ => 'Secondo icon',
      };
      elements.add({
        'type': w is Text
            ? 'StaticText'
            : w is Image
            ? 'Image'
            : 'Button',
        'label': label,
        'frame': {
          'x': at.dx,
          'y': at.dy,
          'width': box.size.width,
          'height': box.size.height,
        },
      });
    }
    File('$path.json').writeAsStringSync(
      jsonEncode([
        {
          'type': 'Application',
          'frame': {'x': 0, 'y': 0, 'width': size.width, 'height': size.height},
          'children': elements,
        },
      ]),
    );
  });
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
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
  setUpAll(() async {
    final loader = FontLoader('Roboto')
      ..addFont(
        Future.value(
          ByteData.sublistView(
            File(
              '../windows/src/Secondo.App/Assets/Fonts/NotoSansTC-Regular.ttf',
            ).readAsBytesSync(),
          ),
        ),
      );
    final material = FontLoader('MaterialIcons')
      ..addFont(
        Future.value(
          ByteData.sublistView(
            File(
              '${Platform.environment['FLUTTER_ROOT']}/bin/cache/artifacts/material_fonts/MaterialIcons-Regular.otf',
            ).readAsBytesSync(),
          ),
        ),
      );
    await loader.load();
    await material.load();
    // Knob and monitor readings are set in the monospace family.
    final mono = FontLoader('monospace')
      ..addFont(
        Future.value(
          ByteData.sublistView(File('C:/Windows/Fonts/consola.ttf').readAsBytesSync()),
        ),
      );
    await mono.load();
    await DeckArtwork.icons;
    expect((await DeckArtwork.icons).containsKey('brightness'), true);
  });
  testWidgets('waiting, pairing and retry fit small phones and tablets', (
    tester,
  ) async {
    final receiver = ReceiverController()
      ..ready = true
      ..info = {'deviceName': 'iPad'};
    for (final size in [
      const Size(320, 568),
      const Size(390, 844),
      const Size(844, 390),
      const Size(1024, 768),
    ]) {
      final boundary = GlobalKey();
      await tester.binding.setSurfaceSize(size);
      await tester.pumpWidget(
        RepaintBoundary(
          key: boundary,
          child: SecondoApp(controller: receiver, start: false),
        ),
      );
      await tester.pumpAndSettle();
      expect(tester.takeException(), isNull);
      expect(find.text('Secondo'), findsOneWidget);
      expect(find.text('iPad'), findsNothing);
      expect(find.text('Licenses'), findsNothing);
      expect(find.text('Forget paired computers'), findsNothing);
      expect(find.byKey(const ValueKey('receiver-status')), findsNothing);
      expect(
        tester.getRect(find.byTooltip('More options')).center.dx,
        lessThan(60),
      );
      await captureReceiver(tester, boundary, 'dialog-waiting', size);
      await tester.tap(find.byTooltip('More options'));
      await tester.pumpAndSettle();
      expect(find.text('Licenses'), findsOneWidget);
      await captureReceiver(tester, boundary, 'dialog-options', size);
      await tester.tap(find.text('Forget paired computers'));
      await tester.pumpAndSettle();
      expect(find.text('Forget paired computers?'), findsOneWidget);
      expect(tester.takeException(), isNull);
      await captureReceiver(tester, boundary, 'dialog-forget', size);
      await tester.tap(find.text('Cancel'));
      await tester.pumpAndSettle();
      expect(find.text('Forget paired computers?'), findsNothing);
      receiver.pairing(
        PairingPrompt(
          host: 'Windows PC',
          code: '123456',
          expiresAt: DateTime.now().add(const Duration(seconds: 90)),
          respond: (_, _) {},
        ),
      );
      await tester.pumpAndSettle();
      expect(find.byKey(const ValueKey('pairing-code')), findsOneWidget);
      expect(find.byType(TextField), findsNothing);
      expect(tester.takeException(), isNull);
      await captureReceiver(tester, boundary, 'pairing', size);
      receiver.pairing(null);
      receiver.error = 'Network unavailable';
      receiver.notifyListeners();
      await tester.pumpAndSettle();
      // Reconnection keeps the minimal waiting screen. A failure to listen
      // on the local network still provides an actionable retry.
      expect(find.byKey(const ValueKey('receiver-status')), findsNothing);
      expect(find.text('Network unavailable'), findsNothing);
      receiver.discoveryError = 'NSD unavailable';
      receiver.notifyListeners();
      await tester.pumpAndSettle();
      expect(find.text('Retry'), findsOneWidget);
      expect(tester.takeException(), isNull);
      await captureReceiver(tester, boundary, 'dialog-error', size);
      receiver.error = '';
      receiver.discoveryError = '';
    }
    await tester.binding.setSurfaceSize(null);
  });
  testWidgets('Chinese confirmation fits compact screens and Escape cancels', (
    tester,
  ) async {
    final receiver = ReceiverController()
      ..ready = true
      ..content = const ActiveComposition({'displayLanguage': 'zh-TW'}, {});
    for (final size in [
      const Size(320, 568),
      const Size(390, 844),
      const Size(568, 320),
      const Size(1024, 768),
    ]) {
      final boundary = GlobalKey();
      await tester.binding.setSurfaceSize(size);
      await tester.pumpWidget(
        RepaintBoundary(
          key: boundary,
          child: SecondoApp(controller: receiver, start: false),
        ),
      );
      await tester.pumpAndSettle();
      await tester.tap(find.byTooltip('更多選項'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('清除配對紀錄'));
      await tester.pumpAndSettle();
      expect(find.text('清除已配對的電腦？'), findsOneWidget);
      final cancel = tester.getRect(find.widgetWithText(OutlinedButton, '取消'));
      final confirm = tester.getRect(find.widgetWithText(FilledButton, '清除'));
      expect(cancel.top, confirm.top);
      expect(cancel.height, greaterThanOrEqualTo(48));
      expect(cancel.bottom, lessThanOrEqualTo(size.height));
      expect(tester.takeException(), isNull);
      await captureReceiver(tester, boundary, 'dialog-forget-zh', size);
      await tester.sendKeyEvent(LogicalKeyboardKey.escape);
      await tester.pumpAndSettle();
      expect(find.text('清除已配對的電腦？'), findsNothing);
    }
    await tester.binding.setSurfaceSize(null);
  });
  testWidgets('pairing requires a choice and resets for a new request', (
    tester,
  ) async {
    final answers = <(bool, bool)>[];
    final receiver = ReceiverController()..ready = true;
    void request(String code) => receiver.pairing(
      PairingPrompt(
        host: 'Windows PC',
        code: code,
        expiresAt: DateTime.now().add(const Duration(seconds: 90)),
        respond: (approved, remember) => answers.add((approved, remember)),
      ),
    );
    request('012345');
    await tester.pumpWidget(
      SecondoApp(controller: receiver, start: false),
    );
    await tester.pumpAndSettle();
    expect(answers, isEmpty);
    final code = tester.widget<Semantics>(
      find.byKey(const ValueKey('pairing-code')),
    );
    expect(code.properties.value, '0 1 2 3 4 5');
    expect(code.properties.readOnly, true);
    await tester.tap(find.byType(CheckboxListTile));
    await tester.tap(find.text('Pair'));
    await tester.pumpAndSettle();
    expect(answers, [(true, false)]);
    expect(
      tester
          .widget<FilledButton>(find.widgetWithText(FilledButton, 'Waiting'))
          .onPressed,
      isNull,
    );
    request('654321');
    await tester.pumpAndSettle();
    expect(find.text('Pair'), findsOneWidget);
    expect(
      tester.widget<CheckboxListTile>(find.byType(CheckboxListTile)).value,
      true,
    );
    await tester.sendKeyEvent(LogicalKeyboardKey.escape);
    await tester.pumpAndSettle();
    expect(answers, [(true, false), (false, false)]);
    request('123456');
    await tester.pumpAndSettle();
    await tester.binding.handlePopRoute();
    await tester.pumpAndSettle();
    expect(answers.last, (false, false));
    expect(answers.length, 3);
    expect(tester.takeException(), isNull);
  });
  testWidgets('pairing keeps long names and large text usable', (tester) async {
    addTearDown(() async {
      tester.binding.platformDispatcher.clearTextScaleFactorTestValue();
      await tester.binding.setSurfaceSize(null);
    });
    for (final chinese in [false, true]) {
      final receiver = ReceiverController()
        ..ready = true
        ..content = ActiveComposition({
          'displayLanguage': chinese ? 'zh-TW' : 'en-US',
        }, {});
      receiver.pairing(
        PairingPrompt(
          host: chinese
              ? '客廳的 Windows 工作站與遊戲電腦'
              : 'LIVING-ROOM-WINDOWS-WORKSTATION-2026',
          code: '012345',
          expiresAt: DateTime.now().add(const Duration(seconds: 90)),
          respond: (_, _) {},
        ),
      );
      for (final size in [
        const Size(320, 568),
        const Size(568, 320),
        const Size(1024, 768),
      ]) {
        tester.binding.platformDispatcher.textScaleFactorTestValue = 2;
        await tester.binding.setSurfaceSize(size);
        final boundary = GlobalKey();
        await tester.pumpWidget(
          RepaintBoundary(
            key: boundary,
            child: SecondoApp(controller: receiver, start: false),
          ),
        );
        await tester.pumpAndSettle();
        expect(tester.takeException(), isNull);
        expect(find.textContaining(receiver.prompt!.host), findsOneWidget);
        final cancel = find.widgetWithText(
          OutlinedButton,
          chinese ? '取消' : 'Cancel',
        );
        final pair = find.widgetWithText(FilledButton, chinese ? '配對' : 'Pair');
        for (final button in [cancel, pair]) {
          final label = find.descendant(
            of: button,
            matching: find.byType(Text),
          );
          final paragraph = tester.renderObject<RenderParagraph>(label);
          final value = tester.widget<Text>(label).data!;
          final lines = paragraph
              .getBoxesForSelection(
                TextSelection(baseOffset: 0, extentOffset: value.length),
              )
              .map((box) => box.top.round())
              .toSet();
          expect(
            lines.length,
            1,
            reason: 'Action labels must remain whole at 200% text size',
          );
        }
        expect(
          tester.getSize(cancel).height,
          closeTo(tester.getSize(pair).height, .01),
        );
        expect(
          tester.getRect(cancel).top,
          closeTo(tester.getRect(pair).top, .01),
          reason: 'Every screen size keeps the same side-by-side B actions',
        );
        expect(
          tester.getRect(cancel).bottom,
          lessThanOrEqualTo(size.height),
          reason: 'Both actions must be fully visible before scrolling',
        );
        expect(tester.getRect(pair).bottom, lessThanOrEqualTo(size.height));
        await captureReceiver(
          tester,
          boundary,
          'pairing-large-${chinese ? 'zh' : 'en'}',
          size,
        );
        await tester.ensureVisible(cancel);
        await tester.pumpAndSettle();
        expect(tester.getRect(cancel).bottom, lessThanOrEqualTo(size.height));
        expect(tester.takeException(), isNull);
        if (size.height == 320) {
          await captureReceiver(
            tester,
            boundary,
            'pairing-large-${chinese ? 'zh' : 'en'}-actions',
            size,
          );
        }
      }
    }
  });
  testWidgets(
    'only an overflowing pairing name moves, the request stays fixed',
    (tester) async {
      tester.binding.platformDispatcher.accessibilityFeaturesTestValue =
          FakeAccessibilityFeatures(disableAnimations: false);
      await tester.binding.setSurfaceSize(const Size(390, 844));
      addTearDown(() => tester.binding.setSurfaceSize(null));
      final receiver = ReceiverController()
        ..ready = true
        ..content = const ActiveComposition({'displayLanguage': 'zh-TW'}, {});
      const longName = 'LENOVO TB373FU Living Room Windows Workstation 2026';
      void request(String name) => receiver.pairing(
        PairingPrompt(
          host: name,
          code: '123456',
          expiresAt: DateTime.now().add(const Duration(seconds: 90)),
          respond: (_, _) {},
        ),
      );
      request(longName);
      final boundary = GlobalKey();
      await tester.pumpWidget(
        RepaintBoundary(
          key: boundary,
          child: SecondoApp(controller: receiver, start: false),
        ),
      );
      await tester.pump();
      final status = find.byKey(const ValueKey('pairing-request'));
      final name = find.descendant(
        of: find.byKey(const ValueKey('pairing-device-name')),
        matching: find.text(longName),
      );
      final statusBefore = tester.getRect(status);
      final nameBefore = tester.getTopLeft(name);
      await captureReceiver(
        tester,
        boundary,
        'pairing-marquee-start',
        const Size(390, 844),
      );
      await tester.pump(const Duration(seconds: 4));
      expect(tester.getTopLeft(name).dx, lessThan(nameBefore.dx - 1));
      expect(tester.getRect(status), statusBefore);
      expect(find.text('要求配對'), findsOneWidget);
      await captureReceiver(
        tester,
        boundary,
        'pairing-marquee-moving',
        const Size(390, 844),
      );
      tester.binding.platformDispatcher.accessibilityFeaturesTestValue =
          FakeAccessibilityFeatures(disableAnimations: true);
      await tester.pump();
      final stoppedAt = tester.getTopLeft(name);
      await tester.pump(const Duration(seconds: 4));
      expect(tester.getTopLeft(name), stoppedAt);
      request('PC');
      tester.binding.platformDispatcher.accessibilityFeaturesTestValue =
          FakeAccessibilityFeatures(disableAnimations: false);
      await tester.pumpAndSettle();
      final shortName = find.text('PC');
      final shortBefore = tester.getTopLeft(shortName);
      await tester.pump(const Duration(seconds: 4));
      expect(tester.getTopLeft(shortName), shortBefore);
      expect(tester.takeException(), isNull);
    },
  );
  testWidgets('a key dispatches short, double and long presses separately', (
    tester,
  ) async {
    final gestures = <String>[];
    await tester.pumpWidget(
      MaterialApp(
        home: Center(
          child: SizedBox(
            width: 160,
            height: 160,
            child: DeckKey(
              spec: const {
                'id': 'sound',
                'title': 'Play sound',
                'icon': 'sound',
                'showTitle': true,
                'hasDouble': true,
                'hasLong': true,
              },
              state: const {},
              receiver: ReceiverController(),
              activate: gestures.add,
            ),
          ),
        ),
      ),
    );
    await tester.pumpAndSettle();
    await tester.tap(find.byType(DeckKey));
    await tester.pump(const Duration(milliseconds: 350));
    expect(gestures, ['press']);
    await tester.tap(find.byType(DeckKey));
    await tester.pump(const Duration(milliseconds: 80));
    await tester.tap(find.byType(DeckKey));
    await tester.pump(const Duration(milliseconds: 350));
    expect(gestures, ['press', 'double']);
    await tester.longPress(find.byType(DeckKey));
    await tester.pump();
    expect(gestures, ['press', 'double', 'long']);
  });
  testWidgets('Deck navigation and mobile geometry ignore desktop Key Size', (
    tester,
  ) async {
    final receiver = ReceiverController()
      ..ready = true
      ..mode = ReceiverMode.deck;
    Map<String, dynamic> key(
      String id,
      int col,
      int row,
      String title,
      String icon, [
      String action = 'hotkey',
      String value = '',
    ]) => {
      'id': id,
      'column': col,
      'row': row,
      'title': title,
      'showTitle': true,
      'icon': icon,
      'action': action,
      'value': value,
    };
    final layout = <String, dynamic>{
      'columns': 3,
      'rows': 2,
      'keyScale': .4,
      'displayLanguage': 'en-US',
      'pages': [
        {
          'id': 'home',
          'name': 'Home',
          'buttons': [
            key('music', 0, 0, 'Music', 'spotify', 'page', 'music'),
            key('mute', 1, 0, 'Microphone', 'microphone'),
            key('sound', 2, 0, 'Play sound', 'sound'),
            key('cpu', 0, 1, 'CPU', 'cpu'),
            key('light', 1, 1, 'Desk light', 'brightness'),
            {...key('volume', 2, 1, 'Volume', 'volume'), 'control': 'dial'},
          ],
        },
        {
          'id': 'music',
          'name': 'Music',
          'buttons': [key('back', 0, 0, 'Back', 'back', 'back')],
        },
      ],
    };
    receiver.content = ActiveComposition(layout, {});
    for (final size in [
      const Size(390, 844),
      const Size(844, 390),
      const Size(1024, 768),
    ]) {
      await tester.binding.setSurfaceSize(size);
      final boundary = GlobalKey();
      await tester.pumpWidget(
        RepaintBoundary(
          key: boundary,
          child: SecondoApp(controller: receiver, start: false),
        ),
      );
      await tester.pumpAndSettle();
      expect(tester.takeException(), isNull);
      await tester.runAsync(
        () async => Future<void>.delayed(const Duration(milliseconds: 50)),
      );
      await tester.pumpAndSettle();
      final first = tester.getRect(find.byKey(const ValueKey('music')));
      layout['keyScale'] = 1.0;
      receiver.notifyListeners();
      await tester.pumpAndSettle();
      expect(tester.getRect(find.byKey(const ValueKey('music'))), first);
      for (final element in find.byType(DeckKey).evaluate()) {
        final box = element.renderObject! as RenderBox;
        expect(box.size.width, greaterThanOrEqualTo(44));
        expect(box.size.height, greaterThanOrEqualTo(44));
      }
      if (Platform.environment['SB_CAPTURE_UI'] == '1') {
        await tester.runAsync(() async {
          final root =
              boundary.currentContext!.findRenderObject()!
                  as RenderRepaintBoundary;
          final image = await root.toImage();
          final data = await image.toByteData(format: ui.ImageByteFormat.png);
          final directory = Directory('../artifacts/flutter-ui');
          directory.createSync(recursive: true);
          File('${directory.path}/deck-${size.width.toInt()}.png')
              .writeAsBytesSync(data!.buffer.asUint8List());
          image.dispose();
          final controls = find.byType(DeckKey).evaluate().map((element) {
            final spec = (element.widget as DeckKey).spec,
                box = element.renderObject! as RenderBox;
            final at = box.localToGlobal(Offset.zero);
            return {
              'type': 'Button',
              'label': spec['title'],
              'frame': {
                'x': at.dx,
                'y': at.dy,
                'width': box.size.width,
                'height': box.size.height,
              },
            };
          }).toList();
          File('${directory.path}/deck-${size.width.toInt()}.json')
              .writeAsStringSync(
                jsonEncode([
                  {
                    'type': 'Application',
                    'frame': {
                      'x': 0,
                      'y': 0,
                      'width': size.width,
                      'height': size.height,
                    },
                    'children': controls,
                  },
                ]),
              );
        });
      }
      // The deck is full-bleed with painted navigation at its foot, the way
      // the Android receiver draws it: no title bar and no Material icon
      // buttons above the keys.
      expect(find.byType(IconButton), findsNothing);
      expect(find.text('Default  ·  Home'), findsNothing);
      expect(find.byType(DeckNavigation), findsOneWidget);
      // The whole screen is the deck's body, in the frame colour.
      expect(
        tester.getSize(
          find.byWidgetPredicate(
            (widget) =>
                widget is ColoredBox && widget.color == const Color(0xff191919),
          ),
        ),
        size,
      );
      // The page buttons sit under the keys, whole, on the screen.
      final navigation = tester.getRect(find.byType(DeckNavigation));
      final cpu = tester.getRect(find.byKey(const ValueKey('cpu')));
      expect((Offset.zero & size).intersect(navigation), navigation);
      expect(navigation.top, greaterThanOrEqualTo(cpu.bottom));
      // Every cell nothing was placed in is still drawn as a key face, so a
      // sparse page reads as a deck with empty slots rather than a handful of
      // keys floating on black. Home fills its grid, so it has none. A knob
      // sits on the panel with no cap, so it draws its own cell instead.
      final columns = integer(layout['columns'], 3);
      final rows = integer(layout['rows'], 2);
      final emptyFaces = find.byWidgetPredicate(
        (widget) => widget is CustomPaint && widget.painter is DeckFacePainter,
      );
      int drawnCells() =>
          emptyFaces.evaluate().length +
          find
              .byType(DeckKey)
              .evaluate()
              .where((e) => (e.widget as DeckKey).spec['control'] == 'dial')
              .length;
      expect(drawnCells(), columns * rows);
      // A page change is a page change, not a relabelled header.
      await tester.tap(find.byKey(const ValueKey('music')));
      await tester.pumpAndSettle();
      expect(find.byKey(const ValueKey('back')), findsOneWidget);
      expect(find.byKey(const ValueKey('music')), findsNothing);
      expect(drawnCells(), columns * rows);
      await tester.tap(find.byKey(const ValueKey('back')));
      await tester.pumpAndSettle();
      expect(find.byKey(const ValueKey('music')), findsOneWidget);
      expect(find.byKey(const ValueKey('back')), findsNothing);
      expect(drawnCells(), columns * rows);
    }
    await tester.binding.setSurfaceSize(null);
  });

  test('a wide deck reaches the far edge and keeps clear of the camera', () {
    // A Galaxy A71 held sideways: 914 by 411, the camera in the left edge.
    final deck = DeckGeometry(
      const Size(914, 411),
      8,
      3,
      true,
      const EdgeInsets.only(left: 35),
    );
    expect(deck.key({'column': 0, 'row': 1}).left, greaterThanOrEqualTo(35));
    expect(deck.key({'column': 7, 'row': 0}).right, closeTo(914 - 8, .01));
    expect(deck.cell, greaterThan(88));
    expect(deck.navigation.bottom, closeTo(411 - 8, .01));
    expect(deck.navigation.top, greaterThanOrEqualTo(deck.key({'row': 2}).bottom));
  });

  testWidgets('media panel widgets are sized and styled like the receiver', (
    tester,
  ) async {
    Map<String, dynamic> widget(String id, String kind, String metric) => {
      'id': id,
      'kind': kind,
      'metric': metric,
      'secondaryMetric': 'cpu.usage',
      'centerX': .5,
      'centerY': .4,
      'width': .5,
      'height': .5,
      'minimum': 0,
      'maximum': 100,
      'showTitle': true,
      'showLegend': true,
      'showBorder': true,
      'title': 'GPU',
      'secondaryTitle': 'CPU',
      'strokeWidth': .08,
      'innerStrokeWidth': .06,
      'style': {
        'fontFamily': 'mono',
        'fontWeight': 700,
        'fontSize': .3,
        'alignment': 'right',
        'graphicSize': .8,
        'graphicX': .1,
        'graphicY': -.1,
        'borderColor': '#3c5356',
        'borderWidth': 3,
        'borderRadius': 9,
        'colorMode': 'threshold',
        'innerColorMode': 'threshold',
        'centerColorMode': 'threshold',
        'centerColor': '#f1f5f6',
        'centerMetric': 'gpu.temperature',
        'centerLabel': 'TEMP',
        'outerLabel': 'Graphics',
        'legendPosition': 'top',
        'caption': 'Workstation',
        'innerMaximum': 80,
        'innerThresholds': [
          {'value': 50, 'color': '#ff0000'},
        ],
        'centerThresholds': [
          {'value': 60, 'color': '#00ff00'},
        ],
      },
      'thresholds': [
        {'value': 70, 'color': '#ffaa00'},
      ],
    };
    final receiver = ReceiverController()
      ..content = ActiveComposition({
        'backgroundColor': '#101418',
        'layers': <Map<String, dynamic>>[],
        'widgets': [
          widget('ring', 'dual-ring', 'gpu.usage'),
          {
            ...widget('note', 'text', ''),
            'text': 'Studio',
            'centerY': .85,
            'height': .2,
          },
        ],
      }, {})
      ..mode = ReceiverMode.media
      ..values = {
        'gpu.usage': 82.0,
        'cpu.usage': 41.0,
        'gpu.temperature': 64.0,
      };

    // A widget's box comes off the shorter edge, so the same panel in
    // landscape and portrait draws the same size widget. Using the width for
    // both made a landscape panel's widgets more than twice too big.
    final boundary = GlobalKey();
    for (final size in [const Size(400, 900), const Size(900, 400)]) {
      await tester.binding.setSurfaceSize(size);
      await tester.pumpWidget(
        RepaintBoundary(
          key: boundary,
          child: SecondoApp(controller: receiver, start: false),
        ),
      );
      await tester.pumpAndSettle();
      await captureReceiver(tester, boundary, 'media-panel', size);
      expect(tester.takeException(), isNull);
      final faces = find.byWidgetPredicate(
        (w) => w is CustomPaint && w.painter is MediaWidgetPainter,
      );
      expect(faces, findsNWidgets(2));
      final box = tester.getSize(faces.first);
      expect(box.width, closeTo(math.min(size.width, size.height) * .5, .5));
      expect(box.height, closeTo(math.min(size.width, size.height) * .5, .5));
    }

    // Every field the editor sends reaches the painter, instead of being
    // dropped the way the Material stand-in dropped nineteen of them.
    final painter =
        (tester
                .widgetList<CustomPaint>(
                  find.byWidgetPredicate(
                    (w) => w is CustomPaint && w.painter is MediaWidgetPainter,
                  ),
                )
                .first
                .painter!
            as MediaWidgetPainter);
    final style = painter.style;
    expect(style.fontFamily, 'mono');
    expect(style.fontWeight, 700);
    expect(style.alignment, 'right');
    expect(style.graphicSize, closeTo(.8, 1e-9));
    expect(style.graphicX, closeTo(.1, 1e-9));
    expect(style.graphicY, closeTo(-.1, 1e-9));
    expect(style.borderWidth, 3);
    expect(style.centerMetric, 'gpu.temperature');
    expect(style.centerLabel, 'TEMP');
    expect(style.outerLabel, 'Graphics');
    expect(style.legendPosition, 'top');
    expect(style.caption, 'Workstation');
    expect(style.innerMaximum, 80);
    expect(style.innerThresholds.single.key, 50);
    expect(style.centerThresholds.single.key, 60);

    // Thresholds actually choose the colour, and only in threshold mode.
    expect(
      painter.resolve(82, const Color(0xff34d6c4), 'threshold', [
        const MapEntry(70.0, Color(0xffffaa00)),
      ]),
      const Color(0xffffaa00),
    );
    expect(
      painter.resolve(82, const Color(0xff34d6c4), 'fixed', [
        const MapEntry(70.0, Color(0xffffaa00)),
      ]),
      const Color(0xff34d6c4),
    );

    // The reading is written the same way every surface writes it.
    expect(MediaWidgetPainter.format('gpu.usage', 82), '82%');
    expect(MediaWidgetPainter.format('gpu.temperature', 64), '64 °C');
    expect(MediaWidgetPainter.format('memory.used', 12.34), '12.3 GB');
    expect(MediaWidgetPainter.format('network.down', 8.5), '8.5 Mbps');
    expect(MediaWidgetPainter.format('gpu.usage', double.nan), '—');

    // A shape with no text carries a different share of its box than a
    // text widget does, which is what the per-kind default font size is for.
    expect(
      MediaWidgetStyle(const {}, 'dual-ring').fontSize,
      closeTo(.17, 1e-9),
    );
    expect(MediaWidgetStyle(const {}, 'text').fontSize, closeTo(.34, 1e-9));
    await tester.binding.setSurfaceSize(null);
  });

  testWidgets('the colour picker keeps hue, saturation and brightness apart', (
    tester,
  ) async {
    const bounds = Rect.fromLTWH(0, 0, 200, 200);
    final geometry = DeckColorGeometry(bounds);

    // The brightness bar has its own region, so dragging along it changes
    // only brightness and leaves the chosen hue alone.
    expect(geometry.regionAt(geometry.bar.center), 2);
    expect(geometry.regionAt(const Offset(100, 20)), 1);
    expect(geometry.regionAt(const Offset(-5, -5)), 0);

    const start = HSVColor.fromAHSV(1, 200, .8, .5);
    final brighter = geometry.select(
      start,
      Offset(geometry.bar.right, geometry.bar.center.dy),
      2,
    );
    expect(brighter.value, 1);
    expect(brighter.hue, start.hue);
    expect(brighter.saturation, start.saturation);

    // On the palette, across is hue and up is saturation — and brightness
    // survives, which is what a single axis could never do.
    final picked = geometry.select(start, const Offset(100, 50), 1);
    expect(picked.hue, closeTo(180, 1e-9));
    expect(picked.saturation, closeTo(.75, 1e-9));
    expect(picked.value, start.value);

    // A dark saturated colour is reachable at all, which it was not when
    // saturation and brightness both came off the vertical axis.
    final dark = geometry.select(
      geometry.select(start, const Offset(0, 0), 1),
      Offset(
        geometry.bar.left + geometry.bar.width * .1,
        geometry.bar.center.dy,
      ),
      2,
    );
    expect(dark.saturation, 1);
    expect(dark.value, closeTo(.1, 1e-9));

    expect(deckColorHex(const Color(0xff1db954)), '#1DB954');
  });
}
