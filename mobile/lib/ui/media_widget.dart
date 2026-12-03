import 'dart:async';
import 'dart:math' as math;
import 'dart:ui' as ui;

import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter/scheduler.dart';

import '../receiver/models.dart';
import 'deck.dart';

/// Everything a monitor widget's look is made of, read the way
/// MediaWidgetStyle reads it so a panel drawn here matches the one the
/// editor previews.
class MediaWidgetStyle {
  MediaWidgetStyle(Map<String, dynamic> value, String kind)
      : look = _choice(value['look'], 'instrument', looks),
        fontFamily = isFontKey(text(value['fontFamily']))
            ? text(value['fontFamily'])
            : 'system',
        fontWeight = _weight(integer(value['fontWeight'], 550)),
        fontSize = _bounded(value['fontSize'], _defaultFontSize(kind), .04, .90),
        alignment = _choice(value['alignment'], 'left',
            const ['left', 'center', 'right']),
        graphicSize = _bounded(value['graphicSize'], 1, .25, 1),
        glow = _bounded(value['glow'], 0, 0, 1),
        graphicX = _bounded(value['graphicX'], 0, -.6, .6),
        graphicY = _bounded(value['graphicY'], 0, -.6, .6),
        borderColor = deckColor(value['borderColor'], const Color(0xff3c5356)),
        borderWidth = _bounded(value['borderWidth'], 1, 1, 12),
        borderRadius = _bounded(value['borderRadius'], 11, 0, 80),
        colorMode = _choice(value['colorMode'], 'fixed',
            const ['fixed', 'threshold']),
        innerColorMode = _choice(value['innerColorMode'], 'fixed',
            const ['fixed', 'threshold']),
        centerColorMode = _choice(value['centerColorMode'], 'fixed',
            const ['fixed', 'threshold']),
        hasCenterColor = text(value['centerColor']).isNotEmpty,
        centerColor = deckColor(value['centerColor'], const Color(0xfff1f5f6)),
        innerThresholds = _thresholds(value['innerThresholds']),
        centerThresholds = _thresholds(value['centerThresholds']),
        centerMetric = text(value['centerMetric']),
        centerLabel = text(value['centerLabel']),
        outerLabel = text(value['outerLabel']),
        legendPosition = _choice(value['legendPosition'], 'bottom',
            const ['top', 'bottom', 'left', 'right']),
        caption = text(value['caption']),
        innerMaximum = _positive(value['innerMaximum'], 100);

  /// instrument: 270° gauge with ticks. matrix: dot-matrix LED.
  /// minimal: full thin rings. analog: needle dial. segment: seven-segment
  /// VFD. terminal: framed monospace panels.
  static const looks = [
    'instrument', 'matrix', 'minimal', 'analog', 'segment', 'terminal',
  ];

  final String look, fontFamily, alignment, colorMode, innerColorMode;
  final String centerColorMode, centerMetric, centerLabel, outerLabel;
  final String legendPosition, caption;
  final int fontWeight;
  final double fontSize, graphicSize, graphicX, graphicY, glow;
  final double borderWidth, borderRadius, innerMaximum;
  final Color borderColor, centerColor;
  final bool hasCenterColor;
  final List<MapEntry<double, Color>> innerThresholds, centerThresholds;

  /// Each shape carries a different amount of text, so each starts from a
  /// different share of its own box.
  static double _defaultFontSize(String kind) => switch (kind) {
        'ring' => .20,
        'dual-ring' => .17,
        'arc' => .26,
        'bar' => .28,
        'chart' => .24,
        'text' => .34,
        _ => .46,
      };

  static int _weight(int value) =>
      const [400, 550, 700].contains(value) ? value : 550;

  static String _choice(Object? value, String fallback, List<String> allowed) {
    final picked = text(value, fallback);
    return allowed.contains(picked) ? picked : fallback;
  }

  static double _bounded(Object? value, double fallback, double low, double high) {
    final picked = value == null ? fallback : number(value, fallback);
    return picked.isFinite ? picked.clamp(low, high).toDouble() : fallback;
  }

  static double _positive(Object? value, double fallback) {
    final picked = number(value, fallback);
    return picked.isFinite && picked > 0 && picked <= 1000000000
        ? picked
        : fallback;
  }

  static List<MapEntry<double, Color>> _thresholds(Object? value) => [
        for (final entry in objects(value))
          MapEntry(number(entry['value']), deckColor(entry['color'])),
      ]..sort((a, b) => a.key.compareTo(b.key));
}

/// One reading as a widget shows it: the number, its unit, the share of the
/// range it fills, and the colour it is drawn in.
class _Reading {
  _Reading(this.number, this.unit, this.fraction, this.color);
  final String number, unit;
  final double fraction;
  final Color color;
  String get text => number + unit;
}

/// The shape, numbers and text of one monitor widget. MediaWidgetPreview in
/// the Windows editor draws the same geometry; change both together.
class MediaWidgetPainter extends CustomPainter {
  MediaWidgetPainter({
    required this.spec,
    required this.values,
    required this.history,
  }) : style = MediaWidgetStyle(
          object(spec['style']),
          text(spec['kind'], 'value'),
        ),
        super(repaint: _glowReady);

  final Map<String, dynamic> spec;
  final Map<String, Object?> values;
  final List<double> history;
  final MediaWidgetStyle style;

  String get kind => text(spec['kind'], 'value');

  /// How tall figures stand against the font size in the faces a panel uses.
  static const _figureHeight = .71;

  /// The line-thickness settings against the defaults a new widget starts
  /// with: at the default a look draws exactly as designed, and the editor's
  /// sliders thicken or thin its main line from there, as the editor does.
  double get _thick {
    final standard = switch (kind) {
      'dual-ring' || 'arc' => .04,
      'bar' => .10,
      'chart' => 3 / 180,
      _ => .06,
    };
    return number(spec['strokeWidth'], standard) / standard;
  }

  double get _innerThick => number(spec['innerStrokeWidth'], 5 / 150) / (5 / 150);
  bool get round => kind == 'ring' || kind == 'dual-ring';
  bool get gauge => round || kind == 'arc';

  double metric(String key) {
    final raw = values[key];
    return raw is num && raw.isFinite ? raw.toDouble() : double.nan;
  }

  double fraction(double value) {
    final min = number(spec['minimum']), max = number(spec['maximum'], 100);
    return value.isFinite && max > min
        ? ((value - min) / (max - min)).clamp(0.0, 1.0)
        : 0;
  }

  Color resolve(double value, Color fallback, String mode,
      List<MapEntry<double, Color>> thresholds) {
    if (mode != 'threshold' || !value.isFinite) return fallback;
    var result = fallback;
    for (final threshold in thresholds) {
      if (value >= threshold.key) result = threshold.value;
    }
    return result;
  }

  /// The same reading, written the same way on every surface.
  static String format(String metric, double value) {
    if (!value.isFinite) return '—';
    final unit = metric.endsWith('temperature')
        ? ' °C'
        : metric.endsWith('usage')
            ? '%'
            : metric.endsWith('power')
                ? ' W'
                : metric.endsWith('clock')
                    ? ' MHz'
                    : metric.startsWith('memory.')
                        ? ' GB'
                        : metric.startsWith('network.')
                            ? ' Mbps'
                            : '';
    final decimals = metric.startsWith('network.') ||
            metric.startsWith('memory.') && !metric.endsWith('usage')
        ? 1
        : 0;
    return '${value.toStringAsFixed(decimals)}$unit';
  }

  static (String, String) split(String formatted) {
    final match = RegExp(r'^([-\d.,]+)\s*(.*)$').firstMatch(formatted);
    return match == null ? (formatted, '') : (match[1]!, match[2]!);
  }

  // ------------------------------------------------------------ shared state
  late Color _ink, _muted, _track;
  late double _scale;
  late String _label;
  late _Reading _main, _inner, _center;

  _Reading _read(String key, Color base, String mode,
      List<MapEntry<double, Color>> thresholds, double Function(double) share) {
    final value = metric(key);
    final (n, u) = split(format(key, value));
    return _Reading(n, u, share(value), resolve(value, base, mode, thresholds));
  }

  /// A track drawn in the old teal-grey defaults reads as a stain on a
  /// photo; those and an unset track become a faint white.
  static Color _trackColor(Object? value) {
    final raw = text(value).toLowerCase();
    return raw.isEmpty || const ['#334147', '#2a2a2d', '#2b393f'].contains(raw)
        ? const Color(0x1fffffff)
        : deckColor(raw);
  }

