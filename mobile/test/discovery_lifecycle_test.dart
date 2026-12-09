import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:flutter/services.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:secondo_receiver/receiver/controller.dart';
import 'package:secondo_receiver/receiver/native_bridge.dart';

Future<Map<String, dynamic>?> _probeUdp(
  int port,
  String nonce, {
  Duration timeout = const Duration(seconds: 2),
}) async {
  final client = await RawDatagramSocket.bind(InternetAddress.loopbackIPv4, 0);
  try {
    final reply = Completer<Map<String, dynamic>?>();
    late final StreamSubscription<RawSocketEvent> sub;
    sub = client.listen((event) {
      if (event != RawSocketEvent.read) return;
      final packet = client.receive();
      if (packet == null || reply.isCompleted) return;
      reply.complete(
        jsonDecode(utf8.decode(packet.data)) as Map<String, dynamic>,
      );
      unawaited(sub.cancel());
    });
    client.send(
      utf8.encode('SECONDO_DISCOVER_V2 $nonce'),
      InternetAddress.loopbackIPv4,
      port,
    );
    return await reply.future.timeout(timeout, onTimeout: () => null);
  } finally {
    client.close();
  }
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  const bonsoirChannel = MethodChannel('fr.skyost.bonsoir');

  setUp(() {
    FlutterSecureStorage.setMockInitialValues({});
    for (final channel in [
      ReceiverNative.channel,
      ReceiverNative.frames,
      bonsoirChannel,
    ]) {
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(channel, (_) async => null);
    }
  });

  tearDown(() {
    for (final channel in [
      ReceiverNative.channel,
      ReceiverNative.frames,
      bonsoirChannel,
    ]) {
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(channel, null);
    }
  });

  test(
    'Android native mDNS and UDP discovery stop on suspend and restart on resume without invoking Bonsoir',
    () async {
      final calls = <MethodCall>[];
      final bonsoirCalls = <MethodCall>[];
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(ReceiverNative.channel, (call) async {
            calls.add(call);
            return null;
          });
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(bonsoirChannel, (call) async {
            bonsoirCalls.add(call);
            return null;
          });

      final controller = ReceiverController()
        ..useNativeMdns = true
        ..enableUdpDiscovery = true
        ..udpDiscoveryPort = 0
        ..ready = true
        ..info = {
          'deviceName': 'Samsung SM-S9260',
          'versionCode': 89,
          'versionName': '1.1.1',
        };
      await controller.identity.initialize(legacyId: 's24-device');
      addTearDown(controller.suspend);

      await controller.resume();

      expect(bonsoirCalls, isEmpty);
      expect(calls.map((c) => c.method).toList(), ['startMdnsBroadcast']);
      final startArgs = Map<String, dynamic>.from(calls.single.arguments as Map);
      expect(startArgs['name'], 'Samsung SM-S9260');
      expect(startArgs['type'], '_secondo._tcp');
      expect(startArgs['port'], 28183);
      final attrs = Map<String, dynamic>.from(startArgs['attributes'] as Map);
      expect(attrs['deviceId'], controller.identity.id);
      expect(attrs['controlPort'], '28183');
      expect(attrs['versionCode'], '89');
      expect(attrs['streaming'], 'false');

      final firstPort = controller.activeUdpDiscoveryPort;
      expect(firstPort, isNotNull);
      final firstReply = await _probeUdp(firstPort!, 'probe-one');
      expect(firstReply, isNotNull);
      expect(firstReply!['nonce'], 'probe-one');
      expect(firstReply['protocol'], 2);
      expect(firstReply['deviceId'], controller.identity.id);

      await controller.suspend();

      expect(controller.activeUdpDiscoveryPort, isNull);
      expect(
        calls.where((c) => c.method == 'stopMdnsBroadcast'),
        isNotEmpty,
      );
      expect(
        await _probeUdp(
          firstPort,
          'probe-bg',
          timeout: const Duration(milliseconds: 200),
        ),
        isNull,
      );

      calls.clear();
      await controller.resume();

      expect(bonsoirCalls, isEmpty);
      expect(calls.map((c) => c.method).toList(), ['startMdnsBroadcast']);
      final resumedPort = controller.activeUdpDiscoveryPort;
      expect(resumedPort, isNotNull);
      final resumedReply = await _probeUdp(resumedPort!, 'probe-two');
      expect(resumedReply, isNotNull);
      expect(resumedReply!['nonce'], 'probe-two');
    },
  );

  test(
    'suspend stops native mDNS broadcast after an in-flight startMdnsBroadcast completes',
    () async {
      final events = <String>[];
      final startEntered = Completer<void>();
      final releaseStart = Completer<void>();

      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(ReceiverNative.channel, (call) async {
            if (call.method == 'startMdnsBroadcast') {
              events.add('start:begin');
              startEntered.complete();
              await releaseStart.future;
              events.add('start:end');
            } else if (call.method == 'stopMdnsBroadcast') {
              events.add('stop');
            }
            return null;
          });

      final controller = ReceiverController()
        ..useNativeMdns = true
        ..enableUdpDiscovery = false
        ..ready = true
        ..info = {'deviceName': 'Samsung SM-S9260'};
      await controller.identity.initialize(legacyId: 's24-race');

      final discovery = controller.retryDiscovery();
      await startEntered.future;

      final suspending = controller.suspend();
      // Give suspend() a chance to issue its immediate stop before start finishes.
      await Future<void>.delayed(Duration.zero);
      releaseStart.complete();

      await Future.wait([discovery, suspending]);

      final startEndIndex = events.indexOf('start:end');
      expect(startEndIndex, greaterThan(0));
      expect(
        events.sublist(startEndIndex + 1),
        contains('stop'),
        reason: 'mDNS broadcast must be stopped after an in-flight start resolves in background.',
      );
    },
  );

  test(
    'rapid resume during suspend does not have its broadcast cancelled by the stale suspend',
    () async {
      final events = <String>[];
      final stopEntered = Completer<void>();
      final releaseStop = Completer<void>();

      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(ReceiverNative.channel, (call) async {
            if (call.method == 'stopMdnsBroadcast') {
              events.add('stop:begin');
              if (!stopEntered.isCompleted) {
                stopEntered.complete();
                await releaseStop.future;
              }
              events.add('stop:end');
            } else if (call.method == 'startMdnsBroadcast') {
              events.add('start');
            }
            return null;
          });

      final controller = ReceiverController()
        ..useNativeMdns = true
        ..enableUdpDiscovery = true
        ..udpDiscoveryPort = 0
        ..ready = true
        ..info = {'deviceName': 'Samsung SM-S9260'};
      await controller.identity.initialize(legacyId: 's24-resume-race');
      addTearDown(controller.suspend);

      final suspending = controller.suspend();
      await stopEntered.future;

      final resuming = controller.resume();
      releaseStop.complete();

      await Future.wait([suspending, resuming]);

      expect(controller.activeUdpDiscoveryPort, isNotNull);
      expect(events.last, 'start');
    },
  );
}
