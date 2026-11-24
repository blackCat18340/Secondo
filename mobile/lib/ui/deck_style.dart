part of 'deck.dart';

/// The same proportions as the desktop deck's VirtualDeckStyle.
abstract final class DeckStyle {
  static const gap = .225, padding = .25, corner = .19, border = .025;
  static const panelCorner = .20;
  static const navigationTarget = 48.0, navigationBaseline = 12.0;
  static const navIcon = Color(0xffa8b5bc), navPressed = Color(0xfff2f5f7);
  static const navDot = Color(0xff5f6b73);
  static const background = Color(0xff050607), ink = Color(0xfff2f5f7);
  static const muted = Color(0xff97a4aa);

  // A key is a physical cap with an LCD set into it, the way a Stream Deck
  // key is; the art is drawn on the LCD, and state shows as what the LCD
  // shows, never as a glow around the cap.
  // The LCD is darker than the cap it sits in, so it reads as glass set
  // into the key rather than a shade of the same surface.
  static const cap = Color(0xff1b1b1f), capTop = Color(0xff303036);
  static const lcd = Color(0xff1d1d22), lcdEdge = Color(0xff09090b);
  static const lcdEmpty = Color(0xff050506), lcdOff = Color(0xff0a0a0b);
  static const glyphOff = Color(0xff5c5c63);
  static const switchOn = Color(0xff42f59e), ledOff = Color(0xff3a3a40);
  static const titleShadow = [
    Shadow(color: Color(0xf2000000), offset: Offset(0, 1), blurRadius: 2),
  ];
  static double lcdInset(double cell) => math.max(4.0, cell * .055);
  static double lcdCorner(double cell) =>
      math.max(2.0, cell * corner - lcdInset(cell) * .8);
}

/// A key title: one size for the key it is on, white over a shadow so it
/// reads on any art. The editor stops a title at what fits at this size.
TextStyle deckTitleStyle(double unit) => TextStyle(
  color: Colors.white,
  fontSize: unit * .12,
  fontWeight: FontWeight.w600,
  shadows: DeckStyle.titleShadow,
);

class DeckGeometry {
  DeckGeometry(Size size, this.columns, this.rows, bool navigation) {
    final rowUnits = rows + DeckStyle.gap * (rows - 1) + DeckStyle.padding * 2;
    final width = math.max(
      1.0,
      (size.width - 36) /
          (columns + DeckStyle.gap * (columns - 1) + DeckStyle.padding * 2),
    );
    var height = math.max(
      1.0,
      (size.height - 8 - (navigation ? 24 : 0)) / rowUnits,
    );
    if (navigation) {
      height = math.max(
        1.0,
        math.min(
          height,
          (size.height - 4 - 48) / (rowUnits - DeckStyle.padding),
        ),
      );
    }
    cell = math.min(width, height);
    gap = cell * DeckStyle.gap;
    final gridWidth = columns * cell + (columns - 1) * gap;
    final gridHeight = rows * cell + (rows - 1) * gap;
    final footer = navigation
        ? math.max(24.0, 48 - 4 - cell * DeckStyle.padding)
        : 0.0;
    origin = Offset(
      math.max(18.0, (size.width - gridWidth) / 2),
      math.max(4.0, (size.height - footer - gridHeight) / 2),
    );
    panel = Rect.fromLTWH(
      origin.dx - cell * DeckStyle.padding,
      origin.dy - cell * DeckStyle.padding,
      gridWidth + cell * DeckStyle.padding * 2,
      gridHeight + cell * DeckStyle.padding * 2,
    );
  }
  final int columns, rows;
  late final double cell, gap;
  late final Offset origin;
  late final Rect panel;
  Rect key(Map<String, dynamic> value) => Rect.fromLTWH(
    origin.dx + integer(value['column']) * (cell + gap),
    origin.dy + integer(value['row']) * (cell + gap),
    integer(value['columnSpan'], 1) * cell +
        (integer(value['columnSpan'], 1) - 1) * gap,
    integer(value['rowSpan'], 1) * cell +
        (integer(value['rowSpan'], 1) - 1) * gap,
  );
}