  /// Repainted when a glow finishes, so the widget shows it.
  static final _glowReady = ValueNotifier(0);

  /// A reading lands on every widget at once. Reading back all their
  /// drawings in one frame dropped it, and blurring them all at once starved
  /// the screen of CPU, so one widget starts per frame and the blurs queue.
  static Duration? _glowFrame;
  static Future<void> _glowQueue = Future.value();

  /// Glows still being worked out. The panel shows the last reading until
  /// none are left, so every widget turns to the new one in the same frame.
  static var _pending = 0;

  ui.Image? _glow;
  Size? _glowSize;
  bool _retired = false;

  /// The painter whose reading is still on screen while this one's glow is
  /// worked out: the number and its glow change together, never apart.
  MediaWidgetPainter? _before;

  @override
  void paint(Canvas canvas, Size size) {
    _prepare();
    if (style.glow <= 0) {
      _draw(canvas, size);
      return;
    }
    final shortEdge = size.width / math.max(.01, number(spec['width'], .35));
    final cell = shortEdge / glowCells, reach = shortEdge * glowReach;
    if (_glowSize != size) {
      final scheduler =
          _glow == null && _before == null ? null : SchedulerBinding.instance;
      final frame = scheduler?.currentSystemFrameTimeStamp;
      if (scheduler == null || frame != _glowFrame) {
        _glowFrame = frame ?? _glowFrame;
        _startGlow(size, cell, reach);
      } else {
        scheduler.addPostFrameCallback((_) => _glowReady.value++);
      }
    }
    if (_glow != null && _pending == 0 && _before != null) {
      _before!._glow?.dispose();
      _before!._glow = null;
      _before = null;
    }
    final shown = _before ?? this;
    if (shown != this) shown._prepare();
    final glow = shown._glow;
    if (glow != null) {
      canvas.drawImageRect(
          glow,
          Offset.zero & Size(glow.width.toDouble(), glow.height.toDouble()),
          Rect.fromLTWH(-reach, -reach, glow.width * cell, glow.height * cell),
          Paint()
            ..filterQuality = FilterQuality.low
            ..colorFilter = ColorFilter.mode(
                shown.kind == 'text' ? shown._ink : shown._main.color,
                BlendMode.srcIn));
    }
    shown._draw(canvas, size);
  }

  /// The glow from [glowAlpha], the editor's own steps: the drawing's
  /// coverage on the glow grid, blurred off the UI thread, then laid under
  /// the drawing in the reading's colour.
  void _startGlow(Size size, double cell, double reach) {
    _glowSize = size;
    _glow?.dispose();
    _glow = null;
    final width = ((size.width + reach * 2) / cell).ceil(),
        height = ((size.height + reach * 2) / cell).ceil();
    final recorder = ui.PictureRecorder();
    _draw(
        Canvas(recorder)
          ..scale(1 / cell)
          ..translate(reach, reach),
        size);
    final picture = recorder.endRecording();
    final mask = picture.toImageSync(width, height);
    picture.dispose();
    final strength = style.glow;
    _pending++;
    () async {
      try {
        await _workGlow(mask, width, height, strength);
      } finally {
        _pending--;
        _glowReady.value++;
      }
    }();
  }

  Future<void> _workGlow(
      ui.Image mask, int width, int height, double strength) async {
    final pixels = await mask.toByteData();
    mask.dispose();
    if (pixels == null || _retired) return;
    final coverage = Uint8List(width * height);
    for (var i = 0; i < coverage.length; i++) {
      coverage[i] = pixels.getUint8(i * 4 + 3);
    }
    final job = _glowQueue.then<Uint8List?>((_) => _retired
        ? null
        : compute(_glowJob, (coverage, width, height, strength)));
    _glowQueue = job.then<void>((_) {}, onError: (_) {});
    final alpha = await job;
    if (alpha == null) return;
    // Alpha in every channel reads the same premultiplied or not; the
    // colour comes from the paint.
    final rgba = Uint8List(alpha.length * 4);
    for (var i = 0; i < alpha.length; i++) {
      rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = rgba[i * 4 + 3] = alpha[i];
    }
    final done = Completer<ui.Image>();
    ui.decodeImageFromPixels(
        rgba, width, height, ui.PixelFormat.rgba8888, done.complete);
    final image = await done.future;
    if (_retired) {
      image.dispose();
      return;
    }
    _glow = image;
  }

  void _prepare() {
    _ink = deckColor(spec['textColor']);
    _muted = _ink.withAlpha(140);
    _track = _trackColor(spec['trackColor']);
    _scale = style.fontSize / MediaWidgetStyle._defaultFontSize(kind);
    _label = spec['showTitle'] == true ? text(spec['title']) : '';
    _main = _read(
        text(spec['metric']),
        deckColor(spec['color'], const Color(0xff2f9271)),
        style.colorMode,
        MediaWidgetStyle._thresholds(spec['thresholds']),
        fraction);
    final secondaryKey = text(spec['secondaryMetric']);
    _inner = _read(
        secondaryKey,
        deckColor(spec['secondaryColor'], const Color(0xffededed)),
        style.innerColorMode,
        style.innerThresholds,
        (v) => v.isFinite ? (v / style.innerMaximum).clamp(0.0, 1.0) : 0);
    final centerKey =
        style.centerMetric.isEmpty ? text(spec['metric']) : style.centerMetric;
    _center = _read(centerKey, style.hasCenterColor ? style.centerColor : _ink,
        style.centerColorMode, style.centerThresholds, fraction);
  }

  void _draw(Canvas canvas, Size size) {
    final frame = Offset.zero & size;
    if (kind == 'text') {
      _textWidget(canvas, size);
      return;
    }
    if (spec['showBorder'] == true && !gauge && style.look != 'terminal') {
      canvas.drawRRect(
        RRect.fromRectAndRadius(frame.deflate(style.borderWidth / 2),
            Radius.circular(style.borderRadius)),
        Paint()
          ..style = PaintingStyle.stroke
          ..strokeWidth = style.borderWidth
          ..color = style.borderColor,
      );
    }
    final box = _box(size);
    switch (kind) {
      case 'ring':
      case 'dual-ring':
        _round(canvas, box, kind == 'dual-ring');
      case 'arc':
        _arcGauge(canvas, box);
      case 'bar':
        _bar(canvas, frame);
      case 'chart':
        _chart(canvas, frame);
      default:
        _value(canvas, frame);
    }
    if (style.caption.isNotEmpty) {
      final p = _tp(style.caption, (gauge ? box.width * .055 : size.height * .14) * _scale,
          _muted, weight: 400);
      _put(canvas, p, gauge ? box.center.dx : _alignX(frame),
          gauge ? box.bottom + p.height : size.height - p.height * .2,
          gauge ? 'center' : style.alignment);
    }
  }

  /// The square a round gauge sits in, or the box an arc sits in, after the
  /// size and offset controls.
  Rect _box(Size size) {
    if (round) {
      final s = math.min(size.width, size.height) * style.graphicSize;
      return Rect.fromLTWH((size.width - s) / 2 + s * style.graphicX,
          (size.height - s) / 2 + s * style.graphicY, s, s);
    }
    final w = size.width * style.graphicSize, h = size.height * style.graphicSize;
    return Rect.fromLTWH((size.width - w) / 2 + w * style.graphicX,
        (size.height - h) / 2 + h * style.graphicY, w, h);
  }

  double _alignX(Rect frame) => style.alignment == 'center'
      ? frame.center.dx
      : style.alignment == 'right'
          ? frame.right
          : frame.left;

