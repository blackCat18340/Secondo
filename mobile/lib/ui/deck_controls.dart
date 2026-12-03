part of 'deck.dart';

/// Faders use the same proportions and drag direction as the native receiver.
class DeckLevelControl extends StatefulWidget {
  const DeckLevelControl({
    super.key,
    required this.cell,
    required this.level,
    required this.enabled,
    required this.accent,
    required this.vertical,
    required this.onChanged,
    required this.onEnd,
    this.dial = false,
    this.temperature = false,
    this.minimum = 2700,
    this.maximum = 6500,
    this.title = '',
    this.icon = '',
  });
  final double cell, level, minimum, maximum;
  final bool enabled, vertical, dial, temperature;
  final Color accent;
  final String title, icon;
  final ValueChanged<double> onChanged, onEnd;
  @override
  State<DeckLevelControl> createState() => _DeckLevelControlState();
}

/// Where a knob's centre sits in its key, shared by the drawing and the drag.
Offset knobCentre(Size size, bool named) {
  final u = math.min(size.width, size.height);
  final top = (size.height - u) / 2;
  return Offset(size.width / 2, top + u * (named ? .41 : .46));
}

class _DeckLevelControlState extends State<DeckLevelControl> {
  double? dragging;
  Offset start = Offset.zero;
  double initial = 0;
  double turnedFrom = 0;
  @override
  Widget build(BuildContext context) => LayoutBuilder(
    builder: (context, box) {
      final value = dragging ?? widget.level;
      final centre = knobCentre(box.biggest, widget.title.isNotEmpty);
      double angle(Offset at) => math.atan2(at.dy - centre.dy, at.dx - centre.dx);
      void update(Offset at) {
        final double next;
        if (widget.dial) {
          // A knob turns: the angle swept round its centre moves it, the
          // drawn 270 degrees being the whole range, clockwise up.
          final now = angle(at), previous = turnedFrom;
          turnedFrom = now;
          // Close to the centre the angle swings under a finger that barely moves.
          if ((at - centre).distance < box.biggest.shortestSide * .08) return;
          var swept = now - previous;
          if (swept > math.pi) swept -= 2 * math.pi;
          if (swept < -math.pi) swept += 2 * math.pi;
          next = ((dragging ?? initial) + swept / (1.5 * math.pi)).clamp(0.0, 1.0);
        } else {
          final delta = widget.vertical ? start.dy - at.dy : at.dx - start.dx;
          final extent = widget.vertical ? box.maxHeight : box.maxWidth;
          next = (initial + delta / math.max(60, extent)).clamp(0.0, 1.0);
        }
        setState(() => dragging = next);
        widget.onChanged(next);
      }

      void finish() {
        if (dragging case final double level) widget.onEnd(level);
        setState(() => dragging = null);
      }

      return Semantics(
        slider: true,
        enabled: widget.enabled,
        label: widget.title,
        value: value < 0 ? 'Unknown' : '${(value * 100).round()}%',
        increasedValue: '${((value + .01).clamp(0, 1) * 100).round()}%',
        decreasedValue: '${((value - .01).clamp(0, 1) * 100).round()}%',
        onIncrease: widget.enabled
            ? () => widget.onEnd((value + .01).clamp(0, 1))
            : null,
        onDecrease: widget.enabled
            ? () => widget.onEnd((value - .01).clamp(0, 1))
            : null,
        child: GestureDetector(
          behavior: HitTestBehavior.opaque,
          onPanStart: widget.enabled
              ? (d) {
                  start = d.localPosition;
                  turnedFrom = angle(d.localPosition);
                  initial = value.clamp(0, 1);
                  dragging = initial;
                }
              : null,
          onPanUpdate: widget.enabled ? (d) => update(d.localPosition) : null,
          onPanEnd: widget.enabled ? (_) => finish() : null,
          onPanCancel: widget.enabled ? finish : null,
          child: CustomPaint(
            painter: DeckLevelPainter(
              cell: widget.cell,
              level: value,
              accent: widget.accent,
              vertical: widget.vertical,
              dial: widget.dial,
              temperature: widget.temperature,
              minimum: widget.minimum,
              maximum: widget.maximum,
              title: widget.title,
              icon: widget.icon,
            ),
            child: const SizedBox.expand(),
          ),
        ),
      );
    },
  );
}

