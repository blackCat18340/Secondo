import 'dart:async';
import 'dart:typed_data';

import 'package:flutter/foundation.dart'
    show Factory, TargetPlatform, defaultTargetPlatform;
import 'package:flutter/gestures.dart';
import 'package:flutter/material.dart';
import 'package:flutter/rendering.dart' show PlatformViewHitTestBehavior;
import 'package:flutter/services.dart';

import '../protocol/packet.dart';
import '../receiver/controller.dart';
import '../receiver/models.dart';

class InputSurface extends StatefulWidget {
  const InputSurface({
    super.key,
    required this.receiver,
    this.touchpad = false,
  });
  final ReceiverController receiver;
  final bool touchpad;
  @override
  State<InputSurface> createState() => _InputSurfaceState();
}

class _InputSurfaceState extends State<InputSurface> {
  final contacts = <int, ({int id, Offset position, double pressure})>{};
  Size size = Size.zero;
  int lastMove = 0;
  Timer? _orientationFallback;
  bool _allowOrientationMismatch = false;

  @override
  void dispose() {
    _orientationFallback?.cancel();
    super.dispose();
  }
  void send(PointerEvent event, int action) {
    if (size.isEmpty ||
        (action == 0 && contacts.length >= (widget.touchpad ? 5 : 10))) {
      return;
    }
    var contact = contacts[event.pointer];
    if (action == 0) {
      final used = contacts.values.map((v) => v.id).toSet();
      contact = (
        id: List.generate(10, (i) => i).firstWhere((i) => !used.contains(i)),
        position: event.localPosition,
        pressure: event.pressure,
      );
    }
    if (contact == null) return;
    contacts[event.pointer] = (
      id: contact.id,
      position: event.localPosition,
      pressure: event.pressure,
    );
    final now = event.timeStamp.inMicroseconds;
    if (action == 1 && now - lastMove < 4000) return;
    if (action == 1) lastMove = now;
    final list = contacts.values.toList(),
        header = widget.touchpad ? 6 : 4,
        stride = widget.touchpad ? 10 : 8;
    final data = ByteData(header + stride * list.length)
      ..setUint8(0, action)
      ..setUint8(1, action == 1 || action == 3 ? 255 : contact.id);
    if (widget.touchpad) {
      data.setUint16(2, (now ~/ 100) & 0xffff, Endian.little);
      data.setUint8(4, list.length);
    } else {
      data.setUint16(2, list.length, Endian.little);
    }
    final pad = object(widget.receiver.hello['touchpad']);
    final reportedWidth = number(
      pad['widthMm'],
      number(widget.receiver.info['physicalWidthMm']),
    );
    final reportedHeight = number(
      pad['heightMm'],
      number(widget.receiver.info['physicalHeightMm']),
    );
    final widthMm = reportedWidth > 0 ? reportedWidth : size.width / 160 * 25.4;
    final heightMm = reportedHeight > 0
        ? reportedHeight
        : size.height / 160 * 25.4;
    for (var i = 0; i < list.length; i++) {
      final item = list[i], offset = header + i * stride;
      data.setUint8(offset, item.id);
      data.setUint8(offset + 1, widget.touchpad ? 1 : 0);
      final x = (item.position.dx / size.width).clamp(0.0, 1.0),
          y = (item.position.dy / size.height).clamp(0.0, 1.0);
      data.setUint16(
        offset + 2,
        (x * (widget.touchpad ? widthMm / 25.4 * 100 : 65535)).round().clamp(
          0,
          65535,
        ),
        Endian.little,
      );
      data.setUint16(
        offset + 4,
        (y * (widget.touchpad ? heightMm / 25.4 * 100 : 65535)).round().clamp(
          0,
          65535,
        ),
        Endian.little,
      );
      if (widget.touchpad) {
        data.setUint8(offset + 6, 8);
        data.setUint8(offset + 7, 8);
      }
      data.setUint16(
        offset + (widget.touchpad ? 8 : 6),
        (item.pressure.clamp(0.0, 1.0) * 1024).round(),
        Endian.little,
      );
    }
    widget.receiver.session?.input(
      widget.touchpad ? PacketType.touchpad : PacketType.touch,
      data.buffer.asUint8List(),
    );
    if (action == 2) contacts.remove(event.pointer);
    if (action == 3) contacts.clear();
  }