  // ------------------------------------------------------------------ gauges
  void _round(Canvas canvas, Rect box, bool dual) {
    final s = box.width, c = box.center;
    final k = _scale;
    switch (style.look) {
      case 'minimal':
        final st = s * (dual ? .07 : .045) * _thick;
        final r = s / 2 - st / 2 - s * (dual ? .02 : .03);
        _stroke(canvas, c, r, -90, 360, st, dual ? _main.color.withAlpha(41) : _track);
        _stroke(canvas, c, r, -90, 360 * _main.fraction, st, _main.color, cap: true);
        if (dual) {
          final st2 = s * .07 * _innerThick, r2 = r - (st + st2) / 2 - s * .025;
          _stroke(canvas, c, r2, -90, 360, st2, _ink.withAlpha(31));
          _stroke(canvas, c, r2, -90, 360 * _inner.fraction, st2, _inner.color, cap: true);
        }
        final reading = dual ? _center : _main;
        _reading(canvas, reading, c.dx, c.dy, s * (dual ? .17 : .22) * k, 'center',
            weight: 500, max: s * .6, hang: true, middle: true);
        _labelAt(canvas, dual ? style.centerLabel : _label, c.dx,
            c.dy + s * (dual ? .15 : .18), s * (dual ? .05 : .06) * k);
      case 'matrix':
        final th = s * (dual ? .06 : .075) * _thick;
        final r = s / 2 - th / 2 - s * .02;
        _segments(canvas, c, r, th, 36, 135, 270, _main.fraction, _main.color, 2.2);
        if (dual) {
          _segments(canvas, c, r - s * .1, s * .045 * _innerThick, 28, 135, 270,
              _inner.fraction, _inner.color, 3);
        }
        _labelAt(canvas, dual ? style.centerLabel : _label, c.dx,
            c.dy - s * (dual ? .13 : .15), s * (dual ? .06 : .065) * k);
        final reading = dual ? _center : _main;
        _matrix(canvas, reading, c.dx, c.dy + s * .02,
            s * (dual ? .024 : .034) * k, 'center', s * (dual ? .62 : .7));
        if (dual) _legend(canvas, c, s);
      case 'analog':
        final r = s * .45;
        _dial(canvas, c, r, 135, 270, 6, 5, s);
        if (dual) _needle(canvas, c, _inner.fraction, 135, 270, _inner.color, s * .012 * _innerThick, r * .62, s * .05);
        _needle(canvas, c, _main.fraction, 135, 270, _main.color, s * .018 * _thick, r * .9, s * .06);
        _hub(canvas, c, s);
        _labelAt(canvas, dual ? style.centerLabel : _label, c.dx, c.dy - s * .16,
            s * .06 * k);
        _reading(canvas, dual ? _center : _main, c.dx, c.dy + s * .3,
            s * .12 * k, 'center', weight: 400, max: s * .5, hang: true);
      case 'segment':
        _radialBars(canvas, c, s * .47, s * (dual ? .08 : .1) * _thick, 44, 135, 270,
            _main.fraction, _main.color, s * .014);
        if (dual) {
          _radialBars(canvas, c, s * .36, s * .05 * _innerThick, 34, 135, 270, _inner.fraction,
              _inner.color, s * .012);
        }
        _labelAt(canvas, dual ? style.centerLabel : _label, c.dx,
            c.dy - s * (dual ? .13 : .16), s * (dual ? .055 : .06) * k);
        _seven(canvas, (dual ? _center : _main).text, c.dx,
            c.dy + s * (dual ? .03 : .04), s * (dual ? .13 : .18) * k,
            (dual ? _center : _main).color, 'center', s * (dual ? .55 : .66));
        if (dual) _legend(canvas, c, s);
      case 'terminal':
        final title = dual
            ? (style.centerLabel.isEmpty ? _label : style.centerLabel)
            : _label;
        _frame(canvas, box, title, s * .07 * k);
        final reading = dual ? _center : _main;
        _reading(canvas, reading, c.dx, box.top + s * (dual ? .42 : .5),
            s * (dual ? .24 : .3) * k, 'center',
            weight: 500, family: 'monospace', max: s * .84, hang: true);
        final left = box.left + s * .08, right = box.right - s * .08;
        if (dual) {
          // btop rows: name, a meter to the value, the value.
          for (final (row, outer) in [(.66, true), (.82, false)]) {
            final reading = outer ? _main : _inner;
            final y = box.top + s * row, size = s * .06;
            _monoLabel(canvas, _shortName(outer), left, y, size);
            final value = _tp(reading.text, size, _ink, weight: 500, family: 'monospace');
            _put(canvas, value, right, y, 'right');
            _meter(canvas, left + s * .14, right - value.width - s * .04, y,
                s * .05 * (outer ? _thick : _innerThick),
                reading.fraction, reading.color);
          }
        } else {
          _meter(canvas, left, right, box.top + s * .74, s * .075 * _thick, _main.fraction,
              _main.color);
          _scaleEnds(canvas, Offset(left, box.top + s * .86), right - left, s * .05,
              family: 'monospace');
        }
      default: // instrument
        final st = s * (dual ? .045 : .055) * _thick;
        final r = s / 2 - st / 2 - s * .02;
        _stroke(canvas, c, r, 135, 270, st, _track);
        _stroke(canvas, c, r, 135, 270 * _main.fraction, st, _main.color);
        if (dual) {
          final st2 = s * .032 * _innerThick, r2 = r - s * .1;
          _stroke(canvas, c, r2, 135, 270, st2, _track);
          _stroke(canvas, c, r2, 135, 270 * _inner.fraction, st2, _inner.color);
        } else {
          _ticks(canvas, c, r - st / 2 - s * .03, 135, 270, 50, 5,
              s * .02, s * .045, _main.fraction, _main.color);
          final from = _at(c, r, 135), to = _at(c, r, 45);
          _scaleEnds(canvas, Offset(from.dx + s * .06, from.dy + s * .02),
              to.dx - from.dx - s * .12, s * .042);
        }
        _marker(canvas, c, r, st, 135 + 270 * _main.fraction);
        _labelAt(canvas, dual ? style.centerLabel : _label, c.dx,
            c.dy - s * (dual ? .1 : .12), s * (dual ? .065 : .07) * k);
        _reading(canvas, dual ? _center : _main, c.dx, c.dy + s * .1,
            s * (dual ? .23 : .25) * k, 'center', max: s * .62, hang: true);
        if (dual) _legend(canvas, c, s);
    }
  }

  void _arcGauge(Canvas canvas, Rect box) {
    final w = box.width, k = _scale;
    final cx = box.center.dx;
    switch (style.look) {
      case 'minimal':
        final st = w * .05 * _thick, r = math.min(w * .36, box.height * .5);
        final c = Offset(cx, box.top + st / 2 + r + w * .02);
        _stroke(canvas, c, r, 150, 240, st, _track, cap: true);
        _stroke(canvas, c, r, 150, 240 * _main.fraction, st, _main.color, cap: true);
        _reading(canvas, _main, cx, c.dy + w * .05, w * .15 * k, 'center',
            weight: 500, max: r * 1.4, hang: true);
        _labelAt(canvas, _label, cx, c.dy + w * .13, w * .045 * k);
      case 'matrix':
        final r = math.min(w * .4, box.height * .78);
        final c = Offset(cx, box.top + box.height * .92);
        _segments(canvas, c, r, w * .09 * _thick, 20, 180, 180, _main.fraction, _main.color, 2.6);
        _labelAt(canvas, _label, cx, c.dy - r * .52, w * .045 * k);
        _matrix(canvas, _main, cx, c.dy - r * .18, w * .022 * k, 'center', r * 1.2);
      case 'analog':
        // A VU meter: the needle sweeps the upper band, the reading sits
        // under the pivot and the name in the corner, clear of the needle.
        final r = math.min(w * .42, box.height * .66);
        final c = Offset(cx, box.top + box.height * .74);
        _dial(canvas, c, r, 200, 140, 5, 4, w);
        _needle(canvas, c, _main.fraction, 200, 140, _main.color, w * .018 * _thick, r * .92, w * .05);
        _hub(canvas, c, w);
        _labelAt(canvas, _label, box.left, box.top + w * .05, w * .045 * k, align: 'left');
        _reading(canvas, _main, cx, box.bottom - w * .005, w * .09 * k, 'center',
            weight: 400, max: r, hang: true);
      case 'segment':
        final c = Offset(cx, box.top + box.height * .92);
        final r = math.min(w * .44, box.height * .86);
        _radialBars(canvas, c, r, w * .12 * _thick, 30, 180, 180, _main.fraction,
            _main.color, w * .016);
        _labelAt(canvas, _label, cx, c.dy - r * .5, w * .045 * k);
        _seven(canvas, _main.text, cx, c.dy - r * .22, w * .1 * k, _main.color,
            'center', r * 1.1);
      case 'terminal':
        _frame(canvas, box, _label, w * .05 * k);
        _reading(canvas, _main, cx, box.top + box.height * .56, w * .19 * k,
            'center', weight: 500, family: 'monospace', max: w * .84, hang: true);
        _meter(canvas, box.left + w * .06, box.right - w * .06,
            box.top + box.height * .84, w * .06 * _thick, _main.fraction, _main.color);
      default: // instrument
        final st = w * .045 * _thick;
        final r = math.min(w * .4, box.height * .82);
        final c = Offset(cx, box.top + box.height * .9);
        _stroke(canvas, c, r, 180, 180, st, _track);
        _stroke(canvas, c, r, 180, 180 * _main.fraction, st, _main.color);
        _ticks(canvas, c, r - st / 2 - w * .025, 180, 180, 20, 5, w * .018,
            w * .04, _main.fraction, _main.color);
        _marker(canvas, c, r, st, 180 + 180 * _main.fraction);
        _labelAt(canvas, _label, cx, c.dy - r * .5, w * .045 * k);
        _reading(canvas, _main, cx, c.dy - r * .06, w * .15 * k, 'center',
            max: r * 1.3, hang: true);
    }
  }