List<Map<String, dynamic>> deckVisibleKeys(
  List<Map<String, dynamic>> pages,
  int page,
) {
  final placed = objects(pages[page]['buttons']);
  Rect cells(Map<String, dynamic> k) => Rect.fromLTWH(
    number(k['column']),
    number(k['row']),
    number(k['columnSpan'], 1),
    number(k['rowSpan'], 1),
  );
  for (var i = 0; i < pages.length; i++) {
    if (i == page) continue;
    for (final candidate in objects(pages[i]['buttons'])) {
      if (candidate['pinned'] == true &&
          !placed.any((key) => cells(key).overlaps(cells(candidate)))) {
        placed.add(candidate);
      }
    }
  }
  return placed;
}

class DeckAppearance {
  DeckAppearance(
    Map<String, dynamic> key,
    Map<String, dynamic> state, {
    bool pressed = false,
  }) {
    enabled = state['enabled'] != false;
    final pending =
        state['pendingLocal'] == true || state['quality'] == 'pending';
    final quality = text(state['quality'], 'confirmed');
    final known =
        enabled && state.isNotEmpty && state['stateKnown'] != false && !pending;
    active = state['active'] == true;
    if (key['litWhenActive'] == true && !known && quality != 'stale') {
      active = false;
    }
    switched =
        key['toggle'] == true &&
        (known || key['litWhenActive'] == true && quality == 'stale') &&
        (active || key['litWhenActive'] != true);
    accent = deckColor(
      state['color'],
      deckColor(
        active ? key['activeColor'] : key['color'],
        deckColor(key['color']),
      ),
    );
    final colored = controlIsColor(key) || key['colorMode'] == 'temperature';
    if (key['colorMode'] == 'temperature') {
      accent = deckTemperature(
        number(key['minimum'], 2700) +
            number(state['level'], .5).clamp(0, 1) *
                (number(key['maximum'], 6500) - number(key['minimum'], 2700)),
      );
    }
    // What the LCD shows: dark glass lit from above, a switched-on key lit in
    // its own colour, a switched-off key's mark greyed out. An empty slot is
    // an LCD with nothing on it.
    empty = key.isEmpty;
    ink = switched && !active ? DeckStyle.glyphOff : accent;
    if (empty) {
      center = edge = DeckStyle.lcdEmpty;
    } else if (!enabled) {
      center = edge = DeckStyle.lcdOff;
    } else if (pressed) {
      center = const Color(0xff303036);
      edge = const Color(0xff141417);
    } else if (switched && active && !colored) {
      center = Color.lerp(DeckStyle.lcd, accent, .28)!;
      edge = Color.lerp(DeckStyle.lcdEdge, accent, .10)!;
    } else {
      center = DeckStyle.lcd;
      edge = DeckStyle.lcdEdge;
    }
    // The status LED set into the cap: green while a switch is on, the
    // light's own colour on a colour key, dark when off. Other keys have none.
    shown = colored || switched;
    led = !enabled
        ? null
        : colored
        ? accent
        : active
        ? DeckStyle.switchOn
        : null;
  }
  late final bool shown;

  /// The LED's light; null is a dark LED.
  late Color? led;
  late final bool enabled, switched, empty;
  late bool active;
  late Color accent, ink, center, edge;
}

Color deckTemperature(double kelvin) {
  final t = kelvin.clamp(1000, 40000) / 100;
  int channel(double n) => n.round().clamp(0, 255);
  return Color.fromARGB(
    255,
    channel(t <= 66 ? 255 : 329.698727446 * math.pow(t - 60, -.1332047592)),
    channel(
      t <= 66
          ? 99.4708025861 * math.log(t) - 161.1195681661
          : 288.1221695283 * math.pow(t - 60, -.0755148492),
    ),
    channel(
      t >= 66
          ? 255
          : t <= 19
          ? 0
          : 138.5177312231 * math.log(t - 10) - 305.0447927307,
    ),
  );
}

