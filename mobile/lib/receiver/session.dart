import 'dart:async';
import 'dart:convert';
import 'dart:developer';
import 'dart:io';
import 'dart:typed_data';

import 'package:flutter/services.dart';

import '../protocol/packet.dart';
import '../protocol/security.dart';
import '../protocol/video.dart';
import 'models.dart';
import 'native_bridge.dart';
import 'storage.dart';

abstract interface class ReceiverEvents {
  void pairing(PairingPrompt? prompt);
  void authorized(ReceiverMode mode, String host, Map<String, dynamic> hello);
  void composition(ReceiverMode mode, ActiveComposition composition);
  void state(Map<String, dynamic> value);
  void metrics(Map<String, dynamic> values);
  void videoConfigured(Map<String, dynamic> value);
  void closed(ReceiverSession session, Object? error);
}

final class ReceiverSession {
  ReceiverSession(
    this.connection,
    this.identity,
    this.assets,
    this.native,
    this.events,
    this.capabilities,
  );
  final PacketConnection connection;
  final ReceiverIdentity identity;
  final ReceiverAssets assets;
  final ReceiverNative native;
  final ReceiverEvents events;
  final Map<String, dynamic> capabilities;
  final DeckStateOrder _order = DeckStateOrder();
  Map<String, dynamic> _hello = {}, _layout = {};
  List<IncomingAsset> _pending = [];
  final Map<String, File> _files = {};
  int _assetIndex = 0;
  ReceiverMode mode = ReceiverMode.waiting;
  NetworkVideo? _video;
  SessionKeys? _keys;
  Completer<({bool approved, bool remember})>? _approval;
  bool _closed = false, _authorized = false;
  bool _updateAuthorized = false;
  bool _videoReady = false, _udpVideo = false;
  bool _assetsReady = false;
  Timer? _pairingTimer, _feedback;
  bool get active => !_closed && _authorized;