  // -------------------------------------------------------------- flat kinds
  /// A single reading. The figure, its label and any frame or ruler hug the
  /// widest reading the range allows, set against the alignment, whatever
  /// box the layout gives it; the editor fits the box to the same width.
  void _value(Canvas canvas, Rect frame) {
    final h = frame.height, k = _scale;
    final align = style.alignment, labelled = _label.isNotEmpty;
    final w = math.min(frame.width, _valueWidth(h));
    final box = Rect.fromLTWH(
        align == 'center'
            ? frame.center.dx - w / 2
            : align == 'right'
                ? frame.right - w
                : frame.left,
        frame.top, w, h);
    final x = _alignX(box);
    // Centred, the figure sits on the centre and the unit hangs off it, as
    // on a ring, so a value under a ring lines up with its figure.
    final hang = align == 'center';
    switch (style.look) {
      case 'minimal':
        _reading(canvas, _main, x, h * (labelled ? .66 : .78), h * (labelled ? .62 : .78) * k,
            align, weight: 500, max: w, hang: hang);
        if (labelled) _labelAt(canvas, _label, x, h * .95, h * .2 * k, align: align);
      case 'matrix':
        if (labelled) _labelAt(canvas, _label, x, h * .2, h * .18 * k, align: align);
        _matrix(canvas, _main, x, h * (labelled ? .64 : .5),
            h * (labelled ? .085 : .11) * k, align, w);
      case 'segment':
        if (labelled) _labelAt(canvas, _label, x, h * .2, h * .18 * k, align: align);
        _seven(canvas, _main.text, x, h * (labelled ? .63 : .5),
            h * (labelled ? .54 : .7) * k, _main.color, align, w);
      case 'terminal':
        _frame(canvas, box, _label, h * .17 * k);
        final inset = w * .05;
        _reading(canvas, _main,
            align == 'center' ? box.center.dx : align == 'right' ? box.right - inset : box.left + inset,
            h * .78, h * .52 * k, align,
            weight: 500, family: 'monospace', max: w - inset * 2, hang: hang);
      case 'analog':
        if (labelled) _labelAt(canvas, _label, x, h * .2, h * .17 * k, align: align);
        _reading(canvas, _main, x, h * .66, h * .44 * k, align,
            weight: 400, max: w, hang: hang);
        _ruler(canvas, box, h * .84, _main.fraction, h);
      default: // instrument
        if (labelled) _labelAt(canvas, _label, x, h * .22, h * .17 * k, align: align);
        _reading(canvas, _main, x, h * (labelled ? .95 : .82),
            h * (labelled ? .66 : .82) * k, align, max: w, hang: hang);
    }
  }

  /// How wide a value widget's content is at height [h]: the widest of its
  /// range's two ends and its label, at the sizes [_value] draws them.
  /// MediaWidgetPreview.ValueContentWidth in the editor is the same sum.
  double _valueWidth(double h) {
    final k = _scale, labelled = _label.isNotEmpty;
    _Reading end(double v) {
      final (n, u) = split(format(text(spec['metric']), v));
      return _Reading(n, u, 0, _ink);
    }
    final ends = [end(number(spec['maximum'], 100)), end(number(spec['minimum']))];
    double widest(double Function(_Reading) f) => ends.map(f).reduce(math.max);
    // A centred reading hangs its unit off a centred figure, so it needs the
    // unit's room on both sides.
    double reading(_Reading r, double size, int weight, [String? family]) =>
        _tp(r.number, size, _ink, weight: weight, family: family).width +
        (r.unit.isEmpty
                ? 0
                : size * .04 + _tp(r.unit, size * .36, _muted, family: family).width) *
            (style.alignment == 'center' ? 2 : 1);
    double label(double size, [String? family]) =>
        labelled ? _tp(_label, size, _muted, weight: 500, family: family).width : 0;
    final content = switch (style.look) {
      'minimal' => math.max(
          widest((r) => reading(r, h * (labelled ? .62 : .78) * k, 500)), label(h * .2 * k)),
      'matrix' => math.max(
          widest((r) => _matrixWidth(r, h * (labelled ? .085 : .11) * k)), label(h * .18 * k)),
      'segment' => math.max(
          widest((r) => _sevenWidth(r.text, h * (labelled ? .54 : .7) * k)), label(h * .18 * k)),
      'terminal' => math.max(
          widest((r) => reading(r, h * .52 * k, 500, 'monospace')) / .9,
          labelled ? label(h * .17 * k, 'monospace') + h * .17 * k * 3.7 : 0),
      'analog' => math.max(widest((r) => reading(r, h * .44 * k, 400)), label(h * .17 * k)),
      _ => math.max(
          widest((r) => reading(r, h * (labelled ? .66 : .82) * k, 300)), label(h * .17 * k)),
    };
    return content + h * .06;
  }

  double _matrixWidth(_Reading reading, double pitch) {
    final chars = reading.text.replaceAll(' ', '');
    var count = 0;
    while (count < chars.length && _glyphs.containsKey(chars[count])) {
      count++;
    }
    var width = -pitch;
    for (final ch in chars.substring(0, count).split('')) {
      width += (_glyphs[ch]!.split(' ').first.length + 1) * pitch;
    }
    final rest = chars.substring(count);
    return rest.isEmpty ? width : width + pitch + _tp(rest, pitch * 3, _muted, weight: 500).width;
  }

  /// The look's own range meter across [r]: what a bar widget draws, and
  /// what fills the far side of a value widget.
  void _strip(Canvas canvas, Rect r, double f, Color color) {
    switch (style.look) {
      case 'minimal':
        final t = math.max(2.0, r.height * .26), y = r.center.dy;
        _line(canvas, Offset(r.left + t / 2, y), Offset(r.right - t / 2, y), t, _track);
        if (f > 0) {
          _line(canvas, Offset(r.left + t / 2, y),
              Offset(r.left + t / 2 + (r.width - t) * f, y), t, color);
        }
      case 'matrix':
        final p = r.height / 2;
        final n = math.max(4, (r.width / p).floor());
        final pitch = r.width / n;
        for (var row = 0; row < 2; row++) {
          for (var i = 0; i < n; i++) {
            canvas.drawCircle(Offset(r.left + i * pitch + pitch / 2, r.top + p * (row + .5)),
                math.min(pitch, p) * .36,
                Paint()..color = (i + .5) / n <= f ? color : _track);
          }
        }
      case 'segment':
        final n = math.max(6, (r.width / 8).round());
        for (var i = 0; i < n; i++) {
          final x = r.left + 1.5 + (r.width - 3) * i / (n - 1);
          _line(canvas, Offset(x, r.top), Offset(x, r.bottom), 3,
              i / (n - 1) <= f ? color : _track);
        }
      case 'terminal':
        _meter(canvas, r.left, r.right, r.bottom, r.height, f, color);
      case 'analog':
        const n = 40;
        for (var i = 0; i <= n; i++) {
          final x = r.left + (r.width - 2) * i / n + 1, major = i % 10 == 0;
          _line(canvas, Offset(x, r.top), Offset(x, r.top + r.height * (major ? .45 : .22)),
              1, _ink.withAlpha(major ? 178 : 77), cap: StrokeCap.butt);
        }
        canvas.drawRect(Rect.fromLTWH(r.left, r.bottom - 3, r.width, 3), Paint()..color = _track);
        canvas.drawRect(Rect.fromLTWH(r.left, r.bottom - 3, r.width * f, 3),
            Paint()..color = color);
        _pointer(canvas, Offset(r.left + r.width * f, r.bottom - 5), r.height * .32, up: false);
      default: // instrument
        final gap = math.max(2.0, r.height * .14);
        final n = math.max(6, ((r.width + gap) / (r.height * .55 + gap)).round());
        final sw = (r.width - gap * (n - 1)) / n;
        for (var i = 0; i < n; i++) {
          canvas.drawRRect(
            RRect.fromRectAndRadius(Rect.fromLTWH(r.left + i * (sw + gap), r.top, sw, r.height),
                const Radius.circular(2)),
            Paint()..color = (i + .5) / n <= f ? color : _track,
          );
        }
    }
  }