class DeckLevelPainter extends CustomPainter {
  DeckLevelPainter({
    required this.cell,
    required this.level,
    required this.accent,
    required this.vertical,
    required this.dial,
    required this.temperature,
    required this.minimum,
    required this.maximum,
    required this.title,
    this.icon = '',
  });
  final double cell, level, minimum, maximum;
  final Color accent;
  final bool vertical, dial, temperature;
  final String title, icon;
  @override
  void paint(Canvas canvas, Size size) {
    final bounds = Offset.zero & size;
    final lift = title.isEmpty ? 0.0 : cell * .1;
    final paint = Paint()..isAntiAlias = true;
    if (dial) {
      _knob(canvas, size);
      return;
    } else if (temperature) {
      // The whole LCD is the colour range; a line marks where it is set.
      canvas.drawRect(
        bounds,
        paint
          ..shader = LinearGradient(
            begin: vertical ? Alignment.bottomCenter : Alignment.centerLeft,
            end: vertical ? Alignment.topCenter : Alignment.centerRight,
            colors: List.generate(
              9,
              (i) => deckTemperature(minimum + (maximum - minimum) * i / 8),
            ),
          ).createShader(bounds),
      );
      paint.shader = null;
      if (level >= 0) {
        _fillEdge(canvas, bounds, level.clamp(0.0, 1.0), const Color(0xff111111));
        _deckText(
          canvas,
          '${(minimum + (maximum - minimum) * level.clamp(0.0, 1.0)).round()}K',
          // Above the title when there is one, not on top of it.
          Offset(
            bounds.center.dx,
            bounds.bottom - cell * (title.isEmpty ? .14 : .3),
          ),
          cell * .13,
          const Color(0xff5a3a12),
          maxWidth: bounds.width,
        );
      }
    } else {
      // The LCD fills from the bottom (or the left) to the level, the way a
      // Stream Deck+ strip shows one: the reading on top, the mark below.
      if (level >= 0) {
        final f = level.clamp(0.0, 1.0);
        final fill = vertical
            ? Rect.fromLTRB(0, bounds.bottom - bounds.height * f, bounds.right, bounds.bottom)
            : Rect.fromLTRB(0, 0, bounds.width * f, bounds.bottom);
        canvas.drawRect(
          fill,
          paint
            ..shader = LinearGradient(
              begin: vertical ? Alignment.topCenter : Alignment.centerRight,
              end: vertical ? Alignment.bottomCenter : Alignment.centerLeft,
              colors: [accent.withAlpha(205), accent.withAlpha(102)],
            ).createShader(fill),
        );
        paint.shader = null;
        _fillEdge(canvas, bounds, f, Colors.white);
      }
      _deckText(
        canvas,
        level < 0 ? '—' : '${(level * 100).round()}',
        vertical
            ? Offset(bounds.center.dx, cell * .14)
            : Offset(bounds.right - cell * .22, bounds.center.dy - lift),
        cell * .15,
        Colors.white,
        shadows: DeckStyle.titleShadow,
      );
      if (DeckIconPainter.forName(icon) case final Path shape) {
        final mark = cell * .24;
        final at = vertical
            ? Offset(bounds.center.dx, bounds.bottom - lift * 2 - cell * .2)
            : Offset(cell * .26, bounds.center.dy - lift);
        canvas.save();
        canvas.translate(at.dx - mark / 2, at.dy - mark / 2);
        DeckIconPainter(shape, Colors.white).paint(canvas, Size.square(mark));
        canvas.restore();
      }
    }
    if (title.isNotEmpty) {
      _deckText(
        canvas,
        title,
        Offset(bounds.center.dx, bounds.bottom - cell * .1),
        cell * .12,
        Colors.white,
        maxWidth: bounds.width - cell * .08,
        weight: FontWeight.w600,
        shadows: DeckStyle.titleShadow,
      );
    }
  }