  Future<void> run() async {
    Object? failure;
    try {
      final hello = await connection.read().timeout(
        const Duration(seconds: 10),
      );
      if (hello.type != PacketType.hello) {
        throw const FormatException(
          'The computer did not send a valid handshake.',
        );
      }
      _hello = hello.json;
      final host = text(_hello['hostId']);
      final purpose = text(_hello['purpose'], 'stream');
      if (host.isEmpty ||
          host.length > 128 ||
          ![
            'pair',
            'stream',
            'touchpad',
            'media',
            'deck',
            'update',
          ].contains(purpose)) {
        throw const FormatException('Invalid connection request.');
      }
      final network = text(_hello['security']).isNotEmpty;
      if (!network && !connection.socket.remoteAddress.isLoopback) {
        throw const FormatException(
          'Wi-Fi connections require secure pairing.',
        );
      }
      // A package arriving over USB is not covered by the session keys, so
      // an update is only taken from a paired, encrypted Wi-Fi link.
      if (purpose == 'update' && !network) {
        throw const FormatException(
          'App updates are available only over secure Wi-Fi.',
        );
      }
      if (network) {
        if (!await _networkHandshake(host, purpose)) return;
      } else if (!await _usbHandshake(host, purpose)) {
        return;
      }
      mode = switch (purpose) {
        'stream' => ReceiverMode.display,
        'touchpad' => ReceiverMode.touchpad,
        'media' => ReceiverMode.media,
        'deck' => ReceiverMode.deck,
        // An update session shows nothing: the package goes to the platform
        // installer, which puts its own prompt in front of the user.
        'update' => ReceiverMode.waiting,
        _ => throw const FormatException('Unsupported receiver mode.'),
      };
      final result = Map<String, dynamic>.from(capabilities)
        ..addAll({
          'deviceId': identity.id,
          'deviceName': capabilities['deviceName'],
          'mediaProtocol': mediaProtocol,
          'touchpadProtocol': touchpadProtocol,
          'virtualDeckProtocol': deckProtocol,
          'virtualDeckStateVersion': 1,
          'virtualDeckColorPicker': true,
          'virtualDeckTrackList': true,
          'virtualDeckVisibility': true,
          'mediaFonts': 1,
          'mediaCachedHashes': await assets.hashes(),
        });
      if (_keys != null) {
        result.addAll(_authentication!);
        if (mode == ReceiverMode.display) {
          // What the host is told about the UDP channel, whoever owns it.
          const udp = {
            'videoTransport': 'udp',
            'videoDatagramSize': 1200,
            'networkVideoVersion': 2,
            'networkFec': 'reed-solomon',
          };
          if (platformVideo) {
            // Android receives, reassembles, decrypts and decodes video in
            // the platform, as the original receiver did. A Dart isolate
            // cannot raise its thread priority, hold the low-latency Wi-Fi
            // lock, mark video DSCP or avoid allocating per datagram, and
            // every frame it assembled then had to cross back over the
            // platform channel. That is where the frame rate went.
            final started = await native.startVideo(
              connection.socket.remoteAddress.address,
            );
            _udpVideo = true;
            _feedback = Timer.periodic(
              const Duration(seconds: 1),
              (_) => unawaited(_reportVideo()),
            );
            result.addAll({
              ...udp,
              'videoPort': started['port'],
              'videoSession': started['session'],
            });
          } else {
            _video = await NetworkVideo.open(connection.socket.remoteAddress);
            _udpVideo = true;
            _video!.onFrame = (data, metadata) {
              if (!_videoReady || _closed) {
                _video?.frameDone(accepted: false);
                return;
              }
              native
                  .frame(data, metadata)
                  .then(
                    (accepted) {
                      _video?.frameDone(accepted: accepted);
                    },
                    onError: (Object error) {
                      _video?.frameDone(accepted: false);
                      unawaited(close(error));
                    },
                  );
            };
            _video!.onFeedback = (feedback) {
              if (_closed) return;
              native.videoStats().then(
                (stats) {
                  if (!_closed) {
                    _sendJson(PacketType.feedback, {...feedback, ...stats});
                  }
                },
                onError: (Object error) {
                  unawaited(close(error));
                },
              );
            };
            _video!.listen();
            result.addAll({
              ...udp,
              'videoPort': _video!.port,
              // Unsigned hexadecimal, the way the host parses it: sending
              // the number made Secondo.Host throw on every connect.
              'videoSession': _video!.session.toRadixString(16),
            });
          }
        }
      }
      await connection.json(PacketType.capabilities, result);
      connection.receiveKey = _keys?.incoming;
      connection.sendKey = _keys?.outgoing;
      _authorized = true;
      _updateAuthorized = purpose == 'update';
      events.authorized(mode, text(_hello['host'], 'Windows PC'), _hello);
      while (!_closed) {
        await _handle(await connection.read());
      }
    } catch (error) {
      if (!_closed) failure = error;
    } finally {
      await close(failure);
    }
  }

  Map<String, dynamic>? _authentication;