/// The glass over a key's LCD, drawn above its art in the LCD's own
/// coordinates: the recess shading the top inside edge, a black rim, a
/// diagonal sheen and, in the pixel look, a faint pixel grid. Windows'
/// VirtualDeckLcdGlass draws the same.
void paintDeckGlass(Canvas canvas, Size size, double cell, bool pixels) {
  final area = Offset.zero & size;
  if (pixels) {
    final grid = Paint()..color = const Color(0x30000000);
    for (var x = 0.0; x < size.width; x += 3) {
      canvas.drawRect(Rect.fromLTWH(x, 0, 1, size.height), grid);
    }
    for (var y = 0.0; y < size.height; y += 3) {
      canvas.drawRect(Rect.fromLTWH(0, y, size.width, 1), grid);
    }
  }
  final recess = math.min(size.height, math.max(2.0, cell * .05));
  canvas.drawRect(
    Rect.fromLTWH(0, 0, size.width, recess),
    Paint()
      ..shader = const LinearGradient(
        begin: Alignment.topCenter,
        end: Alignment.bottomCenter,
        colors: [Color(0xc0000000), Color(0x00000000)],
      ).createShader(Rect.fromLTWH(0, 0, size.width, recess)),
  );
  canvas.drawRect(
    area,
    Paint()
      ..shader = const LinearGradient(
        begin: Alignment.topLeft,
        end: Alignment.bottomRight,
        stops: [0, .38, .39],
        colors: [Color(0x17ffffff), Color(0x08ffffff), Color(0x00ffffff)],
      ).createShader(area),
  );
  canvas.drawRRect(
    RRect.fromRectAndRadius(
      area.deflate(.5),
      Radius.circular(DeckStyle.lcdCorner(cell)),
    ),
    Paint()
      ..style = PaintingStyle.stroke
      ..strokeWidth = 1
      ..color = const Color(0xf2000000),
  );
}

/// The glass laid over a key's art: the foreground of its LCD.
class DeckGlassPainter extends CustomPainter {
  DeckGlassPainter(this.cell, this.pixels);
  final double cell;
  final bool pixels;
  @override
  void paint(Canvas canvas, Size size) =>
      paintDeckGlass(canvas, size, cell, pixels);
  @override
  bool shouldRepaint(covariant DeckGlassPainter oldDelegate) =>
      oldDelegate.cell != cell || oldDelegate.pixels != pixels;
}

class DeckFacePainter extends CustomPainter {
  DeckFacePainter(
    this.appearance,
    this.cell, {
    this.focused = false,
    this.glass = false,
    this.pixels = false,
  });
  final DeckAppearance appearance;
  final double cell;
  final bool focused;