  void _bar(Canvas canvas, Rect frame) {
    final w = frame.width, h = frame.height, k = _scale;
    final head = h * .3;
    if (style.look == 'terminal') {
      _frame(canvas, frame, _label, w * .05 * k);
      final value = _tp(_main.text, w * .07 * k, _ink, weight: 500, family: 'monospace');
      _put(canvas, value, frame.right - w * .05, h * .72, 'right');
      _meter(canvas, frame.left + w * .05, frame.right - w * .09 - value.width,
          h * .72, h * .26, _main.fraction, _main.color);
      return;
    }
    _labelAt(canvas, _label, frame.left, head, w * .05 * k, align: 'left');
    switch (style.look) {
      case 'matrix':
        _matrix(canvas, _main, frame.right, h * .19, h * .045 * k, 'right', w * .5,
            ghost: false);
      case 'segment':
        _seven(canvas, _main.text, frame.right, h * .19, h * .26 * k, _main.color,
            'right', w * .5);
      default:
        _reading(canvas, _main, frame.right, head, w * .075 * k, 'right',
            weight: style.look == 'minimal' ? 500 : style.look == 'analog' ? 400 : 300,
            max: w * .4);
    }
    final strip = switch (style.look) {
      'minimal' => Rect.fromLTRB(0, h * .6, w, h * .84),
      'matrix' => Rect.fromLTRB(0, h * .5, w, h * .94),
      'segment' => Rect.fromLTRB(0, h * .52, w, h * .94),
      'analog' => Rect.fromLTRB(0, h * .5, w, h * .8),
      _ => Rect.fromLTRB(0, h * .62, w, h * .86),
    };
    _strip(canvas, strip.translate(frame.left, frame.top), _main.fraction, _main.color);
  }

  void _chart(Canvas canvas, Rect frame) {
    final w = frame.width, h = frame.height, k = _scale;
    final points = history;
    double share(double v) => v.isFinite ? fraction(v) : double.nan;
    switch (style.look) {
      case 'minimal':
        _reading(canvas, _main, frame.left, h * .24, w * .1 * k, 'left',
            weight: 500, max: w * .6);
        _labelAt(canvas, _label, frame.right, h * .2, w * .05 * k, align: 'right');
        _curve(canvas, points, Rect.fromLTRB(0, h * .38, w, h * .95), share,
            _main.color, 2.5 * _thick, area: false, dot: true);
      case 'matrix':
        _labelAt(canvas, _label, frame.left, h * .14, w * .05 * k, align: 'left');
        _matrix(canvas, _main, frame.right, h * .11, w * .012 * k, 'right', w * .5,
            ghost: false);
        _dotColumns(canvas, points, Rect.fromLTRB(0, h * .3, w, h), share, 8);
      case 'segment':
        _labelAt(canvas, _label, frame.left, h * .14, w * .05 * k, align: 'left');
        _seven(canvas, _main.text, frame.right, h * .12, h * .2 * k, _main.color,
            'right', w * .5);
        if (points.isNotEmpty) {
          final top = h * .36, bottom = h - 2, n = points.length;
          for (var i = 0; i < n; i++) {
            final v = share(points[i]);
            if (!v.isFinite) continue;
            final x = n == 1 ? w / 2 : (w - 4) * i / (n - 1) + 2;
            _line(canvas, Offset(x, bottom), Offset(x, bottom - (bottom - top) * v),
                math.max(2.0, w * .024) * _thick,
                i == n - 1 ? _main.color : _main.color.withAlpha(153));
          }
        }
      case 'terminal':
        _frame(canvas, frame, _label, w * .05 * k);
        _reading(canvas, _main, frame.right - w * .06, h * .26, w * .07 * k,
            'right', weight: 500, family: 'monospace', max: w * .4);
        _braille(canvas, points, Rect.fromLTRB(w * .06, h * .34, w * .94, h * .92), share);
      case 'analog':
        _labelAt(canvas, _label, frame.left, h * .14, w * .05 * k, align: 'left');
        _reading(canvas, _main, frame.right, h * .2, w * .08 * k, 'right',
            weight: 400, max: w * .4);
        final plot = Rect.fromLTRB(0, h * .3, w, h);
        for (var i = 0; i <= 8; i++) {
          final x = plot.left + plot.width * i / 8;
          _line(canvas, Offset(x, plot.top), Offset(x, plot.bottom), 1,
              _ink.withAlpha(i.isEven ? 31 : 13));
        }
        for (var i = 0; i <= 4; i++) {
          final y = plot.top + plot.height * i / 4;
          _line(canvas, Offset(plot.left, y), Offset(plot.right, y), 1,
              _ink.withAlpha(i.isEven ? 31 : 13));
        }
        _curve(canvas, points, plot, share, _main.color, 1.6 * _thick, smooth: false);
      default: // instrument
        _labelAt(canvas, _label, frame.left, h * .14, w * .05 * k, align: 'left');
        _reading(canvas, _main, frame.right, h * .24, w * .1 * k, 'right',
            max: w * .5);
        final plot = Rect.fromLTRB(0, h * .36, w, h * .96);
        for (final f in const [.25, .5, .75]) {
          _dashed(canvas, plot.bottom - plot.height * f, w);
        }
        _curve(canvas, points, plot, share, _main.color, 2 * _thick, area: true, dot: true);
    }
  }

  void _textWidget(Canvas canvas, Size size) {
    final font = math.min(size.width, size.height) * style.fontSize;
    if (text(spec['text']).trim() == '---') {
      canvas.drawLine(
        Offset(0, size.height / 2),
        Offset(size.width, size.height / 2),
        Paint()
          ..style = PaintingStyle.stroke
          ..strokeWidth = math.max(1, font * .12)
          ..color = _ink,
      );
      return;
    }
    final mono = style.look == 'terminal' || style.look == 'segment' || style.look == 'matrix';
    final painter = _tp(text(spec['text']), font, _ink,
        weight: style.fontWeight, family: mono ? 'monospace' : null)
      ..textAlign = style.alignment == 'center'
          ? TextAlign.center
          : style.alignment == 'right'
              ? TextAlign.right
              : TextAlign.left
      ..layout(maxWidth: math.max(1, size.width));
    painter.paint(canvas, Offset(0, (size.height - painter.height) / 2));
  }

  // ---------------------------------------------------------------- pieces
  static double _rad(double degrees) => degrees * math.pi / 180;

  static Offset _at(Offset c, double r, double degrees) =>
      c + Offset(math.cos(_rad(degrees)), math.sin(_rad(degrees))) * r;

  void _stroke(Canvas canvas, Offset c, double r, double start, double sweep,
      double width, Color color, {bool cap = false}) {
    if (sweep <= 0 || r <= 0) return;
    canvas.drawArc(Rect.fromCircle(center: c, radius: r), _rad(start), _rad(sweep),
        false, Paint()
          ..style = PaintingStyle.stroke
          ..strokeWidth = math.max(1, width)
          ..strokeCap = cap ? StrokeCap.round : StrokeCap.butt
          ..color = color);
  }

  void _line(Canvas canvas, Offset a, Offset b, double width, Color color,
      {StrokeCap cap = StrokeCap.round}) {
    canvas.drawLine(a, b, Paint()
      ..strokeWidth = math.max(1, width)
      ..strokeCap = cap
      ..color = color);
  }

  void _ticks(Canvas canvas, Offset c, double r, double a0, double sweep,
      int count, int majorEvery, double minor, double major, double lit, Color color) {
    for (var i = 0; i <= count; i++) {
      final t = i / count, big = i % majorEvery == 0;
      final a = a0 + sweep * t;
      _line(canvas, _at(c, r - (big ? major : minor), a), _at(c, r, a),
          big ? 1.6 : 1,
          t <= lit ? color : Colors.white.withAlpha(big ? 77 : 33),
          cap: StrokeCap.butt);
    }
  }

  void _marker(Canvas canvas, Offset c, double r, double st, double angle) =>
      _line(canvas, _at(c, r - st / 2 - 2, angle), _at(c, r + st / 2 + 2, angle), 2,
          Colors.white, cap: StrokeCap.butt);