  Future<bool> _networkHandshake(String host, String purpose) async {
    final expected = purpose == 'pair'
        ? BridgeSecurity.pairingScheme
        : BridgeSecurity.sessionScheme;
    if (_hello['security'] != expected) {
      throw const FormatException('Unsupported connection security.');
    }
    final hostNonce = BridgeSecurity.decode(
      text(_hello['hostNonce']),
      length: 32,
    );
    final saved = await identity.token(host);
    if (saved != null &&
        BridgeSecurity.equal(
          BridgeSecurity.hostProof(
            BridgeSecurity.decode(saved, length: 32),
            host,
            hostNonce,
          ),
          BridgeSecurity.decode(text(_hello['authProof'])),
        )) {
      final token = BridgeSecurity.decode(saved, length: 32);
      final nonce = BridgeSecurity.randomBytes(32);
      final transcript = BridgeSecurity.sessionTranscript(
        host,
        identity.id,
        hostNonce,
        nonce,
      );
      final proof = BridgeSecurity.deviceProof(token, transcript);
      if (purpose == 'pair') {
        await connection.json(PacketType.pairingResult, {
          ...await _pairingResult(true, '', host, true),
          'security': BridgeSecurity.pairingScheme,
          'deviceNonce': base64Encode(nonce),
          'deviceProof': base64Encode(proof),
        });
        return false;
      }
      _keys = BridgeSecurity.sessionKeys(token, transcript);
      _authentication = {
        'security': BridgeSecurity.sessionScheme,
        'deviceNonce': base64Encode(nonce),
        'deviceProof': base64Encode(proof),
      };
      return true;
    }
    if (purpose != 'pair') {
      await connection.json(PacketType.pairingRequired, {
        'deviceId': identity.id,
        'deviceName': capabilities['deviceName'],
        'reason': 'Pair this device again in Secondo.',
      });
      return false;
    }
    final hostKey = BridgeSecurity.decode(text(_hello['hostPublicKey']));
    final key = BridgeSecurity.keyPair();
    final publicKey = BridgeSecurity.publicKey(key.publicKey);
    final nonce = BridgeSecurity.randomBytes(32);
    final transcript = BridgeSecurity.pairingTranscript(
      host,
      identity.id,
      hostNonce,
      hostKey,
      nonce,
      publicKey,
    );
    final keys = BridgeSecurity.pairingKeys(
      BridgeSecurity.sharedSecret(key.privateKey, hostKey),
      transcript,
    );
    final code = BridgeSecurity.pairingCode(keys.code, transcript);
    final request = base64UrlEncode(BridgeSecurity.randomBytes(18));
    _prompt(code);
    await connection.json(PacketType.pairingRequired, {
      'requestId': request,
      'code': code,
      'deviceId': identity.id,
      'deviceName': capabilities['deviceName'],
      'expiresInSeconds': 90,
      'security': BridgeSecurity.pairingScheme,
      'deviceNonce': base64Encode(nonce),
      'devicePublicKey': base64Encode(publicKey),
    });
    final confirmPacket = await connection.read().timeout(
      const Duration(seconds: 90),
    );
    final confirm = confirmPacket.json;
    if (confirmPacket.type != PacketType.pairingConfirm ||
        confirm['requestId'] != request ||
        confirm['code'] != code ||
        !BridgeSecurity.equal(
          BridgeSecurity.hmac(keys.confirm, transcript),
          BridgeSecurity.decode(text(confirm['confirmationProof'])),
        )) {
      throw const FormatException('The pairing confirmation did not match.');
    }
    final approval = await _approval!.future.timeout(
      const Duration(seconds: 90),
    );
    events.pairing(null);
    if (!approval.approved) return false;
    final token = BridgeSecurity.randomBytes(32);
    final tokenNonce = BridgeSecurity.randomBytes(12);
    final encrypted = BridgeSecurity.encryptToken(
      token,
      keys.token,
      tokenNonce,
      transcript,
    );
    await identity.remember(host, base64Encode(token), approval.remember);
    await connection.json(PacketType.pairingResult, {
      ...await _pairingResult(
        true,
        '',
        host,
        confirm['rememberDevice'] == true,
      ),
      'security': BridgeSecurity.pairingScheme,
      'tokenNonce': base64Encode(tokenNonce),
      'encryptedPairingToken': base64Encode(encrypted),
      'resultProof': base64Encode(
        BridgeSecurity.hmac(keys.result, [
          ...transcript,
          ...tokenNonce,
          ...encrypted,
        ]),
      ),
    });
    return false;
  }

