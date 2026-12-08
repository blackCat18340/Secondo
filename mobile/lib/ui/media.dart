import 'dart:async';
import 'dart:io';
import 'dart:math' as math;
import 'dart:ui' as ui;

import 'package:flutter/material.dart';
import 'package:flutter_svg/flutter_svg.dart';
import 'package:video_player/video_player.dart';

import '../receiver/controller.dart';
import '../receiver/models.dart';
import 'deck.dart';
import 'media_widget.dart';

Rect mediaDesignArea(Size canvas, double aspect, bool portrait) {
  if (!(aspect >= 1) || canvas.isEmpty) return Offset.zero & canvas;
  final width = portrait ? 1.0 : aspect, height = portrait ? aspect : 1.0;
  final scale = math.min(canvas.width / width, canvas.height / height);
  final size = Size(width * scale, height * scale);
  return Offset(
        (canvas.width - size.width) / 2,
        (canvas.height - size.height) / 2,
      ) &
      size;
}

class MediaView extends StatelessWidget {
  const MediaView({super.key, required this.receiver});
  final ReceiverController receiver;
  @override
  Widget build(BuildContext context) {
    final composition = receiver.content!, layout = composition.layout;
    final layers = objects(layout['layers']),
        widgets = objects(layout['widgets']);
    return ColoredBox(
      color: deckColor(layout['backgroundColor'], Colors.black),
      child: LayoutBuilder(
        builder: (context, box) {
          final area = mediaDesignArea(
            Size(box.maxWidth, box.maxHeight),
            number(layout['designAspect']),
            text(layout['orientation']).endsWith('portrait'),
          );
          return Stack(
            clipBehavior: Clip.hardEdge,
            children: [
              for (var i = 0; i < layers.length; i++)
                if (composition.files['$i'] != null)
                  Positioned.fromRect(
                    rect: area,
                    child: _Layer(
                      key: ValueKey('${composition.files['$i']!.path}:$i'),
                      file: composition.files['$i']!,
                      spec: layers[i],
                    ),
                  ),
              for (final spec in widgets)
                () {
                  final edge = math.min(area.width, area.height);
                  final width = number(spec['width'], .35) * edge;
                  final height = number(spec['height'], .22) * edge;
                  return Positioned(
                    left:
                        area.left +
                        number(spec['centerX'], .5) * area.width -
                        width / 2,
                    top:
                        area.top +
                        number(spec['centerY'], .5) * area.height -
                        height / 2,
                    width: width,
                    height: height,
                    child: CustomPaint(
                      painter: MediaWidgetPainter(
                        spec: spec,
                        values: receiver.values,
                        history: [
                          for (final point
                              in receiver.history[text(spec['metric'])] ??
                                  const [])
                            number(point),
                        ],
                      ),
                    ),
                  );
                }(),
            ],
          );
        },
      ),
    );
  }
}

class _Layer extends StatefulWidget {
  const _Layer({super.key, required this.file, required this.spec});
  final File file;
  final Map<String, dynamic> spec;
  @override
  State<_Layer> createState() => _LayerState();
}

class _LayerState extends State<_Layer> {
  VideoPlayerController? player;
  double ratio = 1;
  String error = '';
  @override
  void initState() {
    super.initState();
    unawaited(load());
  }

  Future<void> load() async {
    try {
      if (text(widget.spec['mime']).startsWith('video/')) {
        final controller = VideoPlayerController.file(widget.file);
        player = controller;
        await controller.initialize();
        await controller.setVolume(0);
        await controller.setLooping(true);
        if (!mounted) return;
        ratio = controller.value.aspectRatio;
        await controller.play();
      } else if (widget.file.path.endsWith('.svg')) {
        final source = await widget.file.readAsString();
        final viewBox = RegExp(
          r'''viewBox\s*=\s*["']\s*[-+\d.eE]+[\s,]+[-+\d.eE]+[\s,]+([-+\d.eE]+)[\s,]+([-+\d.eE]+)''',
        ).firstMatch(source);
        if (viewBox != null) {
          final width = double.tryParse(viewBox[1]!),
              height = double.tryParse(viewBox[2]!);
          if (width != null && height != null && width > 0 && height > 0) {
            ratio = width / height;
          }
        }
      } else {
        final codec = await ui.instantiateImageCodec(
          await widget.file.readAsBytes(),
        );
        final frame = await codec.getNextFrame();
        ratio = frame.image.width / frame.image.height;
        frame.image.dispose();
        codec.dispose();
      }
      if (mounted) setState(() {});
    } catch (failure) {
      if (mounted) setState(() => error = '$failure');
    }
  }

  @override
  void dispose() {
    unawaited(player?.dispose());
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => LayoutBuilder(
    builder: (context, box) {
      final s = widget.spec, cover = s['cover'] == true;
      final width = cover ? box.maxWidth : number(s['width'], 1) * box.maxWidth;
      final height = cover ? box.maxHeight : width / ratio;
      final fit = switch (s['fit']) {
        'fit' => BoxFit.contain,
        'fill' => BoxFit.fill,
        _ => BoxFit.cover,
      };
      Widget image;
      if (error.isNotEmpty) {
        image = const Center(
          child: Text(
            'Media could not be played',
            style: TextStyle(color: Colors.white),
          ),
        );
      } else if (player != null) {
        image = player!.value.isInitialized
            ? FittedBox(
                fit: fit,
                child: SizedBox(
                  width: player!.value.size.width,
                  height: player!.value.size.height,
                  child: VideoPlayer(player!),
                ),
              )
            : const Center(child: CircularProgressIndicator());
      } else if (widget.file.path.endsWith('.svg')) {
        image = SvgPicture.file(widget.file, fit: cover ? fit : BoxFit.contain);
      } else {
        image = Image.file(
          widget.file,
          fit: cover ? fit : BoxFit.contain,
          alignment: Alignment(
            number(s['centerX'], .5) * 2 - 1,
            number(s['centerY'], .5) * 2 - 1,
          ),
        );
      }
      return Stack(
        children: [
          Positioned(
            left: cover
                ? 0
                : number(s['centerX'], .5) * box.maxWidth - width / 2,
            top: cover
                ? 0
                : number(s['centerY'], .5) * box.maxHeight - height / 2,
            width: width,
            height: height,
            child: Opacity(
              opacity: number(s['opacity'], 1).clamp(0, 1),
              child: Transform.rotate(
                angle: number(s['rotation']) * math.pi / 180,
                child: image,
              ),
            ),
          ),
        ],
      );
    },
  );
}