  static String _end(Object? v) {
    final n = number(v);
    return n == n.roundToDouble() ? n.toStringAsFixed(0) : n.toStringAsFixed(1);
  }

  /// The range's two ends, at [start] and [width] further right.
  void _scaleEnds(Canvas canvas, Offset start, double width, double size,
      {String family = 'monospace'}) {
    _put(canvas, _tp(_end(spec['minimum']), size, _muted, family: family),
        start.dx, start.dy, 'left');
    _put(canvas, _tp(_end(spec['maximum'] ?? 100), size, _muted, family: family),
        start.dx + width, start.dy, 'right');
  }

  void _segments(Canvas canvas, Offset c, double r, double thick, int n,
      double a0, double sweep, double lit, Color color, double gap) {
    final step = sweep / n;
    for (var i = 0; i < n; i++) {
      _stroke(canvas, c, r, a0 + i * step + gap / 2, step - gap, thick,
          (i + .5) / n <= lit ? color : _track);
    }
  }

  void _radialBars(Canvas canvas, Offset c, double r, double length, int n,
      double a0, double sweep, double lit, Color color, double width) {
    for (var i = 0; i < n; i++) {
      final t = i / (n - 1), a = a0 + sweep * t;
      _line(canvas, _at(c, r - length, a), _at(c, r, a), width,
          t <= lit ? color : Colors.white.withAlpha(18));
    }
  }

  void _dial(Canvas canvas, Offset c, double r, double a0, double sweep,
      int majors, int minorPer, double s) {
    _stroke(canvas, c, r, a0, sweep, 1.2, _ink.withAlpha(89));
    _stroke(canvas, c, r + s * .014, a0, sweep * _main.fraction, s * .02, _main.color);
    _stroke(canvas, c, r + s * .014, a0 + sweep * .8, sweep * .2, s * .02,
        const Color(0x99e5484d));
    final total = (majors - 1) * minorPer;
    final min = number(spec['minimum']), max = number(spec['maximum'], 100);
    for (var i = 0; i <= total; i++) {
      final big = i % minorPer == 0, a = a0 + sweep * i / total;
      _line(canvas, _at(c, r - s * (big ? .07 : .035), a), _at(c, r, a),
          big ? 1.6 : 1, _ink.withAlpha(big ? 217 : 102), cap: StrokeCap.butt);
      if (big) {
        final v = min + (max - min) * i / total;
        final label = v == v.roundToDouble() ? v.toStringAsFixed(0) : v.toStringAsFixed(1);
        final p = _tp(label, s * .05, _ink.withAlpha(191));
        final at = _at(c, r - s * .13, a);
        p.paint(canvas, at - Offset(p.width / 2, p.height / 2));
      }
    }
  }

  void _needle(Canvas canvas, Offset c, double f, double a0, double sweep,
      Color color, double width, double length, double tail) {
    final a = a0 + sweep * f;
    canvas.drawPath(
      Path()
        ..moveTo(_at(c, width, a + 90).dx, _at(c, width, a + 90).dy)
        ..lineTo(_at(c, length, a).dx, _at(c, length, a).dy)
        ..lineTo(_at(c, width, a - 90).dx, _at(c, width, a - 90).dy)
        ..lineTo(_at(c, tail, a + 180).dx, _at(c, tail, a + 180).dy)
        ..close(),
      Paint()..color = color,
    );
  }

  void _hub(Canvas canvas, Offset c, double s) {
    canvas.drawCircle(c, s * .04, Paint()..color = const Color(0xff1a1a1c));
    canvas.drawCircle(c, s * .04, Paint()
      ..style = PaintingStyle.stroke
      ..strokeWidth = 1.2
      ..color = _ink.withAlpha(128));
  }

  void _pointer(Canvas canvas, Offset tip, double size, {bool up = true}) {
    final d = up ? size : -size;
    canvas.drawPath(
        Path()
          ..moveTo(tip.dx, tip.dy)
          ..lineTo(tip.dx - size * .6, tip.dy + d)
          ..lineTo(tip.dx + size * .6, tip.dy + d)
          ..close(),
        Paint()..color = _main.color);
  }

  void _ruler(Canvas canvas, Rect frame, double y, double f, double h) {
    final w = frame.width;
    for (var i = 0; i <= 20; i++) {
      final x = frame.left + w * .02 + w * .96 * i / 20, big = i % 5 == 0;
      _line(canvas, Offset(x, y - h * (big ? .12 : .06)), Offset(x, y), 1,
          _ink.withAlpha(big ? 178 : 89), cap: StrokeCap.butt);
    }
    _pointer(canvas, Offset(frame.left + w * .02 + w * .96 * f, y + 2), h * .12);
  }

  void _legend(Canvas canvas, Offset c, double s) {
    String name(bool outer) => outer
        ? (style.outerLabel.isEmpty ? text(spec['title']) : style.outerLabel)
        : text(spec['secondaryTitle']);
    if (spec['showLegend'] != true) return;
    final size = s * .05 * _scale;
    for (var i = 0; i < 2; i++) {
      final reading = i == 0 ? _main : _inner;
      final dot = _tp('● ', size, reading.color, weight: 500);
      final body = _tp('${name(i == 0)} ${reading.text}', size, _ink, weight: 500);
      final y = c.dy + s * (i == 0 ? .36 : .43);
      final left = c.dx - (dot.width + body.width) / 2;
      _put(canvas, dot, left, y, 'left');
      _put(canvas, body, left + dot.width, y, 'left');
    }
  }

  String _shortName(bool outer) => (outer
          ? (style.outerLabel.isEmpty ? text(spec['title']) : style.outerLabel)
          : text(spec['secondaryTitle']))
      .toLowerCase();

  void _frame(Canvas canvas, Rect box, String title, double size) {
    final paint = Paint()
      ..style = PaintingStyle.stroke
      ..strokeWidth = 1
      ..color = _ink.withAlpha(89);
    final r = box.deflate(.5);
    final gap0 = r.left + size * .8;
    final label = title.isEmpty ? null : _tp(title, size, _main.color, weight: 500, family: 'monospace');
    final gap1 = label == null ? gap0 : gap0 + label.width + size * .9;
    canvas.drawPath(
      Path()
        ..moveTo(gap1, r.top)
        ..lineTo(r.right - 4, r.top)
        ..quadraticBezierTo(r.right, r.top, r.right, r.top + 4)
        ..lineTo(r.right, r.bottom - 4)
        ..quadraticBezierTo(r.right, r.bottom, r.right - 4, r.bottom)
        ..lineTo(r.left + 4, r.bottom)
        ..quadraticBezierTo(r.left, r.bottom, r.left, r.bottom - 4)
        ..lineTo(r.left, r.top + 4)
        ..quadraticBezierTo(r.left, r.top, r.left + 4, r.top)
        ..lineTo(gap0, r.top),
      paint,
    );
    if (label != null) {
      label.paint(canvas, Offset(gap0 + size * .45, r.top - label.height / 2));
    }
  }

  void _monoLabel(Canvas canvas, String value, double x, double baseline, double size) =>
      _put(canvas, _tp(value, size, _muted, family: 'monospace'), x, baseline, 'left');

  /// A block meter filling [left]..[right]: square-ish cells, as many as
  /// fit at the given height, lit up to the reading.
  void _meter(Canvas canvas, double left, double right, double baseline,
      double height, double f, Color color) {
    final gap = math.max(1.0, height * .18);
    final n = math.max(4, ((right - left + gap) / (height * .45 + gap)).floor());
    final cell = (right - left - gap * (n - 1)) / n;
    final lit = (n * f).round();
    for (var i = 0; i < n; i++) {
      canvas.drawRect(Rect.fromLTWH(left + i * (cell + gap), baseline - height, cell, height),
          Paint()..color = i < lit ? color : _ink.withAlpha(36));
    }
  }

  void _dashed(Canvas canvas, double y, double w) {
    // The editor's grid is 15/255 white, which an OLED's near-black swallows;
    // the phone lifts it so the dots read as they do on the PC.
    final paint = Paint()
      ..strokeWidth = 1
      ..color = Colors.white.withAlpha(40);
    for (var x = 0.0; x < w; x += 6) {
      canvas.drawLine(Offset(x, y), Offset(math.min(w, x + 2), y), paint);
    }
  }