  Future<bool> _usbHandshake(String host, String purpose) async {
    final token = await identity.token(host);
    if (token != null &&
        BridgeSecurity.equal(
          utf8.encode(token),
          utf8.encode(text(_hello['pairingToken'])),
        )) {
      if (purpose == 'pair') {
        await connection.json(
          PacketType.pairingResult,
          await _pairingResult(true, '', host, true),
        );
        return false;
      }
      return true;
    }
    final random = ByteData.sublistView(BridgeSecurity.randomBytes(4))
        .getUint32(0);
    final code = (random % 1000000).toString().padLeft(6, '0');
    final request = base64UrlEncode(BridgeSecurity.randomBytes(18));
    _prompt(code);
    await connection.json(PacketType.pairingRequired, {
      'requestId': request,
      'code': code,
      'deviceId': identity.id,
      'deviceName': capabilities['deviceName'],
      'expiresInSeconds': 90,
    });
    final packet = await connection.read().timeout(const Duration(seconds: 90));
    final confirm = packet.json;
    if (packet.type != PacketType.pairingConfirm ||
        confirm['requestId'] != request ||
        confirm['code'] != code) {
      throw const FormatException('The pairing confirmation did not match.');
    }
    final approval = await _approval!.future.timeout(
      const Duration(seconds: 90),
    );
    events.pairing(null);
    if (!approval.approved) return false;
    final newToken = base64Encode(BridgeSecurity.randomBytes(32));
    await identity.remember(host, newToken, approval.remember);
    await connection.json(
      PacketType.pairingResult,
      await _pairingResult(
        true,
        newToken,
        host,
        confirm['rememberDevice'] == true,
      ),
    );
    return false;
  }

  void _prompt(String code) {
    _approval = Completer();
    _pairingTimer = Timer(const Duration(seconds: 90), () {
      unawaited(close(TimeoutException('Pairing expired. Retry on Windows.')));
    });
    events.pairing(
      PairingPrompt(
        host: text(_hello['host'], 'Windows PC'),
        code: code,
        expiresAt: DateTime.now().add(const Duration(seconds: 90)),
        respond: (approved, remember) {
          if (_approval!.isCompleted) return;
          _approval!.complete((approved: approved, remember: remember));
          if (!approved) {
            unawaited(
              connection
                  .json(PacketType.pairingResult, {
                    'approved': false,
                    'reason': 'Pairing declined on the device.',
                  })
                  .whenComplete(() => close()),
            );
          }
        },
      ),
    );
  }

  Future<Map<String, dynamic>> _pairingResult(
    bool approved,
    String token,
    String host,
    bool rememberDevice,
  ) async => {
    'approved': approved,
    'pairingToken': token,
    'deviceId': identity.id,
    'deviceName': capabilities['deviceName'],
    'reason': '',
    'rememberedHost': await identity.remembered(host),
    'rememberDevice': rememberDevice,
  };

  /// One interval of the platform receiver's transport counters, sent on the
  /// control connection the way the Dart receiver sends its own.
  Future<void> _reportVideo() async {
    if (_closed) return;
    final value = await native.videoFeedback();
    if (value.isEmpty || _closed) return;
    _sendJson(PacketType.feedback, {...value, ...await native.videoStats()});
  }

