import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:flutter/foundation.dart'
    show debugDefaultTargetPlatformOverride, TargetPlatform;
import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:secondo_receiver/protocol/packet.dart';
import 'package:secondo_receiver/protocol/security.dart';
import 'package:secondo_receiver/receiver/controller.dart';
import 'package:secondo_receiver/receiver/models.dart';
import 'package:secondo_receiver/receiver/native_bridge.dart';
import 'package:secondo_receiver/receiver/session.dart';
import 'package:secondo_receiver/receiver/storage.dart';
import 'package:secondo_receiver/ui/input_surface.dart';

class StartupEvents implements ReceiverEvents {
  void Function()? onAuthorized, onComposition, onVideo;
  final authorizedSignal = Completer<void>();
  final compositions = <ActiveComposition>[];
  final compositionChanges = StreamController<ActiveComposition>.broadcast();
  Object? failure;
  @override
  void pairing(PairingPrompt? prompt) => prompt?.respond(true, false);
  @override
  void authorized(ReceiverMode mode, String host, Map<String, dynamic> hello) {
    onAuthorized?.call();
    authorizedSignal.complete();
  }

  @override
  void composition(ReceiverMode mode, ActiveComposition composition) {
    compositions.add(composition);
    compositionChanges.add(composition);
    onComposition?.call();
  }

  @override
  void videoConfigured(Map<String, dynamic> value) => onVideo?.call();
  @override
  void closed(ReceiverSession session, Object? error) => failure = error;
  @override
  void state(Map<String, dynamic> value) {}
  @override
  void metrics(Map<String, dynamic> value) {}
}

class StartupLink {
  late Directory directory;
  late ServerSocket server;
  late PacketConnection host;
  late ReceiverSession receiver;
  late Future<void> running;
  final events = StartupEvents();
  final assets = ReceiverAssets();