  /// A knob drawn straight on the panel: a ring of 21 LEDs lit up to the
  /// value, the knob with a white pointer at it, the reading clear below the
  /// knob and the name at the foot. Everything is a fraction of the square
  /// it sits in, so a 2x2 knob is the 1x1 one grown.
  void _knob(Canvas canvas, Size size) {
    final u = math.min(size.width, size.height);
    final top = (size.height - u) / 2;
    // Nearly as much of its square as a key's cap, a little less when a
    // name has to fit under it.
    final named = title.isNotEmpty;
    final c = knobCentre(size, named);
    final body = u * (named ? .27 : .29), ring = u * (named ? .37 : .40);
    final known = level >= 0, f = level.clamp(0.0, 1.0);
    const n = 21;
    for (var i = 0; i < n; i++) {
      final a = (135 + 270 * i / (n - 1)) * math.pi / 180;
      canvas.drawCircle(
        c + Offset(math.cos(a), math.sin(a)) * ring,
        u * .028,
        Paint()
          ..color = known && i / (n - 1) <= f
              ? accent
              : const Color(0xff2e2e33),
      );
    }
    canvas.drawCircle(
      c + Offset(0, body * .12),
      body * 1.04,
      Paint()..color = const Color(0x99000000),
    );
    canvas.drawCircle(
      c,
      body,
      Paint()
        ..shader = const RadialGradient(
          center: Alignment(-.2, -.36),
          radius: .75,
          stops: [0, .55, 1],
          colors: [Color(0xff5a5a61), Color(0xff2c2c31), Color(0xff161619)],
        ).createShader(Rect.fromCircle(center: c, radius: body)),
    );
    canvas.drawCircle(
      c,
      body - .5,
      Paint()
        ..style = PaintingStyle.stroke
        ..strokeWidth = 1
        ..color = const Color(0x1affffff),
    );
    if (known) {
      final a = (135 + 270 * f) * math.pi / 180;
      final along = Offset(math.cos(a), math.sin(a));
      canvas.drawLine(
        c + along * body * .3,
        c + along * body * .8,
        Paint()
          ..color = Colors.white
          ..strokeWidth = math.max(2.0, u * .036)
          ..strokeCap = StrokeCap.round,
      );
    }
    // The reading: the number, its % small off its right edge.
    final figure = u * .15;
    TextPainter piece(String value, double fontSize, Color color) =>
        TextPainter(
          text: TextSpan(
            text: value,
            style: TextStyle(
              color: color,
              fontSize: fontSize,
              fontFamily: 'monospace',
              height: 1,
              shadows: DeckStyle.titleShadow,
            ),
          ),
          textDirection: TextDirection.ltr,
        )..layout();
    final digits = piece(
      known ? '${(f * 100).round()}' : '—',
      figure,
      Colors.white,
    );
    final unit = known ? piece('%', figure * .45, const Color(0xbfffffff)) : null;
    final x = c.dx - (digits.width + (unit?.width ?? 0)) / 2;
    final y = c.dy + body + u * .02;
    digits.paint(canvas, Offset(x, y));
    unit?.paint(canvas, Offset(x + digits.width, y + digits.height - unit.height));
    if (title.isNotEmpty) {
      _deckText(
        canvas,
        title,
        Offset(size.width / 2, top + u * .91),
        u * .125,
        Colors.white,
        maxWidth: size.width,
        weight: FontWeight.w600,
        shadows: DeckStyle.titleShadow,
      );
    }
  }

  /// The line along the edge of a fill: across a vertical strip, down a
  /// horizontal one.
  void _fillEdge(Canvas canvas, Rect bounds, double f, Color color) {
    final pen = Paint()..color = color;
    if (vertical) {
      final y = bounds.bottom - bounds.height * f;
      canvas.drawRect(Rect.fromLTRB(0, y - 1, bounds.right, y + 1), pen);
    } else {
      final x = bounds.width * f;
      canvas.drawRect(Rect.fromLTRB(x - 1, 0, x + 1, bounds.bottom), pen);
    }
  }

  @override
  bool shouldRepaint(covariant DeckLevelPainter old) => true;
}

void _deckText(
  Canvas canvas,
  String value,
  Offset center,
  double size,
  Color color, {
  double? maxWidth,
  FontWeight? weight,
  List<Shadow>? shadows,
}) {
  final text = TextPainter(
    text: TextSpan(
      text: value,
      style: TextStyle(
        fontSize: size,
        color: color,
        fontFamily: 'Roboto',
        fontWeight: weight,
        shadows: shadows,
      ),
    ),
    maxLines: 1,
    ellipsis: '…',
    textDirection: TextDirection.ltr,
  )..layout(maxWidth: maxWidth ?? double.infinity);
  text.paint(canvas, center - Offset(text.width / 2, text.height / 2));
}