  Future<void> _handle(WirePacket packet) async {
    if (!_authorized) throw const FormatException('Session is not authorized.');
    switch (packet.type) {
      case PacketType.sessionEnd:
        if (packet.payload.isNotEmpty) {
          throw const FormatException('Invalid end packet.');
        }
        await close();
      case PacketType.videoConfig:
        _require(ReceiverMode.display);
        _videoReady = false;
        final config = packet.json;
        if (integer(config['width']) < 1 ||
            integer(config['height']) < 1 ||
            integer(config['width']) > 16384 ||
            integer(config['height']) > 16384 ||
            !['video/avc', 'video/hevc'].contains(config['mime'])) {
          throw const FormatException('Unsupported video configuration.');
        }
        _video?.setFps(integer(config['fps'], 60));
        events.videoConfigured(config);
        await native.configureVideo(config, key: _keys?.video);
        _videoReady = true;
      case PacketType.videoFrame:
        _require(ReceiverMode.display);
        if (_udpVideo) {
          throw const FormatException('Unexpected TCP video.');
        }
        await native.frame(packet.payload, {
          'flags': packet.flags,
          'timestampUs': packet.timestampUs,
          'encrypted': false,
        });
      case PacketType.timeSync:
        _require(ReceiverMode.display);
        if (packet.payload.length != 24) {
          throw const FormatException('Invalid time sync.');
        }
        final result = ByteData(24)
          ..setUint64(
            0,
            ByteData.sublistView(packet.payload).getUint64(0, Endian.little),
            Endian.little,
          )
          ..setUint64(8, Timeline.now, Endian.little)
          ..setUint64(16, Timeline.now, Endian.little);
        await connection.send(PacketType.timeSync, result.buffer.asUint8List());
      case PacketType.deckConfig:
        _require(ReceiverMode.deck);
        await _configureAssets(packet.json, true);
      case PacketType.mediaConfig:
        _require(ReceiverMode.media);
        await _configureAssets(packet.json, false);
      case PacketType.mediaChunk:
        if (_pending.isEmpty || _assetIndex >= _pending.length) {
          throw const FormatException('Unexpected media data.');
        }
        await assets.append(packet.payload);
      case PacketType.mediaCommit:
        if (packet.payload.isNotEmpty || _assetIndex >= _pending.length) {
          throw const FormatException('Invalid media commit.');
        }
        final asset = _pending[_assetIndex];
        _files[asset.id.isEmpty ? '$_assetIndex' : asset.id] = await assets
            .commit();
        _assetIndex++;
        await _nextAsset();
      case PacketType.deckState:
        _require(ReceiverMode.deck);
        final state = packet.json;
        if (_order.accept(state)) events.state(state);
      case PacketType.mediaMetrics:
        _require(ReceiverMode.media);
        events.metrics(object(packet.json['values']));
      case PacketType.updatePackage:
        await _installUpdate(packet.payload);
      case PacketType.touchpadFeedback:
        _require(ReceiverMode.touchpad);
        if (packet.payload.length != 1 ||
            packet.payload[0] < 1 ||
            packet.payload[0] > 3) {
          throw const FormatException('Invalid touchpad feedback.');
        }
        if (object(_hello['touchpad'])['haptics'] != false) {
          await HapticFeedback.selectionClick();
        }
      default:
        throw FormatException('Unexpected packet ${packet.type}.');
    }
  }

  /// What the installer says when the device is already on this build or a
  /// newer one, which the host reports differently from a real failure.
  static const alreadyCurrent = 'secondo:up-to-date';

  /// Installing a package the desktop sent over the link it streams on.
  /// Android can do this and iOS cannot, which is the platform's answer to
  /// give, not a reason to take the feature off Android.
  Future<void> _installUpdate(Uint8List payload) async {
    if (!_updateAuthorized) {
      throw const FormatException(
        'The computer has not authorized an app update.',
      );
    }
    // One package per authorized session, so a second one cannot arrive
    // behind the first while the installer is already open.
    _updateAuthorized = false;
    // A build too large for one packet arrives as a link to the computer's
    // own short-lived download server. An APK cannot be mistaken for it: a
    // zip archive starts with PK, never with '{'.
    _sendJson(
      PacketType.updateResult,
      updateResult(
        payload.isNotEmpty && payload.first == 0x7b
            ? await _installFromLink(payload)
            : await native.installUpdate(payload),
      ),
    );
  }

