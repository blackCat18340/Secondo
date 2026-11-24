import 'dart:async';

import 'package:flutter/services.dart';

/// Only display decoding and OS integration cross this boundary.
final class ReceiverNative {
  static const channel = MethodChannel('screenbridge/receiver');

  /// Frames are kept off the channel that serves the user interface: on
  /// Android this one is answered on a background thread of its own.
  static const frames = MethodChannel('screenbridge/frames');

  Future<Map<String, dynamic>> deviceInfo() async => Map<String, dynamic>.from(
    await channel.invokeMapMethod<String, dynamic>('deviceInfo') ?? const {},
  );

  Future<void> startUsbBridge(int port) =>
      channel.invokeMethod('startUsbBridge', {'port': port});
  Future<void> stopUsbBridge() => channel.invokeMethod('stopUsbBridge');
  Future<void> setAwake(bool enabled) =>
      channel.invokeMethod('setAwake', {'enabled': enabled});

  /// Hands a received package to the platform. Returns the reason the host
  /// should be told, or an empty string once the install is under way.
  Future<String> installUpdate(Uint8List bytes) async =>
      await channel.invokeMethod<String>('installUpdate', {
        'package': bytes,
      }) ??
      '';

  /// Installs a build already on disk, which is how one too large for a
  /// single packet arrives.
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

  /// Starts the platform's own UDP video receiver and returns the port and
  /// hexadecimal session the host is told to send to.
  Future<Map<String, dynamic>> startVideo(String peer) async =>
      Map<String, dynamic>.from(
        await channel.invokeMapMethod<String, dynamic>('startVideo', {
              'peer': peer,
            }) ??
            const {},
      );

  /// One interval of transport counters from that receiver, or nothing when
  /// it has not produced any since the last read.
  Future<Map<String, dynamic>> videoFeedback() async =>
      Map<String, dynamic>.from(
        await channel.invokeMapMethod<String, dynamic>('videoFeedback') ??
            const {},
      );

  Future<void> stopVideo() => channel.invokeMethod('stopVideo');
  Future<Map<String, dynamic>> videoStats() async => Map<String, dynamic>.from(
    await channel.invokeMapMethod<String, dynamic>('videoStats') ?? const {},
  );
}