  @override
  Widget build(BuildContext context) => LayoutBuilder(
    builder: (context, box) {
      final isAndroid = defaultTargetPlatform == TargetPlatform.android;
      final videoWidth = number(widget.receiver.video['width']);
      final videoHeight = number(widget.receiver.video['height']);
      final hasVideo = videoWidth > 0 && videoHeight > 0;
      final awaitingOrientation =
          !widget.touchpad &&
          isAndroid &&
          hasVideo &&
          videoWidth != videoHeight &&
          box.maxWidth != box.maxHeight &&
          (videoWidth > videoHeight) != (box.maxWidth > box.maxHeight);
      if (awaitingOrientation) {
        _orientationFallback ??= Timer(
          const Duration(milliseconds: 450),
          () {
            if (!mounted) return;
            setState(() => _allowOrientationMismatch = true);
          },
        );
      } else {
        _orientationFallback?.cancel();
        _orientationFallback = null;
        _allowOrientationMismatch = false;
      }

      final ratio = widget.touchpad
          ? box.maxWidth / box.maxHeight
          : hasVideo
          ? videoWidth / videoHeight
          : box.maxWidth / box.maxHeight;
      final width = box.maxWidth / box.maxHeight > ratio
          ? box.maxHeight * ratio
          : box.maxWidth;
      size = Size(width, width / ratio);
      final showAndroidVideo =
          hasVideo && (!awaitingOrientation || _allowOrientationMismatch);
      final pixelRatio = MediaQuery.devicePixelRatioOf(context);
      final surfaceKey = ValueKey<String>(
        '${widget.receiver.surfaceControl}-'
        '${(size.width * pixelRatio).round()}x'
        '${(size.height * pixelRatio).round()}',
      );
      return Center(
        child: SizedBox(
          width: size.width,
          height: size.height,
          child: Listener(
            behavior: HitTestBehavior.opaque,
            onPointerDown: (e) => send(e, 0),
            onPointerMove: (e) => send(e, 1),
            onPointerUp: (e) => send(e, 2),
            onPointerCancel: (e) => send(e, 3),
            child: widget.touchpad
                ? Center(
                    child: Text(
                      widget.receiver.tr('Touchpad', '觸控板'),
                      style: const TextStyle(
                        fontSize: 22,
                        color: Color(0xff62676c),
                      ),
                    ),
                  )
                : isAndroid
                ? showAndroidVideo
                    ? AndroidVideoSurface(
                        key: surfaceKey,
                        hybrid: widget.receiver.surfaceControl,
                      )
                    : const SizedBox.expand()
                : hasVideo
                ? const UiKitView(viewType: 'secondo/video')
                : const SizedBox.expand(),
          ),
        ),
      );
    },
  );
}

class AndroidVideoSurface extends StatelessWidget {
  const AndroidVideoSurface({super.key, required this.hybrid});

  final bool hybrid;

  @override
  Widget build(BuildContext context) => PlatformViewLink(
    viewType: 'secondo/video',
    surfaceFactory: (context, controller) => AndroidViewSurface(
      controller: controller as AndroidViewController,
      hitTestBehavior: PlatformViewHitTestBehavior.opaque,
      gestureRecognizers: const <Factory<OneSequenceGestureRecognizer>>{},
    ),
    onCreatePlatformView: (params) =>
        (hybrid
              ? PlatformViewsService.initHybridAndroidView(
                  id: params.id,
                  viewType: 'secondo/video',
                  layoutDirection: Directionality.of(context),
                  onFocus: () => params.onFocusChanged(true),
                )
              : PlatformViewsService.initExpensiveAndroidView(
                  id: params.id,
                  viewType: 'secondo/video',
                  layoutDirection: Directionality.of(context),
                  onFocus: () => params.onFocusChanged(true),
                ))
          ..addOnPlatformViewCreatedListener(params.onPlatformViewCreated)
          ..create(),
  );
}