  /// Fetches the build from the computer's download server and installs it,
  /// returning the reason the host is told, or an empty string once the
  /// install is under way.
  Future<String> _installFromLink(Uint8List payload) async {
    final link = object(jsonDecode(utf8.decode(payload)));
    final uri = Uri.tryParse(text(link['url']));
    final length = integer(link['length']);
    final digest = text(link['sha256']);
    // The link has to point back at the computer this session is already
    // authenticated with, not somewhere else it was told to fetch from.
    if (uri == null ||
        uri.scheme != 'http' ||
        uri.host != connection.socket.remoteAddress.address ||
        length < 1 ||
        digest.length != 64) {
      return 'The computer offered an update link this receiver cannot use.';
    }
    final file = File('${Directory.systemTemp.path}/secondo-update.apk');
    try {
      await fetchVerified(uri, length: length, sha256: digest, into: file);
      return await native.installUpdateFile(file.path);
    } on FormatException catch (failure) {
      return failure.message;
    } catch (failure) {
      return 'The update download failed: $failure';
    } finally {
      if (await file.exists()) await file.delete();
    }
  }

  /// The host's side of an install attempt, kept apart from the transfer so
  /// the wording it shows can be checked on its own.
  static Map<String, dynamic> updateResult(String reason) {
    final current = reason == alreadyCurrent;
    return {
      'accepted': reason.isEmpty,
      'code': current ? 'up-to-date' : '',
      'reason': reason.isEmpty
          ? ''
          : current
          ? 'This device already has this build.'
          : reason,
    };
  }

  void _require(ReceiverMode expected) {
    if (mode != expected) {
      throw const FormatException('Packet does not match the active mode.');
    }
  }

  /// Whether the platform owns UDP video reception, as Android's does. A
  /// test drives either side of this; nothing else should set it.
  static bool platformVideo = Platform.isAndroid;

  /// What this receiver understands, told to the host on connect and used
  /// to refuse anything newer.
  static const deckProtocol = 3, mediaProtocol = 5, touchpadProtocol = 4;

  /// What a layout has to satisfy before any of it is drawn. Separated from
  /// the transfer so the rules can be read and checked on their own.
  ///
  /// Throws [FormatException] with the reason the host is told.
  static void checkLayout(Map<String, dynamic> value, bool deck) {
    // A layout from a newer host is refused outright rather than drawn
    // half-right: the receiver advertises what it understands, and anything
    // past that is not something to guess at.
    // MediaConfig is unversioned on the Windows wire; mediaProtocol is
    // negotiated in Capabilities. DeckConfig carries its own version.
    final version = integer(value['version'], deck ? 0 : 1);
    if (version < 1 || version > (deck ? deckProtocol : mediaProtocol)) {
      throw const FormatException('Unsupported layout version.');
    }
    // Two widgets with one identity would share history and state, so the
    // second would silently inherit the first's readings.
    final widgetIds = <String>{};
    for (final widget in objects(value['widgets'])) {
      if (!widgetIds.add(text(widget['id']))) {
        throw const FormatException('Duplicate media panel widget identity.');
      }
    }
  }

  Future<void> _configureAssets(Map<String, dynamic> value, bool deck) async {
    _assetsReady = false;
    await assets.abort();
    checkLayout(value, deck);
    if (deck &&
        (integer(value['columns']) < 1 ||
            integer(value['columns']) > 100 ||
            integer(value['rows']) < 1 ||
            integer(value['rows']) > 100)) {
      throw const FormatException('Invalid Deck dimensions.');
    }
    final descriptors = objects(value[deck ? 'assets' : 'layers']);
    if (capabilities['platform'] == 'ios' &&
        descriptors.any((asset) => asset['mime'] == 'video/webm')) {
      throw const FormatException(
        'Use an MP4 video for this iPhone or iPad media panel.',
      );
    }
    if (descriptors.length > (deck ? 4096 : 12) ||
        objects(value['widgets']).length > 24) {
      throw const FormatException('The layout contains too many items.');
    }
    if (!deck) {
      final requested = objects(object(_hello['media'])['layers']);
      if (requested.length != descriptors.length ||
          List.generate(
            requested.length,
            (i) =>
                requested[i]['sha256'] != descriptors[i]['sha256'] ||
                requested[i]['length'] != descriptors[i]['length'] ||
                requested[i]['mime'] != descriptors[i]['mime'],
          ).any((changed) => changed)) {
        throw const FormatException('Media changed during the transfer.');
      }
    }
    // Fonts the widgets name follow the layers, each registered under the
    // key the widgets use once its bytes are verified.
    final fonts = deck ? const <Map<String, dynamic>>[] : objects(value['fonts']);
    if (fonts.length > 16 ||
        fonts.any((font) => !isFontKey(text(font['family'])))) {
      throw const FormatException('Invalid media panel font.');
    }
    _layout = value;
    _files.clear();
    _pending = [
      ...descriptors.map(IncomingAsset.new),
      for (final font in fonts)
        IncomingAsset({...font, 'id': 'font:${text(font['family'])}'}),
    ];
    _assetIndex = 0;
    await _nextAsset();
  }