  /// Paint the LCD's glass here too: for a slot with no art to lay it over.
  final bool glass;
  final bool pixels;
  /// The cap -- dropped a little onto the panel, lighter along its top edge
  /// -- and the LCD inset into it, which the key's art is clipped to.
  @override
  void paint(Canvas canvas, Size size) {
    final rect = Offset.zero & size,
        cap = RRect.fromRectAndRadius(
          rect,
          Radius.circular(cell * DeckStyle.corner),
        );
    final paint = Paint()..isAntiAlias = true;
    canvas.drawRRect(
      cap.shift(Offset(0, math.max(1.0, cell * .022))),
      paint..color = const Color(0x99000000),
    );
    canvas.drawRRect(
      cap,
      paint
        ..shader = const LinearGradient(
          begin: Alignment.topCenter,
          end: Alignment.bottomCenter,
          colors: [DeckStyle.capTop, DeckStyle.cap],
        ).createShader(rect),
    );
    canvas.drawRRect(
      cap.deflate(.5),
      paint
        ..style = PaintingStyle.stroke
        ..strokeWidth = 1
        ..shader = const LinearGradient(
          begin: Alignment.topCenter,
          end: Alignment(0, -.2),
          colors: [Color(0x1fffffff), Color(0x00ffffff)],
        ).createShader(rect),
    );
    final lcd = RRect.fromRectAndRadius(
      rect.deflate(DeckStyle.lcdInset(cell)),
      Radius.circular(DeckStyle.lcdCorner(cell)),
    );
    canvas.drawRRect(
      lcd,
      paint
        ..style = PaintingStyle.fill
        ..shader = RadialGradient(
          center: const Alignment(0, -.4),
          radius: .95,
          colors: [appearance.center, appearance.edge],
        ).createShader(lcd.outerRect),
    );
    // The cap's lip catching light just below the glass.
    canvas.drawLine(
      Offset(lcd.left + lcd.tlRadiusX, lcd.bottom + .5),
      Offset(lcd.right - lcd.trRadiusX, lcd.bottom + .5),
      Paint()
        ..color = const Color(0x14ffffff)
        ..strokeWidth = 1,
    );
    if (appearance.shown) {
      // The status LED in the cap's lower band, its light spilling onto the
      // cap and the panel. Windows' KeyTemplate draws the same.
      final height = math.max(2.0, cell * .035);
      final led = RRect.fromRectAndRadius(
        Rect.fromCenter(
          center: Offset(size.width / 2, size.height - DeckStyle.lcdInset(cell) / 2),
          width: cell * .26,
          height: height,
        ),
        Radius.circular(height / 2),
      );
      final light = appearance.led;
      if (light != null) {
        canvas.drawRRect(
          led.inflate(height),
          Paint()
            ..color = light
            ..maskFilter = MaskFilter.blur(BlurStyle.normal, cell * .06),
        );
        canvas.drawRRect(
          led.inflate(height * .3),
          Paint()
            ..color = light
            ..maskFilter = MaskFilter.blur(BlurStyle.normal, cell * .02),
        );
      }
      canvas.drawRRect(led, Paint()..color = light ?? DeckStyle.ledOff);
    }
    if (glass) {
      canvas.save();
      canvas.translate(lcd.left, lcd.top);
      paintDeckGlass(canvas, lcd.outerRect.size, cell, pixels);
      canvas.restore();
    }
    if (focused) {
      canvas.drawRRect(
        cap.inflate(2),
        Paint()
          ..style = PaintingStyle.stroke
          ..strokeWidth = 2
          ..color = Colors.white,
      );
    }
  }

  @override
  bool shouldRepaint(covariant DeckFacePainter old) => true;
}

/// The panel the keys sit on: the frame colour at the layout's opacity, with
/// the same hairline the Android receiver draws.
class DeckPanelPainter extends CustomPainter {
  DeckPanelPainter(this.geometry, this.frame, this.opacity);
  final DeckGeometry geometry;
  final Color frame;
  final double opacity;
  @override
  void paint(Canvas canvas, Size size) {
    canvas.drawRect(Offset.zero & size, Paint()..color = DeckStyle.background);
    final radius = Radius.circular(geometry.cell * DeckStyle.panelCorner);
    final round = RRect.fromRectAndRadius(geometry.panel, radius);
    canvas.drawRRect(round, Paint()..color = frame.withValues(alpha: opacity));
    canvas.drawRRect(
      round,
      Paint()
        ..style = PaintingStyle.stroke
        ..strokeWidth = math.max(1.0, geometry.cell * .006)
        ..color = const Color(0x40000000),
    );
  }

  @override
  bool shouldRepaint(covariant DeckPanelPainter old) =>
      old.frame != frame ||
      old.opacity != opacity ||
      old.geometry.cell != geometry.cell ||
      old.geometry.panel != geometry.panel;
}

/// Home, previous, the page dots and next, drawn on one baseline with no
/// visible containers, the way the Android receiver draws them. Stock icon
/// buttons in a bar above the deck read as a different product.
class DeckNavigation extends StatefulWidget {
  const DeckNavigation({
    super.key,
    required this.pages,
    required this.page,
    required this.receiver,
    required this.onHome,
    required this.onPrevious,
    required this.onNext,
  });
  final int pages, page;
  final ReceiverController receiver;
  final VoidCallback onHome, onPrevious, onNext;
  @override
  State<DeckNavigation> createState() => _DeckNavigationState();
}

