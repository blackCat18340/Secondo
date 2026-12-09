import 'dart:async';

import 'package:flutter/services.dart';

final class ReceiverNative {
  static const channel = MethodChannel('secondo/receiver');

  static const frames = MethodChannel('secondo/frames');

  Future<Map<String, dynamic>> deviceInfo() async => Map<String, dynamic>.from(
    await channel.invokeMapMethod<String, dynamic>('deviceInfo') ?? const {},
  );

  Future<void> startUsbBridge(int port, Uint8List key) =>
      channel.invokeMethod('startUsbBridge', {'port': port, 'key': key});
  Future<void> stopUsbBridge() => channel.invokeMethod('stopUsbBridge');
  Future<void> startMdnsBroadcast({
    required String name,
    required String type,
    required int port,
    required Map<String, String> attributes,
  }) => channel.invokeMethod('startMdnsBroadcast', {
    'name': name,
    'type': type,
    'port': port,
    'attributes': attributes,
  });
  Future<void> stopMdnsBroadcast() => channel.invokeMethod('stopMdnsBroadcast');
  Future<void> setAwake(bool enabled) =>
      channel.invokeMethod('setAwake', {'enabled': enabled});

  Future<String> installUpdate(Uint8List bytes) async =>
      await channel.invokeMethod<String>('installUpdate', {
        'package': bytes,
      }) ??
      '';

  Future<String> installUpdateFile(String path) async =>
      await channel.invokeMethod<String>('installUpdateFile', {
        'path': path,
      }) ??
      '';

  Future<void> configureVideo(Map<String, dynamic> config, {Uint8List? key}) =>
      frames.invokeMethod('configureVideo', {...config, 'key': ?key});

  Future<bool> frame(Uint8List data, Map<String, dynamic> metadata) async =>
      await frames.invokeMethod<bool>('videoFrame', {
        ...metadata,
        'data': data,
      }) ??
      false;

  Future<Map<String, dynamic>> startVideo(String peer) async =>
      Map<String, dynamic>.from(
        await channel.invokeMapMethod<String, dynamic>('startVideo', {
              'peer': peer,
            }) ??
            const {},
      );

  Future<Map<String, dynamic>> videoFeedback() async =>
      Map<String, dynamic>.from(
        await channel.invokeMapMethod<String, dynamic>('videoFeedback') ??
            const {},
      );

  Future<void> stopVideo() => channel.invokeMethod('stopVideo');
  Future<Map<String, dynamic>> videoStats() async => Map<String, dynamic>.from(
    await channel.invokeMapMethod<String, dynamic>('videoStats') ?? const {},
  );

  Future<Uint8List> controlCryptoAesGcm(
    bool encrypt,
    Uint8List key,
    Uint8List header,
    Uint8List payload,
  ) async {
    try {
      final res = await frames.invokeMethod<Uint8List>(
        'controlCryptoAesGcm',
        {
          'encrypt': encrypt,
          'key': key,
          'header': header,
          'payload': payload,
        },
      );
      if (res == null) {
        throw const FormatException('Control crypto returned null.');
      }
      return res;
    } on PlatformException catch (e) {
      throw FormatException(
        'Control packet authentication/crypto failed: ${e.message ?? e.code}',
      );
    }
  }
}
