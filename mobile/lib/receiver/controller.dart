import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:bonsoir/bonsoir.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';

import '../protocol/packet.dart';
import '../ui/input_surface.dart';
import 'models.dart';
import 'native_bridge.dart';
import 'session.dart';
import 'storage.dart';

final class ReceiverController extends ChangeNotifier
    implements ReceiverEvents {
  final native = ReceiverNative();
  final identity = ReceiverIdentity();
  final assets = ReceiverAssets();
  ReceiverSession? session;
  ServerSocket? _server;
  RawDatagramSocket? _discovery;
  BonsoirBroadcast? _bonjour;
  Future<void> _discoveryWrites = Future.value();
  bool _foreground = true;
  ReceiverMode mode = ReceiverMode.waiting;
  PairingPrompt? prompt;
  ActiveComposition? content;
  Map<String, dynamic> info = {}, video = {}, hello = {}, values = {};

  /// See [AndroidVideoSurface.hybrid].
  bool surfaceControl = false;
  final Map<String, Map<String, dynamic>> states = {};
  final Map<String, List<double>> history = {};
  Timer? _metricsExpiry;
  String host = '', error = '', discoveryError = '';
  bool ready = false, _starting = false;
  bool get chinese => text(
    content?.layout['displayLanguage'],
    Platform.localeName,
  ).toLowerCase().startsWith('zh');
  String tr(String en, String zh) => chinese ? zh : en;

  Future<void> start() async {
    if (_starting || ready) return;
    _starting = true;
    error = '';
    notifyListeners();
    try {
      info = await native.deviceInfo();
      // Asked once, before anything is drawn: Hybrid Composition++ hands the
      // decoder's SurfaceView to SurfaceFlinger as its own layer instead of
      // Flutter reading its own output back over the video every frame.
      surfaceControl = await HybridAndroidViewController.checkIfSupported()
          .onError((Object error, _) => false);
      for (final field in [
        'physicalWidthMm',
        'physicalHeightMm',
        'maximumRefreshRate',
      ]) {
        if (info[field] is num) info[field] = (info[field] as num).round();
      }
      await identity.initialize(legacyId: info['deviceId'] as String?);
      await assets.initialize();
      _server = await ServerSocket.bind(InternetAddress.anyIPv4, 28183);
      _server!.listen(
        (socket) {
          // A discovery probe or a second computer cannot replace an active session.
          if (session != null || !_foreground) {
            socket.destroy();
            return;
          }
          final current = ReceiverSession(
            PacketConnection(socket),
            identity,
            assets,
            native,
            this,
            info,
          );
          session = current;
          unawaited(current.run());
        },
        onError: (Object failure) {
          error = '$failure';
          notifyListeners();
        },
      );
      if (Platform.isAndroid) {
        await native.startUsbBridge(28183);
        _discovery = await RawDatagramSocket.bind(
          InternetAddress.anyIPv4,
          28182,
        );
        _discovery!.listen((event) {
          if (event != RawSocketEvent.read) return;
          Datagram? packet;
          while ((packet = _discovery!.receive()) != null) {
            final request = utf8
                .decode(packet!.data, allowMalformed: true)
                .split(' ');
            if (request.length != 2 ||
                request[0] != 'SCREENBRIDGE_DISCOVER_V2' ||
                request[1].length > 128) {
              continue;
            }
            _discovery!.send(
              utf8.encode(
                jsonEncode({
                  ...advertisement,
                  'nonce': request[1],
                  'protocol': 2,
                }),
              ),
              packet.address,
              packet.port,
            );
          }
        });
      }
      ready = true;
      await retryDiscovery();
    } catch (failure) {
      error = '$failure';
      await _server?.close();
      _server = null;
      _discovery?.close();
      _discovery = null;
      await native.stopUsbBridge();
    } finally {
      _starting = false;
      notifyListeners();
    }
  }

  Map<String, dynamic> get advertisement => {
    ...info,
    'deviceId': identity.id,
    'controlPort': 28183,
    // From the installed package, not a constant here: the host decides
    // whether to offer an update by comparing these with what it ships, so
    // a number that drifts from the APK offers an update that cannot apply.
    'versionCode': integer(info['versionCode'], 60),
    'versionName': text(info['versionName'], '0.9.0'),
    // 2: send a link to the build instead of the build itself. Flutter
    // releases are far past the single-packet limit the Java receiver took.
    'networkUpdateVersion': 2,
    'virtualDeckProtocol': 3,
    'streaming': mode != ReceiverMode.waiting,
  };

  Future<void> retryDiscovery() =>
      _discoveryWrites = _discoveryWrites.then((_) async {
        if (!_foreground) return;
        discoveryError = '';
        try {
          await _bonjour?.stop();
          final attributes = <String, String>{
            for (final entry in advertisement.entries)
              if (entry.value is String ||
                  entry.value is num ||
                  entry.value is bool)
                entry.key: '${entry.value}',
          };
          _bonjour = BonsoirBroadcast(
            printLogs: false,
            service: BonsoirService(
              name: text(info['deviceName'], 'ScreenBridge'),
              type: '_screenbridge._tcp',
              port: 28183,
              attributes: attributes,
            ),
          );
          await _bonjour!.initialize();
          await _bonjour!.start();
        } catch (failure) {
          discoveryError = '$failure';
        }
        notifyListeners();
      });

  Future<void> disconnect() async => session?.close();
  Future<void> suspend() async {
    // iOS suspends background sockets. Release input and return to discovery on resume.
    _foreground = false;
    await disconnect();
    await _discoveryWrites;
    await _bonjour?.stop();
    _bonjour = null;
  }

  Future<void> resume() async {
    _foreground = true;
    if (ready) {
      await retryDiscovery();
    } else {
      await start();
    }
  }

  @override
  void pairing(PairingPrompt? value) {
    prompt = value;
    notifyListeners();
  }

  @override
  void authorized(
    ReceiverMode value,
    String computer,
    Map<String, dynamic> request,
  ) {
    mode = value;
    host = computer;
    hello = request;
    error = '';
    unawaited(native.setAwake(true));
    if (ready) unawaited(retryDiscovery());
    notifyListeners();
  }

  @override
  void composition(ReceiverMode value, ActiveComposition composition) {
    content = composition;
    final orientation = text(composition.layout['orientation']);
    unawaited(
      SystemChrome.setPreferredOrientations(switch (orientation) {
        'portrait' => [DeviceOrientation.portraitUp],
        'reverse-portrait' => [DeviceOrientation.portraitDown],
        'landscape' => [DeviceOrientation.landscapeLeft],
        'reverse-landscape' => [DeviceOrientation.landscapeRight],
        _ => [],
      }),
    );
    states.clear();
    values = {};
    history.clear();
    notifyListeners();
  }

  @override
  void state(Map<String, dynamic> value) {
    final id = text(value['buttonId']);
    states[id] = {...?states[id], ...value};
    notifyListeners();
  }

  @override
  void metrics(Map<String, dynamic> value) {
    values = value;
    for (final metric in {...history.keys, ...value.keys}) {
      final samples = history.putIfAbsent(metric, () => []);
      if (samples.length >= 60) samples.removeAt(0);
      samples.add(
        value[metric] is num ? (value[metric] as num).toDouble() : double.nan,
      );
    }
    _metricsExpiry?.cancel();
    _metricsExpiry = Timer(const Duration(seconds: 3), () {
      values = {};
      notifyListeners();
    });
    notifyListeners();
  }

  @override
  void videoConfigured(Map<String, dynamic> value) {
    video = value;
    unawaited(
      SystemChrome.setPreferredOrientations(
        integer(value['width']) > integer(value['height'])
            ? [
                DeviceOrientation.landscapeLeft,
                DeviceOrientation.landscapeRight,
              ]
            : [DeviceOrientation.portraitUp, DeviceOrientation.portraitDown],
      ),
    );
    notifyListeners();
  }

  @override
  void closed(ReceiverSession current, Object? failure) {
    if (session != current) return;
    session = null;
    _metricsExpiry?.cancel();
    mode = ReceiverMode.waiting;
    prompt = null;
    content = null;
    states.clear();
    values = {};
    video = {};
    hello = {};
    error = failure == null
        ? ''
        : failure is FormatException
        ? failure.message
        : failure is TimeoutException
        ? tr(
            'The connection timed out. Retry on Windows.',
            '連線逾時，請從 Windows 重試。',
          )
        : failure is SocketException
        ? tr(
            'The computer disconnected. Reconnect from Windows.',
            '電腦已中斷連線，請從 Windows 重新連線。',
          )
        : '$failure';
    unawaited(SystemChrome.setPreferredOrientations([]));
    unawaited(native.setAwake(false));
    if (ready) unawaited(retryDiscovery());
    notifyListeners();
  }
}