class _DeckNavigationState extends State<DeckNavigation> {
  int pressed = -1;
  @override
  Widget build(BuildContext context) {
    final dots = math.min(9, widget.pages);
    final indicators = math.max(24.0, (dots - 1) * 12.0 + 6);
    Widget target(
      int index,
      String icon,
      double height,
      double lift,
      VoidCallback tap,
      String label,
    ) => Semantics(
      button: true,
      label: label,
      child: GestureDetector(
        behavior: HitTestBehavior.opaque,
        onTapDown: (_) => setState(() => pressed = index),
        onTapCancel: () => setState(() => pressed = -1),
        onTap: () {
          setState(() => pressed = -1);
          tap();
        },
        // A touch pill on the baseline, the way a Stream Deck Neo's page
        // buttons sit under its keys; the target around it stays 48.
        child: SizedBox(
          width: DeckStyle.navigationTarget,
          height: DeckStyle.navigationTarget,
          child: Align(
            alignment: Alignment.bottomCenter,
            child: Padding(
              padding: const EdgeInsets.only(
                bottom: DeckStyle.navigationBaseline - 11,
              ),
              child: Container(
                width: 44,
                height: 22,
                decoration: BoxDecoration(
                  color: pressed == index
                      ? const Color(0xff2a2a2e)
                      : DeckStyle.cap,
                  borderRadius: BorderRadius.circular(11),
                  border: const Border(
                    top: BorderSide(color: Color(0x14ffffff)),
                  ),
                ),
                alignment: Alignment.center,
                child: SizedBox.square(
                  dimension: height * .8,
                  child: FutureBuilder(
                    future: DeckArtwork.icons,
                    builder: (context, snapshot) {
                      final shape = DeckIconPainter.forName(icon);
                      return shape == null
                          ? const SizedBox.shrink()
                          : CustomPaint(
                              painter: DeckIconPainter(
                                shape,
                                pressed == index
                                    ? DeckStyle.navPressed
                                    : DeckStyle.navIcon,
                              ),
                            );
                    },
                  ),
                ),
              ),
            ),
          ),
        ),
      ),
    );
    return Row(
      mainAxisAlignment: MainAxisAlignment.center,
      children: [
        target(
          0,
          'home',
          15,
          7,
          widget.onHome,
          widget.receiver.tr('Home', '首頁'),
        ),
        const SizedBox(width: 8),
        target(
          1,
          'caret-left',
          11,
          5,
          widget.onPrevious,
          widget.receiver.tr('Previous page', '上一頁'),
        ),
        const SizedBox(width: 8),
        SizedBox(
          width: indicators,
          height: DeckStyle.navigationTarget,
          child: CustomPaint(
            painter: DeckDotsPainter(dots, widget.page, widget.pages),
          ),
        ),
        const SizedBox(width: 8),
        target(
          2,
          'caret-right',
          11,
          5,
          widget.onNext,
          widget.receiver.tr('Next page', '下一頁'),
        ),
      ],
    );
  }
}

/// At most nine dots, windowed around the page you are on.
class DeckDotsPainter extends CustomPainter {
  DeckDotsPainter(this.dots, this.page, this.pages);
  final int dots, page, pages;
  @override
  void paint(Canvas canvas, Size size) {
    final start = math.min(math.max(0, page - dots ~/ 2), pages - dots);
    final baseline = size.height - DeckStyle.navigationBaseline;
    final x = size.width / 2 - (dots - 1) * 12 / 2;
    for (var index = 0; index < dots; index++) {
      final current = index + start == page;
      canvas.drawCircle(
        Offset(x + index * 12, baseline),
        3,
        Paint()..color = current ? Colors.white : const Color(0xff3a3a3f),
      );
    }
  }

  @override
  bool shouldRepaint(covariant DeckDotsPainter old) =>
      old.page != page || old.dots != dots;
}