  void _curve(Canvas canvas, List<double> points, Rect plot,
      double Function(double) share, Color color, double width,
      {bool area = false, bool dot = false, bool smooth = true}) {
    if (points.length < 2) return;
    final pts = <Offset?>[
      for (var i = 0; i < points.length; i++)
        share(points[i]).isFinite
            ? Offset(plot.left + plot.width * i / (points.length - 1),
                plot.bottom - plot.height * share(points[i]))
            : null,
    ];
    final path = Path();
    Offset? previous, first;
    for (final p in pts) {
      if (p == null) {
        previous = null;
        continue;
      }
      if (previous == null) {
        path.moveTo(p.dx, p.dy);
        first ??= p;
      } else if (smooth) {
        final dx = (p.dx - previous.dx) / 3;
        path.cubicTo(previous.dx + dx, previous.dy, p.dx - dx, p.dy, p.dx, p.dy);
      } else {
        path.lineTo(p.dx, p.dy);
      }
      previous = p;
    }
    if (area && first != null && previous != null) {
      final fill = Path.from(path)
        ..lineTo(previous.dx, plot.bottom)
        ..lineTo(first.dx, plot.bottom)
        ..close();
      canvas.drawPath(
          fill,
          Paint()
            ..shader = ui.Gradient.linear(plot.topCenter, plot.bottomCenter,
                [color.withAlpha(82), color.withAlpha(0)]));
    }
    canvas.drawPath(path, Paint()
      ..style = PaintingStyle.stroke
      ..strokeWidth = width
      ..strokeCap = StrokeCap.round
      ..strokeJoin = StrokeJoin.round
      ..color = color);
    final last = pts.last;
    if (dot && last != null) {
      canvas.drawCircle(last, width * 3.5, Paint()..color = color.withAlpha(64));
      canvas.drawCircle(last, width * 1.75, Paint()..color = color);
    }
  }

  void _dotColumns(Canvas canvas, List<double> points, Rect plot,
      double Function(double) share, int rows) {
    if (points.isEmpty) return;
    final shown = points.length > 24 ? points.sublist(points.length - 24) : points;
    final p = plot.width / shown.length, rowH = plot.height / rows;
    for (var i = 0; i < shown.length; i++) {
      final v = share(shown[i]);
      final lit = v.isFinite ? (v * rows).round() : 0;
      for (var r = 0; r < rows; r++) {
        canvas.drawCircle(
          Offset(plot.left + i * p + p / 2, plot.bottom - (r + .5) * rowH),
          math.min(p, rowH) * math.min(.5, .32 * _thick),
          Paint()
            ..color = r < lit
                ? (i == shown.length - 1 ? _main.color : _main.color.withAlpha(191))
                : Colors.white.withAlpha(13),
        );
      }
    }
  }

  void _braille(Canvas canvas, List<double> points, Rect plot,
      double Function(double) share) {
    if (points.isEmpty) return;
    const rows = 12;
    final cols = points.length * 2;
    for (var i = 0; i < cols; i++) {
      final v = share(points[math.min(points.length - 1, i ~/ 2)]);
      if (!v.isFinite) continue;
      final lit = (v * rows).round();
      for (var r = 0; r < lit; r++) {
        final edge = r >= lit - 2;
        if (!edge && (i + r).isOdd) continue;
        canvas.drawCircle(
          Offset(plot.left + plot.width * i / math.max(1, cols - 1),
              plot.bottom - plot.height * (r + .5) / rows),
          plot.height / rows * math.min(.5, (edge ? .28 : .24) * _thick),
          Paint()..color = edge ? _main.color : _main.color.withAlpha(77),
        );
      }
    }
  }

  // -------------------------------------------------------------- lettering
  /// A font file the panel received, rather than one of the built-in faces.
  bool get _fileFont =>
      !const ['system', 'sans', 'mono', 'serif'].contains(style.fontFamily);

  String get _family => switch (style.fontFamily) {
        'mono' => 'monospace',
        'serif' => 'serif',
        _ => 'Roboto',
      };

  TextPainter _tp(String value, double size, Color color,
      {int weight = 400, String? family}) {
    return TextPainter(
      text: TextSpan(
        text: value,
        style: TextStyle(
          color: color,
          fontSize: math.max(1, size),
          // A chosen font file wins over a look's own monospace, as in the
          // editor; a variable one is set to the weight on its axis.
          fontFamily: _fileFont ? style.fontFamily : family ?? _family,
          fontWeight: FontWeight.values[(weight ~/ 100).clamp(1, 9) - 1],
          fontVariations: _fileFont
              ? [ui.FontVariation('wght', weight.clamp(100, 900).toDouble())]
              : null,
          fontFeatures: const [ui.FontFeature.tabularFigures()],
        ),
      ),
      textDirection: ui.TextDirection.ltr,
    )..layout();
  }

  /// Paints a laid-out run with its baseline on [baseline].
  void _put(Canvas canvas, TextPainter p, double x, double baseline, String align) {
    final left = align == 'center'
        ? x - p.width / 2
        : align == 'right'
            ? x - p.width
            : x;
    p.paint(canvas,
        Offset(left, baseline - p.computeDistanceToActualBaseline(TextBaseline.alphabetic)));
  }

  void _labelAt(Canvas canvas, String value, double x, double baseline, double size,
      {String align = 'center'}) {
    if (value.isEmpty) return;
    _put(canvas, _tp(value, size, _muted, weight: 500), x, baseline, align);
  }

  /// A number with its unit set small and raised beside it, shrunk to fit
  /// [max] rather than clipped.
  /// [hang] centres the number itself and hangs the unit off it, as a gauge
  /// does, so its figure sits in the middle of the ring. [middle] takes
  /// [baseline] as where the figure's middle goes instead, so it stays there
  /// at any font size.
  void _reading(Canvas canvas, _Reading reading, double x, double baseline,
      double size, String align,
      {int weight = 300,
      String? family,
      double max = double.infinity,
      bool hang = false,
      bool middle = false}) {
    TextPainter number(double s) => _tp(reading.number, s, _ink, weight: weight, family: family);
    TextPainter? unit(double s) => reading.unit.isEmpty
        ? null
        : _tp(reading.unit, s * .36, _muted, family: family);
    double width(double s) =>
        number(s).width +
        (reading.unit.isEmpty ? 0 : s * .04 + unit(s)!.width) * (hang ? 2 : 1);
    var s = size;
    final w = width(s);
    if (w > max) s *= max / w;
    final n = number(s), u = unit(s);
    final total = hang ? n.width : n.width + (u == null ? 0 : s * .04 + u.width);
    // Placements are made for the default font size. At any other size, or
    // shrunk to fit, the figure keeps its middle where it was meant to be
    // instead of growing up off its baseline.
    baseline += _figureHeight / 2 * (middle ? s : s - size / _scale);
    final left = align == 'center' ? x - total / 2 : align == 'right' ? x - total : x;
    _put(canvas, n, left, baseline, 'left');
    if (u != null) _put(canvas, u, left + n.width + s * .04, baseline - s * .42, 'left');
  }

  static const _glyphs = {
    '0': '01110 10001 10011 10101 11001 10001 01110',
    '1': '00100 01100 00100 00100 00100 00100 01110',
    '2': '01110 10001 00001 00010 00100 01000 11111',
    '3': '11111 00010 00100 00010 00001 10001 01110',
    '4': '00010 00110 01010 10010 11111 00010 00010',
    '5': '11111 10000 11110 00001 00001 10001 01110',
    '6': '00110 01000 10000 11110 10001 10001 01110',
    '7': '11111 00001 00010 00100 01000 01000 01000',
    '8': '01110 10001 10001 01110 10001 10001 01110',
    '9': '01110 10001 10001 01111 00001 00010 01100',
    '%': '11000 11001 00010 00100 01000 10011 00011',
    '°': '0110 1001 1001 0110 0000 0000 0000',
    'C': '01110 10001 10000 10000 10000 10001 01110',
    '.': '0 0 0 0 0 0 1',
    '-': '000 000 000 111 000 000 000',
    '—': '00000 00000 00000 11111 00000 00000 00000',
  };