  Future<void> open(
    String mode, {
    Map<String, dynamic> extra = const {},
  }) async {
    directory = await Directory.systemTemp.createTemp('sb-startup-');
    await assets.initialize(directory: directory);
    final identity = ReceiverIdentity();
    await identity.initialize(legacyId: 'startup-device');
    await identity.remember('startup-host', 'fixture-token', false);
    server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0);
    final accepted = server.first;
    host = PacketConnection(
      await Socket.connect(InternetAddress.loopbackIPv4, server.port),
    );
    receiver = ReceiverSession(
      PacketConnection(await accepted),
      identity,
      assets,
      ReceiverNative(),
      events,
      {'deviceName': 'Startup receiver'},
    );
    running = receiver.run();
    await host.json(PacketType.hello, {
      'hostId': 'startup-host',
      'host': 'Windows',
      'purpose': mode,
      'pairingToken': 'fixture-token',
      ...extra,
    });
    expect((await read()).type, PacketType.capabilities);
    await events.authorizedSignal.future;
  }

  Future<WirePacket> read() => host.read().timeout(const Duration(seconds: 5));
  Future<void> close() async {
    await receiver.close();
    await running;
    await host.close();
    await server.close();
    await events.compositionChanges.close();
    await directory.delete(recursive: true);
  }
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  setUp(() {
    FlutterSecureStorage.setMockInitialValues({});
    for (final channel in [ReceiverNative.channel, ReceiverNative.frames]) {
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(channel, (_) async => null);
    }
  });

  final image = base64Decode(
    'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=',
  );
  final hash = BridgeSecurity.hash(image)
      .map((b) => b.toRadixString(16).padLeft(2, '0'))
      .join();
  final descriptor = <String, dynamic>{
    'mime': 'image/png',
    'length': image.length,
    'sha256': hash,
  };

  testWidgets('Android video SurfaceView uses hierarchy composition', (
    tester,
  ) async {
    debugDefaultTargetPlatformOverride = TargetPlatform.android;
    for (final hybrid in [false, true]) {
      final channel = hybrid
          ? SystemChannels.platform_views_2
          : SystemChannels.platform_views;
      Map<dynamic, dynamic>? creation;
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(channel, (call) async {
            if (call.method == 'create') creation = call.arguments as Map;
            return null;
          });
      try {
        await tester.pumpWidget(
          Directionality(
            textDirection: TextDirection.ltr,
            child: SizedBox(
              width: 320,
              height: 180,
              child: AndroidVideoSurface(hybrid: hybrid),
            ),
          ),
        );
        await tester.pumpAndSettle();
        expect(creation?['viewType'], 'secondo/video');
        expect(creation?['hybrid'], true);
        await tester.pumpWidget(const SizedBox.shrink());
        await tester.pumpAndSettle();
      } finally {
        TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
            .setMockMethodCallHandler(channel, null);
      }
    }
    debugDefaultTargetPlatformOverride = null;
  });

  testWidgets(
    'InputSurface waits for video config and rotation before creating Android SurfaceView, and recreates on size change',
    (tester) async {
      debugDefaultTargetPlatformOverride = TargetPlatform.android;
      tester.view.devicePixelRatio = 3.0;
      addTearDown(tester.view.reset);
      var creations = 0;
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(SystemChannels.platform_views_2, (
            call,
          ) async {
            if (call.method == 'create') creations++;
            return null;
          });
      try {
        final receiver = ReceiverController()
          ..surfaceControl = true
          ..mode = ReceiverMode.display;

        Widget buildTree() => Directionality(
          textDirection: TextDirection.ltr,
          child: InputSurface(receiver: receiver),
        );

        // Before VideoConfig arrives, no AndroidVideoSurface should mount.
        tester.view.physicalSize = const Size(1440, 3120);
        await tester.pumpWidget(buildTree());
        await tester.pump();
        expect(find.byType(AndroidVideoSurface), findsNothing);
        expect(creations, 0);

        // Landscape VideoConfig arrives while the phone is still in portrait:
        // hold off creating the HCPP SurfaceView while rotation settles.
        receiver.video = {'width': 3120, 'height': 1440};
        await tester.pumpWidget(buildTree());
        await tester.pump(const Duration(milliseconds: 100));
        expect(find.byType(AndroidVideoSurface), findsNothing);
        expect(creations, 0);

        // Once Android finishes rotating to landscape, mount at final size.
        tester.view.physicalSize = const Size(3120, 1440);
        await tester.pumpWidget(buildTree());
        await tester.pumpAndSettle();
        expect(find.byType(AndroidVideoSurface), findsOneWidget);
        expect(
          tester.widget<AndroidVideoSurface>(find.byType(AndroidVideoSurface))
              .key,
          const ValueKey<String>('true-3120x1440'),
        );
        expect(creations, 1);

        // If the stream aspect ratio / surface pixel size changes later,
        // AndroidVideoSurface gets a new ValueKey so HCPP recreates cleanly.
        receiver.video = {'width': 2560, 'height': 1600};
        await tester.pumpWidget(buildTree());
        await tester.pumpAndSettle();
        expect(
          tester.widget<AndroidVideoSurface>(find.byType(AndroidVideoSurface))
              .key,
          const ValueKey<String>('true-2304x1440'),
        );
        expect(creations, 2);

        await tester.pumpWidget(const SizedBox.shrink());
        await tester.pumpAndSettle();
      } finally {
        TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
            .setMockMethodCallHandler(SystemChannels.platform_views_2, null);
        debugDefaultTargetPlatformOverride = null;
      }
    },
  );

  testWidgets(
    'InputSurface mounts AndroidVideoSurface after fallback timeout if OS keeps portrait',
    (tester) async {
      debugDefaultTargetPlatformOverride = TargetPlatform.android;
      tester.view.devicePixelRatio = 3.0;
      tester.view.physicalSize = const Size(1440, 3120);
      addTearDown(tester.view.reset);
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(
            SystemChannels.platform_views_2,
            (_) async => null,
          );
      try {
        final receiver = ReceiverController()
          ..surfaceControl = true
          ..mode = ReceiverMode.display
          ..video = {'width': 2560, 'height': 1600};

        await tester.pumpWidget(
          Directionality(
            textDirection: TextDirection.ltr,
            child: InputSurface(receiver: receiver),
          ),
        );
        await tester.pump(const Duration(milliseconds: 200));
        expect(find.byType(AndroidVideoSurface), findsNothing);

        await tester.pump(const Duration(milliseconds: 300));
        await tester.pumpAndSettle();
        expect(find.byType(AndroidVideoSurface), findsOneWidget);
        expect(
          tester.widget<AndroidVideoSurface>(find.byType(AndroidVideoSurface))
              .key,
          const ValueKey<String>('true-1440x900'),
        );

        await tester.pumpWidget(const SizedBox.shrink());
        await tester.pumpAndSettle();
      } finally {
        TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
            .setMockMethodCallHandler(SystemChannels.platform_views_2, null);
        debugDefaultTargetPlatformOverride = null;
      }
    },
  );

  testWidgets(
    'ReceiverController defers unlocking orientation until display mode unmounts',
    (tester) async {
      final orientationCalls = <List<dynamic>>[];
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(SystemChannels.platform, (call) async {
            if (call.method == 'SystemChrome.setPreferredOrientations') {
              orientationCalls.add(List<dynamic>.from(call.arguments as List));
            }
            return null;
          });
      ServerSocket? server;
      Socket? peer;
      Socket? sessionSocket;
      try {
        await tester.runAsync(() async {
          server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0);
          final accepted = server!.first;
          peer = await Socket.connect(
            InternetAddress.loopbackIPv4,
            server!.port,
          );
          sessionSocket = await accepted;
        });

        final receiver = ReceiverController();
        final session = ReceiverSession(
          PacketConnection(sessionSocket!),
          receiver.identity,
          receiver.assets,
          receiver.native,
          receiver,
          const {},
        );
        receiver.session = session;
        receiver.authorized(ReceiverMode.display, 'Windows', const {});
        receiver.videoConfigured({'width': 3120, 'height': 1440, 'fps': 120});
        await tester.pump();
        expect(orientationCalls.length, 1);
        expect(orientationCalls.last, isNotEmpty);

        receiver.closed(session, null);
        expect(receiver.mode, ReceiverMode.waiting);
        // Orientation must NOT be unlocked synchronously in the same frame as
        // unmounting the video surface.
        expect(orientationCalls.length, 1);

        await tester.pump(const Duration(milliseconds: 150));
        expect(orientationCalls.length, 2);
        expect(orientationCalls.last, isEmpty);
      } finally {
        await tester.runAsync(() async {
          await sessionSocket?.close();
          await peer?.close();
          await server?.close();
        });
        TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
            .setMockMethodCallHandler(SystemChannels.platform, null);
      }
    },
  );

  for (final withImage in [false, true]) {
    test(
      'Deck result precedes immediate visibility and input (${withImage ? 'cold and cached image' : 'no assets'})',
      () async {
        final link = StartupLink();
        await link.open('deck');
        addTearDown(link.close);
        link.events.onComposition = () => link.receiver.event({
          'buttonId': 'home',
          'event': 'view',
          'active': false,
        });
        link.receiver.event({'buttonId': 'early', 'event': 'press'});
        for (final cached in withImage ? [false, true] : [false]) {
          await link.host.json(PacketType.deckConfig, {
            'version': 3,
            'columns': 3,
            'rows': 2,
            'reportVisibility': true,
            'pages': [
              {'id': 'home', 'buttons': <Object>[]},
            ],
            'assets': [
              if (withImage) {'id': 'cover', ...descriptor, 'cached': cached},
            ],
          });
          if (withImage && !cached) {
            await link.host.send(PacketType.mediaChunk, image);
            await link.host.send(PacketType.mediaCommit, []);
          }
          final result = await link.read();
          expect(
            result.type,
            PacketType.deckResult,
            reason: 'The Windows host is still waiting in ReadDeckResultAsync.',
          );
          expect(result.json['accepted'], true);
          final visible = await link.read();
          expect(visible.type, PacketType.deckEvent);
          expect(visible.json['event'], 'view');
          link.receiver.event({
            'buttonId': 'key',
            'event': 'press',
            'active': false,
          });
          expect((await link.read()).json['event'], 'press');
        }
        expect(link.events.failure, isNull);
      },
    );
  }

  for (final withImage in [false, true]) {
    test(
      'Windows unversioned media configuration activates (${withImage ? 'cold and cached image' : 'widgets only'})',
      () async {
        final link = StartupLink();
        await link.open(
          'media',
          extra: {
            'media': {
              'layers': [if (withImage) descriptor],
            },
          },
        );
        addTearDown(link.close);
        for (final cached in withImage ? [false, true] : [false]) {
          final shown = link.events.compositionChanges.stream.first;
          await link.host.json(PacketType.mediaConfig, {
            'name': 'Media Panel',
            'orientation': 'landscape',
            'backgroundColor': '#000000',
            'layers': [
              if (withImage) {...descriptor, 'cached': cached},
            ],
            'widgets': [
              {'id': 'cpu', 'kind': 'text', 'metric': 'cpu.usage'},
            ],
          });
          if (withImage && !cached) {
            await link.host.send(PacketType.mediaChunk, image);
            await link.host.send(PacketType.mediaCommit, []);
          }
          final result = await link.read();
          expect(result.type, PacketType.mediaResult);
          expect(result.json['accepted'], true);
          await shown;
        }
        expect(link.events.compositions.length, withImage ? 2 : 1);
        if (withImage) {
          expect(
            await link.events.compositions.last.files['0']!.readAsBytes(),
            image,
          );
        }
        expect(link.events.failure, isNull);
      },
    );
  }

  test('a media panel receives and registers the fonts its widgets name', () async {
    final font = File('test/fixtures/fonts/Orbitron.ttf').readAsBytesSync();
    final hash = BridgeSecurity.hash(font)
        .map((b) => b.toRadixString(16).padLeft(2, '0'))
        .join();
    final link = StartupLink();
    await link.open('media', extra: {
      'media': {'layers': []},
    });
    addTearDown(link.close);
    final shown = link.events.compositionChanges.stream.first;
    await link.host.json(PacketType.mediaConfig, {
      'name': 'Media Panel',
      'orientation': 'portrait',
      'backgroundColor': '#000000',
      'layers': [],
      'widgets': [
        {
          'id': 'title',
          'kind': 'text',
          'metric': 'cpu.usage',
          'text': 'SECONDO',
          'style': {'fontFamily': 'orbitron'},
        },
      ],
      'fonts': [
        {
          'family': 'orbitron',
          'mime': 'font/ttf',
          'length': font.length,
          'sha256': hash,
          'cached': false,
        },
      ],
    });
    await link.host.send(PacketType.mediaChunk, font);
    await link.host.send(PacketType.mediaCommit, []);
    final result = await link.read();
    expect(result.type, PacketType.mediaResult);
    expect(result.json['accepted'], true);
    await shown;
    expect(await link.events.compositions.last.files['font:orbitron']!.readAsBytes(), font);

    double width(String? family) => (TextPainter(
          text: TextSpan(text: 'SECONDO', style: TextStyle(fontFamily: family, fontSize: 40)),
          textDirection: TextDirection.ltr,
        )..layout())
            .width;
    expect(width('orbitron'), isNot(width(null)));
    expect(link.events.failure, isNull);
  });

  test('a font key outside the allowed spelling refuses the layout', () {
    expect(isFontKey('orbitron'), isTrue);
    expect(isFontKey('user-0123456789abcdef'), isTrue);
    expect(isFontKey('Orbitron'), isFalse);
    expect(isFontKey('../fonts'), isFalse);
    expect(isFontKey(''), isFalse);
  });

  test('USB display waits for configuration before sending touch or decoding TCP frames', () async {
    final link = StartupLink();
    final configuring = Completer<void>(),
        configure = Completer<void>(),
        frame = Completer<void>();
    var ready = false;
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
        .setMockMethodCallHandler(ReceiverNative.frames, (call) async {
          if (call.method == 'configureVideo') {
            configuring.complete();
            await configure.future;
            ready = true;
          } else if (call.method == 'videoFrame') {
            expect(ready, true);
            expect((call.arguments as Map)['encrypted'], false);
            frame.complete();
            return true;
          }
          return null;
        });
    await link.open('stream', extra: {'touchEnabled': true});
    addTearDown(link.close);
    final touch = Uint8List(12);
    link.receiver.input(PacketType.touch, touch);
    link.events.onVideo = () => link.receiver.input(PacketType.touch, touch);
    await link.host.json(PacketType.videoConfig, {
      'mime': 'video/avc',
      'width': 640,
      'height': 360,
      'fps': 30,
      'annexB': true,
    });
    await configuring.future;
    await link.host.send(PacketType.videoFrame, [0, 0, 0, 1, 0x65]);
    await link.host.send(PacketType.timeSync, Uint8List(24));
    configure.complete();
    await frame.future;
    expect(
      (await link.read()).type,
      PacketType.timeSync,
      reason: 'No premature touch may overtake video configuration.',
    );
    link.receiver.input(PacketType.touch, touch);
    expect((await link.read()).type, PacketType.touch);
    expect(link.events.failure, isNull);
  });

  test('a loopback connection without the USB bridge key is turned away', () async {
    final directory = await Directory.systemTemp.createTemp('sb-bridge-');
    addTearDown(() => directory.delete(recursive: true));
    final assets = ReceiverAssets();
    await assets.initialize(directory: directory);
    final identity = ReceiverIdentity();
    await identity.initialize(legacyId: 'bridge-device');
    await identity.remember('bridge-host', 'fixture-token', false);
    final key = Uint8List.fromList(List.generate(32, (i) => i * 7));

    Future<WirePacket?> connect(List<int> first) async {
      final server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0);
      addTearDown(server.close);
      final accepted = server.first;
      final socket = await Socket.connect(InternetAddress.loopbackIPv4, server.port);
      final host = PacketConnection(socket);
      final running = ReceiverSession(
        PacketConnection(await accepted),
        identity,
        assets,
        ReceiverNative(),
        StartupEvents(),
        {'deviceName': 'Bridge receiver'},
        bridgeKey: key,
      ).run();
      socket.add(first);
      await host.json(PacketType.hello, {
        'hostId': 'bridge-host',
        'host': 'Windows',
        'purpose': 'deck',
        'pairingToken': 'fixture-token',
      });
      WirePacket? reply;
      try {
        reply = await host.read().timeout(const Duration(seconds: 5));
      } on Exception {
        reply = null;
      }
      await host.close();
      await running;
      return reply;
    }

    expect(await connect(List.filled(32, 1)), isNull,
        reason: 'A wrong key ends the connection before the handshake is read.');
    expect((await connect(key))?.type, PacketType.capabilities);
  });
}
