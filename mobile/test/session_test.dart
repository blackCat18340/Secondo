import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:screenbridge_receiver/protocol/packet.dart';
import 'package:screenbridge_receiver/protocol/security.dart';
import 'package:screenbridge_receiver/receiver/models.dart';
import 'package:screenbridge_receiver/receiver/native_bridge.dart';
import 'package:screenbridge_receiver/receiver/session.dart';
import 'package:screenbridge_receiver/receiver/storage.dart';

class Events implements ReceiverEvents {
  final closedSignal = Completer<Object?>();
  final composed = Completer<ActiveComposition>();
  final updates = <Map<String, dynamic>>[];
  ReceiverMode mode = ReceiverMode.waiting;
  @override
  void pairing(PairingPrompt? prompt) {
    prompt?.respond(true, true);
  }

  @override
  void authorized(ReceiverMode value, String host, Map<String, dynamic> hello) {
    mode = value;
  }

  @override
  void composition(ReceiverMode mode, ActiveComposition value) {
    composed.complete(value);
  }

  @override
  void state(Map<String, dynamic> value) {
    updates.add(value);
  }

  @override
  void metrics(Map<String, dynamic> values) {}
  @override
  void videoConfigured(Map<String, dynamic> value) {}
  @override
  void closed(ReceiverSession session, Object? error) {
    closedSignal.complete(error);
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
  test('UDP arriving while native configuration is pending cannot reach an unkeyed decoder', () async {
    final directory = await Directory.systemTemp.createTemp(
      'screenbridge-video-start-',
    );
    final assets = ReceiverAssets();
    await assets.initialize(directory: directory);
    final identity = ReceiverIdentity();
    await identity.initialize(legacyId: 'video-device');
    final token = BridgeSecurity.randomBytes(32),
        nonce = BridgeSecurity.randomBytes(32);
    await identity.remember('video-host', base64Encode(token), false);
    final configured = Completer<void>(),
        configuring = Completer<void>(),
        decoded = Completer<void>();
    var ready = false, calls = 0;
    Future<Object?> platform(MethodCall call) async {
          if (call.method == 'configureVideo') {
            expect((call.arguments as Map)['key'], hasLength(32));
            configuring.complete();
            await configured.future;
            ready = true;
          } else if (call.method == 'videoFrame') {
            calls++;
            expect(
              ready,
              true,
              reason: 'The native key must exist before any encrypted frame.',
            );
            if (!decoded.isCompleted) decoded.complete();
            return true;
          } else if (call.method == 'videoStats') {
            return <String, dynamic>{};
          }
          return null;
    }

    for (final channel in [ReceiverNative.channel, ReceiverNative.frames]) {
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(channel, platform);
    }
    final server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0),
        accepted = server.first;
    final host = PacketConnection(
      await Socket.connect(InternetAddress.loopbackIPv4, server.port),
    );
    final receiver = ReceiverSession(
      PacketConnection(await accepted),
      identity,
      assets,
      ReceiverNative(),
      Events(),
      {'deviceName': 'Video receiver'},
    );
    final running = receiver.run();
    final udp = await RawDatagramSocket.bind(InternetAddress.loopbackIPv4, 0);
    try {
      await host.json(PacketType.hello, {
        'hostId': 'video-host',
        'purpose': 'stream',
        'security': BridgeSecurity.sessionScheme,
        'hostNonce': base64Encode(nonce),
        'authProof': base64Encode(
          BridgeSecurity.hostProof(token, 'video-host', nonce),
        ),
      });
      final caps = (await host.read()).json;
      // The host reads this as hexadecimal text (GetString plus
      // AllowHexSpecifier). Sending the number itself threw on its side
      // before the receiver had drawn anything.
      expect(caps['videoSession'], matches(RegExp(r'^[0-9a-f]{1,16}$')));
      expect(caps['videoDatagramSize'], 1200);
      expect(caps['networkFec'], 'reed-solomon');
      expect(caps['videoTransport'], 'udp');
      final keys = BridgeSecurity.sessionKeys(
        token,
        BridgeSecurity.sessionTranscript(
          'video-host',
          identity.id,
          nonce,
          base64Decode(caps['deviceNonce'] as String),
        ),
      );
      host.sendKey = keys.incoming;
      host.receiveKey = keys.outgoing;
      void send(int id) {
        final packet = ByteData(44 + 116)
          ..setUint32(0, 0x314e4253, Endian.little)
          ..setUint16(4, 2, Endian.little)
          ..setUint16(6, 44, Endian.little)
          ..setUint64(
            8,
            int.parse(caps['videoSession'] as String, radix: 16),
            Endian.little,
          )
          ..setUint32(16, id, Endian.little)
          ..setUint32(20, 100, Endian.little)
          ..setUint16(34, 1, Endian.little)
          ..setUint32(36, 1, Endian.little)
          ..setUint8(40, 1);
        udp.send(
          packet.buffer.asUint8List(),
          InternetAddress.loopbackIPv4,
          caps['videoPort'] as int,
        );
      }

      await host.json(PacketType.videoConfig, {
        'width': 640,
        'height': 360,
        'fps': 30,
        'mime': 'video/avc',
      });
      await configuring.future;
      send(1);
      await Future<void>.delayed(const Duration(milliseconds: 100));
      expect(calls, 0);
      configured.complete();
      await Future<void>.delayed(const Duration(milliseconds: 20));
      send(2);
      await decoded.future.timeout(const Duration(seconds: 5));
      expect(calls, 1);
      await host.send(PacketType.sessionEnd, []);
      await running;
    } finally {
      if (!configured.isCompleted) configured.complete();
      udp.close();
      await receiver.close();
      await host.close();
      await server.close();
      await directory.delete(recursive: true);
    }
  });
  test(
    'authenticated encrypted Deck session transfers assets, state and gestures',
    () async {
      final directory = await Directory.systemTemp.createTemp(
        'screenbridge-session-',
      );
      final assets = ReceiverAssets();
      await assets.initialize(directory: directory);
      final identity = ReceiverIdentity();
      await identity.initialize(legacyId: 'fixture-device');
      final token = BridgeSecurity.randomBytes(32),
          nonce = BridgeSecurity.randomBytes(32);
      await identity.remember('fixture-host', base64Encode(token), false);
      final server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0),
          accepted = server.first;
      final host = PacketConnection(
        await Socket.connect(InternetAddress.loopbackIPv4, server.port),
      );
      final events = Events();
      final receiver = ReceiverSession(
        PacketConnection(await accepted),
        identity,
        assets,
        ReceiverNative(),
        events,
        {'deviceName': 'Fixture receiver'},
      );
      final running = receiver.run();
      try {
        await host.json(PacketType.hello, {
          'hostId': 'fixture-host',
          'host': 'Windows',
          'purpose': 'deck',
          'security': BridgeSecurity.sessionScheme,
          'hostNonce': base64Encode(nonce),
          'authProof': base64Encode(
            BridgeSecurity.hostProof(token, 'fixture-host', nonce),
          ),
        });
        final caps = (await host.read()).json;
        final transcript = BridgeSecurity.sessionTranscript(
          'fixture-host',
          identity.id,
          nonce,
          base64Decode(caps['deviceNonce'] as String),
        );
        expect(
          caps['deviceProof'],
          base64Encode(BridgeSecurity.deviceProof(token, transcript)),
        );
        final keys = BridgeSecurity.sessionKeys(token, transcript);
        host.sendKey = keys.incoming;
        host.receiveKey = keys.outgoing;
        final image = BridgeSecurity.randomBytes(128);
        final hash = BridgeSecurity.hash(image)
            .map((b) => b.toRadixString(16).padLeft(2, '0'))
            .join();
        await host.json(PacketType.deckConfig, {
          'version': 3,
          'columns': 3,
          'rows': 2,
          'pages': [],
          'assets': [
            {
              'id': 'cover',
              'mime': 'image/png',
              'length': image.length,
              'sha256': hash,
              'cached': false,
            },
          ],
        });
        await host.send(PacketType.mediaChunk, image);
        await host.send(PacketType.mediaCommit, []);
        expect((await host.read()).json['accepted'], true);
        expect(
          (await events.composed.future).files['cover']!.readAsBytesSync(),
          image,
        );
        await host.json(PacketType.deckState, {
          'buttonId': 'light',
          'stateSession': 'epoch',
          'sequence': 2,
          'active': true,
        });
        await host.json(PacketType.deckState, {
          'buttonId': 'light',
          'stateSession': 'epoch',
          'sequence': 1,
          'active': false,
        });
        receiver.event({'buttonId': 'sound', 'event': 'long', 'active': false});
        expect((await host.read()).json['event'], 'long');
        await host.send(PacketType.sessionEnd, []);
        await running;
        expect(events.mode, ReceiverMode.deck);
        expect(events.updates.length, 1);
        expect(await events.closedSignal.future, isNull);
      } finally {
        await receiver.close();
        await host.close();
        await server.close();
        await directory.delete(recursive: true);
      }
    },
  );

  test('the cache is pruned to its budget, keeping the active layout', () async {
    final root = await Directory.systemTemp.createTemp('sb-cache');
    final assets = ReceiverAssets();
    await assets.initialize(directory: root);
    // Three assets worth more than the budget between them, written oldest
    // first so the eviction order is known.
    final hashes = <String>[];
    for (var index = 0; index < 3; index++) {
      final hash = (index + 1).toString().padLeft(64, '0');
      hashes.add(hash);
      final file = File('${root.path}/asset-$hash.png');
      await file.writeAsBytes(
        Uint8List(ReceiverAssets.cacheBudget ~/ 2),
      );
      await file.setLastModified(
        DateTime(2026, 1, index + 1),
      );
    }
    expect(root.listSync().length, 3);

    // Nothing is thrown away while the active layout still needs it, even
    // though it is the oldest thing in the cache.
    await assets.prune([hashes.first]);
    final left = root
        .listSync()
        .map((item) => item.uri.pathSegments.last)
        .toSet();
    expect(left, contains('asset-${hashes.first}.png'));
    expect(left.length, lessThan(3));
    await root.delete(recursive: true);
  });

  test('a layout is refused before any of it is drawn', () {
    Map<String, dynamic> deck(int version) => {
      'version': version,
      'columns': 3,
      'rows': 2,
      'pages': <Map<String, dynamic>>[],
    };
    // What the receiver advertises is what it accepts, both read from the
    // same place.
    expect(
      () => ReceiverSession.checkLayout(deck(ReceiverSession.deckProtocol), true),
      returnsNormally,
    );
    expect(
      () => ReceiverSession.checkLayout(
        deck(ReceiverSession.deckProtocol + 1),
        true,
      ),
      throwsA(
        isA<FormatException>().having(
          (e) => e.message,
          'message',
          contains('version'),
        ),
      ),
    );
    expect(() => ReceiverSession.checkLayout(deck(0), true), throwsFormatException);

    // A media layout may go further than a deck one, and does.
    expect(ReceiverSession.mediaProtocol, greaterThan(ReceiverSession.deckProtocol));
    expect(
      () => ReceiverSession.checkLayout({
        'version': ReceiverSession.mediaProtocol,
        'layers': <Map<String, dynamic>>[],
      }, false),
      returnsNormally,
    );

    // Two widgets sharing an identity would share history and state.
    expect(
      () => ReceiverSession.checkLayout({
        'version': 1,
        'widgets': [
          {'id': 'same', 'kind': 'ring'},
          {'id': 'same', 'kind': 'bar'},
        ],
      }, false),
      throwsA(
        isA<FormatException>().having(
          (e) => e.message,
          'message',
          contains('Duplicate'),
        ),
      ),
    );
    expect(
      () => ReceiverSession.checkLayout({
        'version': 1,
        'widgets': [
          {'id': 'one', 'kind': 'ring'},
          {'id': 'two', 'kind': 'bar'},
        ],
      }, false),
      returnsNormally,
    );
  });

  test('an authorized update reaches the installer and is answered once', () async {
    final directory = await Directory.systemTemp.createTemp('sb-update-');
    final assets = ReceiverAssets();
    await assets.initialize(directory: directory);
    final identity = ReceiverIdentity();
    await identity.initialize(legacyId: 'update-device');
    final token = BridgeSecurity.randomBytes(32),
        nonce = BridgeSecurity.randomBytes(32);
    await identity.remember('update-host', base64Encode(token), false);
    final installed = <int>[];
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
        .setMockMethodCallHandler(ReceiverNative.channel, (call) async {
          if (call.method == 'installUpdate') {
            installed.addAll(
              ((call.arguments as Map)['package'] as Uint8List).take(4),
            );
            return '';
          }
          return null;
        });
    final server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0),
        accepted = server.first;
    final host = PacketConnection(
      await Socket.connect(InternetAddress.loopbackIPv4, server.port),
    );
    final events = Events();
    final receiver = ReceiverSession(
      PacketConnection(await accepted),
      identity,
      assets,
      ReceiverNative(),
      events,
      {'deviceName': 'Update receiver'},
    );
    final running = receiver.run();
    try {
      await host.json(PacketType.hello, {
        'hostId': 'update-host',
        'purpose': 'update',
        'security': BridgeSecurity.sessionScheme,
        'hostNonce': base64Encode(nonce),
        'authProof': base64Encode(
          BridgeSecurity.hostProof(token, 'update-host', nonce),
        ),
      });
      final caps = (await host.read()).json;
      final keys = BridgeSecurity.sessionKeys(
        token,
        BridgeSecurity.sessionTranscript(
          'update-host',
          identity.id,
          nonce,
          base64Decode(caps['deviceNonce'] as String),
        ),
      );
      host.sendKey = keys.incoming;
      host.receiveKey = keys.outgoing;
      // An update session shows nothing on screen, so it must not be
      // reported as a stream the user is looking at.
      expect(events.mode, ReceiverMode.waiting);

      await host.send(PacketType.updatePackage, [80, 75, 3, 4, 9]);
      final result = (await host.read()).json;
      expect(result['accepted'], true);
      expect(result['reason'], '');
      expect(installed, [80, 75, 3, 4]);

      // One package per authorization: a second cannot slip in behind the
      // first while the platform installer is already open.
      await host.send(PacketType.updatePackage, [80, 75, 3, 4]);
      expect(await events.closedSignal.future, isA<FormatException>());
      expect(installed, hasLength(4));
      await running;
    } finally {
      await receiver.close();
      await host.close();
      await server.close();
      await directory.delete(recursive: true);
    }
  });

  test('the installer reason the host is shown', () {
    expect(ReceiverSession.updateResult(''), {
      'accepted': true,
      'code': '',
      'reason': '',
    });
    // Being on this build already is not a failure to report as one; the
    // host tells it apart by the code, not by the prose.
    expect(ReceiverSession.updateResult(ReceiverSession.alreadyCurrent), {
      'accepted': false,
      'code': 'up-to-date',
      'reason': 'This device already has this build.',
    });
    // iOS answers here rather than Android losing the feature.
    expect(
      ReceiverSession.updateResult('Update this receiver through the App Store.'),
      {
        'accepted': false,
        'code': '',
        'reason': 'Update this receiver through the App Store.',
      },
    );
  });

  test('Android hands the UDP video channel to the platform receiver', () async {
    final directory = await Directory.systemTemp.createTemp('sb-native-video-');
    final assets = ReceiverAssets();
    await assets.initialize(directory: directory);
    final identity = ReceiverIdentity();
    await identity.initialize(legacyId: 'native-device');
    final token = BridgeSecurity.randomBytes(32),
        nonce = BridgeSecurity.randomBytes(32);
    await identity.remember('native-host', base64Encode(token), false);
    final calls = <String>[];
    var peer = '';
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
        .setMockMethodCallHandler(ReceiverNative.channel, (call) async {
          calls.add(call.method);
          switch (call.method) {
            case 'startVideo':
              peer = (call.arguments as Map)['peer'] as String;
              // getSessionId() is unsigned hexadecimal, as the host parses it.
              return {'port': 45321, 'session': '7f3a9c21b4e05d16'};
            case 'videoFeedback':
              return {'completedFrames': 118, 'requestKeyFrame': false};
            case 'videoStats':
              return {'decodeLatencyUs': 4200, 'presentLatencyUs': 6100};
          }
          return null;
        });
    ReceiverSession.platformVideo = true;
    final server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0),
        accepted = server.first;
    final host = PacketConnection(
      await Socket.connect(InternetAddress.loopbackIPv4, server.port),
    );
    final receiver = ReceiverSession(
      PacketConnection(await accepted),
      identity,
      assets,
      ReceiverNative(),
      Events(),
      {'deviceName': 'Native receiver'},
    );
    final running = receiver.run();
    try {
      await host.json(PacketType.hello, {
        'hostId': 'native-host',
        'purpose': 'stream',
        'security': BridgeSecurity.sessionScheme,
        'hostNonce': base64Encode(nonce),
        'authProof': base64Encode(
          BridgeSecurity.hostProof(token, 'native-host', nonce),
        ),
      });
      final caps = (await host.read()).json;
      // The port and session come from the platform receiver, not from a Dart
      // socket, and reach the host unchanged.
      expect(calls, contains('startVideo'));
      expect(peer, InternetAddress.loopbackIPv4.address);
      expect(caps['videoPort'], 45321);
      expect(caps['videoSession'], '7f3a9c21b4e05d16');
      expect(caps['videoTransport'], 'udp');
      expect(caps['networkFec'], 'reed-solomon');
      expect(caps['videoDatagramSize'], 1200);

      final keys = BridgeSecurity.sessionKeys(
        token,
        BridgeSecurity.sessionTranscript(
          'native-host',
          identity.id,
          nonce,
          base64Decode(caps['deviceNonce'] as String),
        ),
      );
      host.sendKey = keys.incoming;
      host.receiveKey = keys.outgoing;

      // Its counters still reach the host on the control connection, merged
      // with the decoder's own latencies.
      final feedback = (await host.read().timeout(
        const Duration(seconds: 5),
      )).json;
      expect(feedback['completedFrames'], 118);
      expect(feedback['decodeLatencyUs'], 4200);
      expect(feedback['presentLatencyUs'], 6100);

      await host.send(PacketType.sessionEnd, []);
      await running;
      expect(calls, contains('stopVideo'));
    } finally {
      ReceiverSession.platformVideo = Platform.isAndroid;
      await receiver.close();
      await host.close();
      await server.close();
      await directory.delete(recursive: true);
    }
  });

  test('a build too large for one packet is fetched from the link and verified', () async {
    final directory = await Directory.systemTemp.createTemp('sb-link-');
    final assets = ReceiverAssets();
    await assets.initialize(directory: directory);
    final identity = ReceiverIdentity();
    await identity.initialize(legacyId: 'link-device');
    final token = BridgeSecurity.randomBytes(32),
        nonce = BridgeSecurity.randomBytes(32);
    await identity.remember('link-host', base64Encode(token), false);

    // Stands in for the computer's own short-lived download server.
    final apk = Uint8List.fromList([
      0x50, 0x4b, 0x03, 0x04,
      ...BridgeSecurity.randomBytes(4096),
    ]);
    final digest = BridgeSecurity.hash(apk)
        .map((b) => b.toRadixString(16).padLeft(2, '0'))
        .join();
    // The test binding answers every HttpClient request with 400 unless the
    // override is lifted, and this path is the download itself.
    final overrides = HttpOverrides.current;
    HttpOverrides.global = null;
    final downloads = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
    var served = 0;
    downloads.listen((request) async {
      served++;
      request.response
        ..statusCode = HttpStatus.ok
        ..headers.contentType = ContentType.binary
        ..add(apk);
      await request.response.close();
    });

    String? installed;
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
        .setMockMethodCallHandler(ReceiverNative.channel, (call) async {
          if (call.method == 'installUpdateFile') {
            installed = (call.arguments as Map)['path'] as String;
            // The installer sees the whole build on disk, not in a packet.
            expect(File(installed!).readAsBytesSync(), apk);
            return '';
          }
          return null;
        });

    final server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0),
        accepted = server.first;
    final host = PacketConnection(
      await Socket.connect(InternetAddress.loopbackIPv4, server.port),
    );
    final events = Events();
    final receiver = ReceiverSession(
      PacketConnection(await accepted),
      identity,
      assets,
      ReceiverNative(),
      events,
      {'deviceName': 'Link receiver'},
    );
    final running = receiver.run();
    Future<Map<String, dynamic>> offer(Map<String, dynamic> link) async {
      await host.json(PacketType.updatePackage, link);
      return (await host.read().timeout(const Duration(seconds: 10))).json;
    }

    try {
      await host.json(PacketType.hello, {
        'hostId': 'link-host',
        'purpose': 'update',
        'security': BridgeSecurity.sessionScheme,
        'hostNonce': base64Encode(nonce),
        'authProof': base64Encode(
          BridgeSecurity.hostProof(token, 'link-host', nonce),
        ),
      });
      final caps = (await host.read()).json;
      final keys = BridgeSecurity.sessionKeys(
        token,
        BridgeSecurity.sessionTranscript(
          'link-host',
          identity.id,
          nonce,
          base64Decode(caps['deviceNonce'] as String),
        ),
      );
      host.sendKey = keys.incoming;
      host.receiveKey = keys.outgoing;

      final url =
          'http://${InternetAddress.loopbackIPv4.address}:${downloads.port}/a.apk';
      final result = await offer({
        'url': url,
        'length': apk.length,
        'sha256': digest,
      });
      expect(result['accepted'], true);
      expect(installed, isNotNull);
      expect(served, 1);
      // The downloaded copy is not left behind on the device.
      expect(File(installed!).existsSync(), false);
      await host.send(PacketType.sessionEnd, []);
      await running;
    } finally {
      HttpOverrides.global = overrides;
      await downloads.close(force: true);
      await receiver.close();
      await host.close();
      await server.close();
      await directory.delete(recursive: true);
    }
  });

  test('an update link that does not match is refused without installing', () async {
    final directory = await Directory.systemTemp.createTemp('sb-link-bad-');
    final assets = ReceiverAssets();
    await assets.initialize(directory: directory);
    final identity = ReceiverIdentity();
    await identity.initialize(legacyId: 'link-bad-device');
    final token = BridgeSecurity.randomBytes(32),
        nonce = BridgeSecurity.randomBytes(32);
    await identity.remember('link-bad-host', base64Encode(token), false);
    final apk = BridgeSecurity.randomBytes(2048);
    final overrides = HttpOverrides.current;
    HttpOverrides.global = null;
    final downloads = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
    downloads.listen((request) async {
      request.response.add(apk);
      await request.response.close();
    });
    var installs = 0;
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
        .setMockMethodCallHandler(ReceiverNative.channel, (call) async {
          if (call.method == 'installUpdateFile' ||
              call.method == 'installUpdate') {
            installs++;
          }
          return '';
        });
    final server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0),
        accepted = server.first;
    final host = PacketConnection(
      await Socket.connect(InternetAddress.loopbackIPv4, server.port),
    );
    final receiver = ReceiverSession(
      PacketConnection(await accepted),
      identity,
      assets,
      ReceiverNative(),
      Events(),
      {'deviceName': 'Link receiver'},
    );
    final running = receiver.run();
    try {
      await host.json(PacketType.hello, {
        'hostId': 'link-bad-host',
        'purpose': 'update',
        'security': BridgeSecurity.sessionScheme,
        'hostNonce': base64Encode(nonce),
        'authProof': base64Encode(
          BridgeSecurity.hostProof(token, 'link-bad-host', nonce),
        ),
      });
      final caps = (await host.read()).json;
      final keys = BridgeSecurity.sessionKeys(
        token,
        BridgeSecurity.sessionTranscript(
          'link-bad-host',
          identity.id,
          nonce,
          base64Decode(caps['deviceNonce'] as String),
        ),
      );
      host.sendKey = keys.incoming;
      host.receiveKey = keys.outgoing;
      // Served bytes that are not the ones the computer described.
      final result = (await (() async {
        await host.json(PacketType.updatePackage, {
          'url':
              'http://${InternetAddress.loopbackIPv4.address}:${downloads.port}/a.apk',
          'length': apk.length,
          'sha256': '0' * 64,
        });
        return host.read().timeout(const Duration(seconds: 10));
      })()).json;
      expect(result['accepted'], false);
      expect(result['reason'], contains('does not match'));
      expect(installs, 0);
      await host.send(PacketType.sessionEnd, []);
      await running;
    } finally {
      HttpOverrides.global = overrides;
      await downloads.close(force: true);
      await receiver.close();
      await host.close();
      await server.close();
      await directory.delete(recursive: true);
    }
  });
}
