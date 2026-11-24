import 'dart:math' as math;
import 'dart:ui' as ui;

import 'package:flutter/material.dart';

/// The colour a key is set to, picked the way VirtualDeckColorPicker picks it:
/// hue across, saturation up and down, and brightness on its own bar.
///
/// Flutter derived all three from the vertical axis alone, so a dark
/// saturated colour could not be chosen at all.
class DeckColorGeometry {
  DeckColorGeometry(this.bounds)
      : unit = math.min(bounds.width, bounds.height) {
    final pad = unit * .065;
    font = math.max(9, unit * .06);
    final barHeight = math.max(8.0, unit * .06);
    bar = Rect.fromLTRB(
      bounds.left + pad,
      bounds.bottom - pad - barHeight,
      bounds.right - pad,
      bounds.bottom - pad,
    );
  }

  final Rect bounds;
  final double unit;
  late final double font;
  late final Rect bar;

  /// 2 for the brightness bar, 1 for the palette, 0 for neither. The bar is
  /// given extra room above and below so a thumb that thin can be grabbed.
  int regionAt(Offset at) {
    final reach = math.max(6.0, bounds.height * .035);
    if (Rect.fromLTRB(bar.left, bar.top - reach, bar.right, bar.bottom + reach)
        .contains(at)) {
      return 2;
    }
    return bounds.contains(at) ? 1 : 0;
  }

  /// Where a touch puts the colour, leaving the parts of it the touch did not
  /// address alone.
  HSVColor select(HSVColor current, Offset at, int region) {
    if (region == 2) {
      return current.withValue(
        ((at.dx - bar.left) / bar.width).clamp(0.0, 1.0),
      );
    }
    return current
        .withHue(((at.dx - bounds.left) / bounds.width).clamp(0.0, 1.0) * 360)
        .withSaturation(
          1 - ((at.dy - bounds.top) / bounds.height).clamp(0.0, 1.0),
        );
  }
}

const _hues = [
  Color(0xffff0000),
  Color(0xffffff00),
  Color(0xff00ff00),
  Color(0xff00ffff),
  Color(0xff0000ff),
  Color(0xffff00ff),
  Color(0xffff0000),
];

String deckColorHex(Color color) =>
    '#${color.toARGB32().toRadixString(16).substring(2).toUpperCase()}';

class DeckColorPainter extends CustomPainter {
  DeckColorPainter(this.hsv, this.title);
  final HSVColor hsv;
  final String title;

  @override
  void paint(Canvas canvas, Size size) {
    final bounds = Offset.zero & size;
    final geometry = DeckColorGeometry(bounds);
    final radius = Radius.circular(geometry.unit * .1);
    final round = RRect.fromRectAndRadius(bounds, radius);
    canvas.drawRRect(
      round,
      Paint()
        ..shader = ui.Gradient.linear(
          Offset(bounds.left, 0),
          Offset(bounds.right, 0),
          _hues,
          const [0, 1 / 6, 2 / 6, 3 / 6, 4 / 6, 5 / 6, 1],
        ),
    );
    // White towards the bottom lowers saturation; the black wash on top of it
    // is brightness, which the bar sets on its own.
    canvas.drawRRect(
      round,
      Paint()
        ..shader = ui.Gradient.linear(
          Offset(0, bounds.top),
          Offset(0, bounds.bottom),
          const [Color(0x00ffffff), Color(0xffffffff)],
        ),
    );
    canvas.drawRRect(
      round,
      Paint()..color = Color.fromARGB(((1 - hsv.value) * 255).round(), 0, 0, 0),
    );

    // A titled key names itself over the palette; an untitled one shows
    // only the colour, not its hex code.
    if (title.isNotEmpty) {
      final caption = title;
      final painter = _caption(caption, geometry.font);
      var shown = painter;
      var trimmed = caption;
      while (shown.width > bounds.width - geometry.unit * .17 &&
          trimmed.length > 1) {
        trimmed = '${trimmed.substring(0, trimmed.length - 2)}…';
        shown = _caption(trimmed, geometry.font);
      }
      final top = bounds.top + geometry.unit * .04;
      canvas.drawRRect(
        RRect.fromRectAndRadius(
          Rect.fromLTRB(
            bounds.center.dx - shown.width / 2 - geometry.font * .5,
            top,
            bounds.center.dx + shown.width / 2 + geometry.font * .5,
            top + shown.height + geometry.font * .4,
          ),
          Radius.circular(geometry.font * .4),
        ),
        Paint()..color = const Color(0xb4000000),
      );
      shown.paint(
        canvas,
        Offset(bounds.center.dx - shown.width / 2, top + geometry.font * .2),
      );
    }

    final marker = Offset(
      bounds.left + hsv.hue / 360 * bounds.width,
      bounds.top + (1 - hsv.saturation) * bounds.height,
    );
    final markerRadius = math.max(4.0, geometry.unit * .023);
    canvas.drawCircle(marker, markerRadius, Paint()..color = hsv.toColor());
    canvas.drawCircle(
      marker,
      markerRadius,
      Paint()
        ..style = PaintingStyle.stroke
        ..strokeWidth = 4
        ..color = const Color(0xff000000),
    );
    canvas.drawCircle(
      marker,
      markerRadius,
      Paint()
        ..style = PaintingStyle.stroke
        ..strokeWidth = 2
        ..color = const Color(0xffffffff),
    );

    final barRadius = Radius.circular(geometry.bar.height / 2);
    canvas.drawRRect(
      RRect.fromRectAndRadius(geometry.bar, barRadius),
      Paint()
        ..shader = ui.Gradient.linear(
          Offset(geometry.bar.left, 0),
          Offset(geometry.bar.right, 0),
          [
            const Color(0xff000000),
            HSVColor.fromAHSV(1, hsv.hue, hsv.saturation, 1).toColor(),
          ],
        ),
    );
    canvas.drawRRect(
      RRect.fromRectAndRadius(geometry.bar, barRadius),
      Paint()
        ..style = PaintingStyle.stroke
        ..strokeWidth = 1
        ..color = const Color(0xff50565a),
    );
    final thumb = geometry.bar.left + hsv.value * geometry.bar.width;
    final handle = RRect.fromRectAndRadius(
      Rect.fromLTRB(
        thumb - 3,
        geometry.bar.top - 3,
        thumb + 3,
        geometry.bar.bottom + 3,
      ),
      const Radius.circular(2),
    );
    canvas.drawRRect(handle, Paint()..color = const Color(0xffffffff));
    canvas.drawRRect(
      handle,
      Paint()
        ..style = PaintingStyle.stroke
        ..strokeWidth = 1
        ..color = const Color(0xff000000),
    );
  }

  TextPainter _caption(String value, double size) => TextPainter(
        text: TextSpan(
          text: value,
          style: TextStyle(color: Colors.white, fontSize: size, fontFamily: 'Roboto'),
        ),
        textDirection: ui.TextDirection.ltr,
      )..layout();

  @override
  bool shouldRepaint(covariant DeckColorPainter oldDelegate) =>
      oldDelegate.hsv != hsv || oldDelegate.title != title;
}