class DeckPlaybackFace extends StatelessWidget {
  const DeckPlaybackFace({
    super.key,
    required this.cell,
    required this.unit,
    required this.artwork,
    required this.title,
    required this.subtitle,
    required this.wide,
    required this.progress,
    required this.enabled,
    required this.color,
    required this.onChanged,
    required this.onEnd,
    this.cover = false,
  });
  final double cell, unit, progress;
  final Widget artwork;
  final String title, subtitle;
  final bool wide, enabled, cover;
  final Color color;
  final ValueChanged<double> onChanged, onEnd;

  /// With a cover the art is the LCD, edge to edge, and the song sits over
  /// its darkened foot; with only a glyph the old side-by-side layout stays.
  @override
  Widget build(BuildContext context) => cover ? _bleed() : _beside();

  Widget _bleed() => Stack(
    children: [
      Positioned.fill(
        child: FittedBox(
          fit: BoxFit.cover,
          clipBehavior: Clip.hardEdge,
          child: SizedBox.square(dimension: 256, child: artwork),
        ),
      ),
      const Positioned.fill(
        child: DecoratedBox(
          decoration: BoxDecoration(
            gradient: LinearGradient(
              begin: Alignment.topCenter,
              end: Alignment.bottomCenter,
              stops: [.3, 1],
              colors: [Color(0x00000000), Color(0xd9000000)],
            ),
          ),
        ),
      ),
      Positioned(
        left: cell * .14,
        right: cell * .14,
        bottom: cell * .04,
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          mainAxisSize: MainAxisSize.min,
          children: [
            DeckMarquee(
              title,
              style: TextStyle(
                color: Colors.white,
                fontSize: cell * .18,
                fontWeight: FontWeight.w600,
                shadows: DeckStyle.titleShadow,
              ),
              centered: false,
            ),
            if (subtitle.isNotEmpty)
              DeckMarquee(
                subtitle,
                style: TextStyle(
                  color: const Color(0xbfffffff),
                  fontSize: cell * .145,
                  shadows: DeckStyle.titleShadow,
                ),
                centered: false,
              ),
            SizedBox(
              height: cell * .2,
              child: DeckSeekBar(
                cell: cell,
                value: progress,
                enabled: enabled,
                color: color,
                onChanged: onChanged,
                onEnd: onEnd,
              ),
            ),
          ],
        ),
      ),
    ],
  );

  Widget _beside() => Padding(
    padding: EdgeInsets.all(cell * .1),
    child: Column(
      children: [
        Expanded(
          child: LayoutBuilder(
            builder: (context, box) {
              final cover = math.min(
                cell * .85,
                math.min(box.maxHeight * (wide ? .9 : .6), box.maxWidth * .65),
              );
              final image = ClipRRect(
                borderRadius: BorderRadius.circular(cell * .07),
                child: SizedBox.square(dimension: cover, child: artwork),
              );
              final labels = Column(
                mainAxisAlignment: MainAxisAlignment.center,
                crossAxisAlignment: wide
                    ? CrossAxisAlignment.start
                    : CrossAxisAlignment.center,
                children: [
                  DeckMarquee(
                    title,
                    style: TextStyle(
                      color: DeckStyle.ink,
                      fontSize: cell * .215,
                    ),
                    centered: !wide,
                  ),
                  if (subtitle.isNotEmpty)
                    Padding(
                      padding: EdgeInsets.only(top: cell * .035),
                      child: DeckMarquee(
                        subtitle,
                        style: TextStyle(
                          color: DeckStyle.muted,
                          fontSize: cell * .164,
                        ),
                        centered: !wide,
                      ),
                    ),
                ],
              );
              return wide
                  ? Row(
                      children: [
                        image,
                        SizedBox(width: cell * .1),
                        Expanded(child: labels),
                      ],
                    )
                  : Column(
                      mainAxisAlignment: MainAxisAlignment.center,
                      children: [
                        image,
                        SizedBox(height: cell * .06),
                        Flexible(child: labels),
                      ],
                    );
            },
          ),
        ),
        SizedBox(
          height: cell * .22,
          child: DeckSeekBar(
            cell: cell,
            value: progress,
            enabled: enabled,
            color: color,
            onChanged: onChanged,
            onEnd: onEnd,
          ),
        ),
      ],
    ),
  );
}