  Future<void> _nextAsset() async {
    while (_assetIndex < _pending.length) {
      final asset = _pending[_assetIndex];
      if (!asset.cached) {
        await assets.begin(asset);
        return;
      }
      if (!await assets.contains(asset)) {
        throw const FormatException(
          'A cached image is missing. Reconnect to transfer it again.',
        );
      }
      _files[asset.id.isEmpty ? '$_assetIndex' : asset.id] = assets.file(asset);
      _assetIndex++;
    }
    // Everything this layout uses stays; the rest goes if the cache has
    // outgrown its budget.
    await assets.prune([for (final asset in _pending) asset.hash]);
    await _registerFonts();
    await connection.json(
      mode == ReceiverMode.deck
          ? PacketType.deckResult
          : PacketType.mediaResult,
      {'accepted': true, 'reason': ''},
    );
    _pending = [];
    if (_closed) return;
    _assetsReady = true;
    // A Deck widget reports its page as soon as it is shown. Publish the
    // composition only after its result is on the wire, including when
    // pruning/cached assets yield back to Flutter during startup.
    events.composition(mode, ActiveComposition(_layout, Map.from(_files)));
  }

  /// Families already handed to the engine, by key, with the hash of the
  /// file they were made from. The engine cannot drop a family again, so
  /// the same file is never registered twice.
  static final Map<String, String> _registeredFonts = {};

  Future<void> _registerFonts() async {
    for (final asset in _pending.where((asset) => asset.id.startsWith('font:'))) {
      final family = asset.id.substring(5);
      final file = _files[asset.id];
      if (file == null || _registeredFonts[family] == asset.hash) continue;
      final bytes = await file.readAsBytes();
      await (FontLoader(family)
            ..addFont(Future.value(ByteData.sublistView(bytes))))
          .load();
      _registeredFonts[family] = asset.hash;
    }
  }

  void event(Map<String, dynamic> value) {
    if (active && _assetsReady && mode == ReceiverMode.deck) {
      _sendJson(PacketType.deckEvent, value);
    }
  }

  void input(int type, Uint8List payload) {
    if (!active ||
        (type == PacketType.touch &&
            (mode != ReceiverMode.display ||
                !_videoReady ||
                _hello['touchEnabled'] != true)) ||
        (type == PacketType.touchpad && mode != ReceiverMode.touchpad)) {
      return;
    }
    unawaited(
      connection.send(type, payload).catchError((Object error) => close(error)),
    );
  }

  void _sendJson(int type, Map<String, dynamic> value) {
    if (!_closed) {
      unawaited(
        connection.json(type, value).catchError((Object error) => close(error)),
      );
    }
  }

  Future<void> close([Object? error]) async {
    if (_closed) return;
    _closed = true;
    _pairingTimer?.cancel();
    _feedback?.cancel();
    if (_approval != null && !_approval!.isCompleted) {
      _approval!.complete((approved: false, remember: false));
    }
    _video?.close();
    try {
      await connection.close();
      await assets.abort();
      if (mode == ReceiverMode.display) await native.stopVideo();
    } finally {
      events.pairing(null);
      events.closed(this, error);
    }
  }
}