  /// Dot-matrix digits, with the unlit dots faintly showing like an LED
  /// panel. Units the matrix has no glyphs for follow in small type.
  void _matrix(Canvas canvas, _Reading reading, double x, double centerY,
      double pitch, String align, double max, {bool ghost = true}) {
    var lit = '';
    for (final ch in reading.text.replaceAll(' ', '').split('')) {
      if (!_glyphs.containsKey(ch)) break;
      lit += ch;
    }
    final rest = reading.text.replaceAll(' ', '').substring(lit.length);
    double widthAt(double p) {
      var w = 0.0;
      for (final ch in lit.split('')) {
        w += (_glyphs[ch]!.split(' ').first.length + 1) * p;
      }
      return w - p;
    }
    var p = pitch;
    final tail = rest.isEmpty ? null : _tp(rest, p * 3, _muted, weight: 500);
    var total = widthAt(p) + (tail == null ? 0 : p + tail.width);
    if (total > max) {
      p *= max / total;
      total = max;
    }
    var left = align == 'center' ? x - total / 2 : align == 'right' ? x - total : x;
    final top = centerY - p * 3.5;
    final on = Paint()..color = _ink;
    final off = Paint()..color = Colors.white.withAlpha(13);
    for (final ch in lit.split('')) {
      final rows = _glyphs[ch]!.split(' ');
      for (var ry = 0; ry < rows.length; ry++) {
        for (var rx = 0; rx < rows[ry].length; rx++) {
          final isOn = rows[ry][rx] == '1';
          if (!isOn && !ghost) continue;
          canvas.drawCircle(Offset(left + rx * p + p / 2, top + ry * p + p / 2),
              p * .38, isOn ? on : off);
        }
      }
      left += (rows.first.length + 1) * p;
    }
    if (rest.isNotEmpty) {
      _put(canvas, _tp(rest, p * 3, _muted, weight: 500), left, top + p * 7, 'left');
    }
  }

  static double _sevenWidth(String value, double size) => value
      .replaceAll(' ', '')
      .split('')
      .fold(0.0, (w, ch) => w + (_segmentsOf.containsKey(ch) ? size * .82 : ch == '.' ? size * .2 : size * .48));

  static const _segmentsOf = {
    '0': 'abcdef', '1': 'bc', '2': 'abged', '3': 'abgcd', '4': 'fgbc',
    '5': 'afgcd', '6': 'afgedc', '7': 'abc', '8': 'abcdefg', '9': 'abcdfg',
    '-': 'g', '—': 'g',
  };

  /// Seven-segment digits, leaning slightly like a VFD, unlit segments faint.
  void _seven(Canvas canvas, String value, double x, double centerY, double h,
      Color color, String align, double max) {
    final chars = value.replaceAll(' ', '').split('');
    var size = h;
    if (_sevenWidth(value, size) > max) size *= max / _sevenWidth(value, size);
    final total = _sevenWidth(value, size);
    var left = align == 'center' ? x - total / 2 : align == 'right' ? x - total : x;
    final top = centerY - size / 2;
    final w = size * .52, t = size * .11, k = .1;
    final ends = {
      'a': (t * .7, 0.0, w - t * .7, 0.0),
      'b': (w, t * .7, w, size / 2 - t * .7),
      'c': (w, size / 2 + t * .7, w, size - t * .7),
      'd': (t * .7, size, w - t * .7, size),
      'e': (0.0, size / 2 + t * .7, 0.0, size - t * .7),
      'f': (0.0, t * .7, 0.0, size / 2 - t * .7),
      'g': (t * .7, size / 2, w - t * .7, size / 2),
    };
    final ghost = color.withAlpha(20);
    for (final ch in chars) {
      final on = _segmentsOf[ch];
      if (on != null) {
        for (final entry in ends.entries) {
          final (x0, y0, x1, y1) = entry.value;
          _line(
              canvas,
              Offset(left + x0 + (size - y0) * k, top + y0),
              Offset(left + x1 + (size - y1) * k, top + y1),
              t,
              on.contains(entry.key) ? color : ghost);
        }
        left += size * .82;
      } else if (ch == '.') {
        canvas.drawCircle(Offset(left + size * .08, top + size - t / 2), t * .6,
            Paint()..color = color);
        left += size * .2;
      } else {
        _put(canvas, _tp(ch, size * .42, color, weight: 500), left + size * .08,
            top + size * .42, 'left');
        left += size * .48;
      }
    }
  }

  @override
  bool shouldRepaint(covariant MediaWidgetPainter oldDelegate) {
    // The reading on screen moves over: the old painter's if its glow is
    // done, else the one it was still showing. The framework may ask twice,
    // so a painter already handed over hands over nothing more.
    if (oldDelegate != this) {
      oldDelegate._retired = true;
      final showing =
          oldDelegate._glow != null ? oldDelegate : oldDelegate._before;
      if (showing != null && showing != _before) {
        _before?._glow?.dispose();
        if (showing == oldDelegate) oldDelegate._before?._glow?.dispose();
        _before = showing;
        oldDelegate._before = null;
      }
    }
    return true;
  }
}

Uint8List _glowJob((Uint8List, int, int, double) job) =>
    glowAlpha(job.$1, job.$2, job.$3, job.$4);

/// Glow grid cells across the panel's short edge.
const glowCells = 400.0;

/// How far past a widget its glow can reach, as a share of the short edge.
const glowReach = .2;

/// Glow blur sigmas as shares of the short edge.
const glowTight = .00667, glowWide = .02667;

/// A media widget's glow coverage, one byte a cell, from the drawing's
/// coverage on the glow grid; [strength] is the widget's glow, 0 to 1.
///
/// The editor computes it with the same steps (MediaGlow.Alpha in
/// windows/src/Secondo.App/MediaGlow.cs), so a panel glows the same on both:
/// the phone's blur filter and WPF's shadow effect never quite agreed. A
/// tight glow on the strokes, then a wide one cast by the drawing wearing it,
/// then a wide one cast by all of that, stacked under the drawing. A change
/// here needs the same change there, and the shared check in both suites.
Uint8List glowAlpha(Uint8List mask, int width, int height, double strength,
    {double tight = glowTight * glowCells, double wide = glowWide * glowCells}) {
  final drawing = Float64List(mask.length);
  for (var i = 0; i < mask.length; i++) {
    drawing[i] = mask[i] / 255.0;
  }
  Float64List scale(Float64List values) {
    final result = Float64List(values.length);
    for (var i = 0; i < values.length; i++) {
      result[i] = strength * values[i];
    }
    return result;
  }

  // Source-over of coverages: top laid on bottom.
  Float64List over(Float64List top, Float64List bottom) {
    final result = Float64List(top.length);
    for (var i = 0; i < top.length; i++) {
      result[i] = top[i] + bottom[i] * (1 - top[i]);
    }
    return result;
  }

  // The mean over 2r + 1 cells along one row or column, as a running sum.
  void box(Float64List source, Float64List result, int start, int step,
      int count, int r) {
    var sum = 0.0;
    for (var i = 0; i <= math.min(r, count - 1); i++) {
      sum += source[start + i * step];
    }
    for (var x = 0; x < count; x++) {
      result[start + x * step] = sum / (2 * r + 1);
      if (x + r + 1 < count) sum += source[start + (x + r + 1) * step];
      if (x - r >= 0) sum -= source[start + (x - r) * step];
    }
  }

  // A Gaussian of sigma made of three box blurs, across then down each time,
  // nothing past the edges. Running sums keep the cost the same however wide
  // the glow, which a phone needs.
  Float64List blur(Float64List source, double sigma) {
    final ideal = math.sqrt(12 * sigma * sigma / 3 + 1);
    var lower = ideal.floor();
    if (lower % 2 == 0) lower--;
    final split =
        (12 * sigma * sigma - 3 * lower * lower - 12 * lower - 9) / (-4 * lower - 4);
    final smaller = (split + 0.5).floor();
    var current = source;
    for (var pass = 0; pass < 3; pass++) {
      final r = (pass < smaller ? lower : lower + 2) ~/ 2;
      final across = Float64List(source.length);
      for (var y = 0; y < height; y++) {
        box(current, across, y * width, 1, width, r);
      }
      final down = Float64List(source.length);
      for (var x = 0; x < width; x++) {
        box(across, down, x, width, height, r);
      }
      current = down;
    }
    return current;
  }

  final tightGlow = scale(blur(drawing, tight));
  final worn = over(drawing, tightGlow);
  final wideGlow = scale(blur(worn, wide));
  final outerGlow = scale(blur(over(worn, wideGlow), wide));
  final glow = over(tightGlow, over(wideGlow, outerGlow));
  final result = Uint8List(glow.length);
  for (var i = 0; i < glow.length; i++) {
    result[i] = (glow[i].clamp(0.0, 1.0) * 255).round();
  }
  return result;
}