class DeckSeekBar extends StatelessWidget {
  const DeckSeekBar({
    super.key,
    required this.cell,
    required this.value,
    required this.enabled,
    required this.color,
    required this.onChanged,
    required this.onEnd,
  });
  final double cell, value;
  final bool enabled;
  final Color color;
  final ValueChanged<double> onChanged, onEnd;
  @override
  Widget build(BuildContext context) => LayoutBuilder(
    builder: (context, box) {
      double at(Offset p) => (p.dx / box.maxWidth).clamp(0, 1);
      return Semantics(
        slider: true,
        label: 'Playback position',
        value: '${(value * 100).round()}%',
        increasedValue: '${((value + .01).clamp(0, 1) * 100).round()}%',
        decreasedValue: '${((value - .01).clamp(0, 1) * 100).round()}%',
        onIncrease: enabled ? () => onEnd((value + .01).clamp(0, 1)) : null,
        onDecrease: enabled ? () => onEnd((value - .01).clamp(0, 1)) : null,
        child: GestureDetector(
          behavior: HitTestBehavior.opaque,
          onTapDown: enabled ? (d) => onEnd(at(d.localPosition)) : null,
          onHorizontalDragStart: enabled
              ? (d) => onChanged(at(d.localPosition))
              : null,
          onHorizontalDragUpdate: enabled
              ? (d) => onChanged(at(d.localPosition))
              : null,
          onHorizontalDragEnd: enabled ? (_) => onEnd(value) : null,
          child: CustomPaint(
            painter: _DeckSeekPainter(cell, value, color),
            child: const SizedBox.expand(),
          ),
        ),
      );
    },
  );
}

class _DeckSeekPainter extends CustomPainter {
  _DeckSeekPainter(this.cell, this.value, this.color);
  final double cell, value;
  final Color color;
  @override
  void paint(Canvas canvas, Size size) {
    final thickness = math.max(1.0, cell * .035), y = size.height / 2;
    final pen = Paint()
      ..strokeWidth = thickness
      ..strokeCap = StrokeCap.round
      ..color = const Color(0x3bffffff);
    canvas.drawLine(Offset(0, y), Offset(size.width, y), pen);
    final x = value.clamp(0, 1) * size.width;
    if (x > 0) canvas.drawLine(Offset(0, y), Offset(x, y), pen..color = color);
    canvas.drawCircle(Offset(x, y), cell * .04, Paint()..color = DeckStyle.ink);
  }

  @override
  bool shouldRepaint(covariant _DeckSeekPainter old) =>
      old.cell != cell || old.value != value || old.color != color;
}

/// Long key labels remain readable without expanding the fixed key geometry.
class DeckMarquee extends StatefulWidget {
  const DeckMarquee(
    this.text, {
    super.key,
    required this.style,
    this.centered = true,
  });
  final String text;
  final TextStyle style;
  final bool centered;
  @override
  State<DeckMarquee> createState() => _DeckMarqueeState();
}

class _DeckMarqueeState extends State<DeckMarquee>
    with SingleTickerProviderStateMixin {
  late final AnimationController motion = AnimationController(vsync: this);
  double overflow = 0;
  @override
  void dispose() {
    motion.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => LayoutBuilder(
    builder: (context, box) {
      final style = DefaultTextStyle.of(context).style.merge(widget.style);
      final measure = TextPainter(
        text: TextSpan(text: widget.text, style: style),
        textDirection: TextDirection.ltr,
        textScaler: MediaQuery.textScalerOf(context),
        maxLines: 1,
      )..layout();
      final next = math.max(0.0, measure.width - box.maxWidth);
      if (next != overflow) {
        overflow = next;
        motion.stop();
        motion.value = 0;
      }
      if (next > 0 && !MediaQuery.disableAnimationsOf(context)) {
        if (!motion.isAnimating) {
          motion.duration = Duration(
            milliseconds: (2000 + next / 24 * 1000).round(),
          );
          motion.repeat(reverse: true);
        }
      } else {
        motion.stop();
        if (motion.value != 0) motion.value = 0;
      }
      if (next == 0) {
        return Text(
          widget.text,
          maxLines: 1,
          style: style,
          textAlign: widget.centered ? TextAlign.center : TextAlign.left,
        );
      }
      return ClipRect(
        child: SizedBox(
          height: measure.height,
          child: AnimatedBuilder(
            animation: motion,
            builder: (context, _) => Stack(
              clipBehavior: Clip.none,
              children: [
                Positioned(
                  left:
                      -next * const Interval(.15, .85).transform(motion.value),
                  top: 0,
                  width: measure.width,
                  child: Text(widget.text, maxLines: 1, style: style),
                ),
              ],
            ),
          ),
        ),
      );
    },
  );
}
