import 'dart:convert';
import 'dart:math' as math;

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_svg/flutter_svg.dart';
import 'package:path_parsing/path_parsing.dart';

import '../receiver/controller.dart';
import '../receiver/models.dart';
import 'color_picker.dart';

// deck_style.dart declares itself part of this file but nothing declared it,
// so the whole ported geometry and key face sat unused while this file grew
// its own look.
part 'deck_style.dart';
part 'deck_controls.dart';
part 'deck_glyph.dart';

Color deckColor(Object? value, [Color fallback = const Color(0xfff0f3f5)]) {
  final s = text(value);
  return RegExp(r'^#(?:[a-fA-F0-9]{6}|[a-fA-F0-9]{8})$').hasMatch(s)
      ? Color(
          (s.length == 7 ? 0xff000000 : 0) |
              int.parse(s.substring(1), radix: 16),
        )
      : fallback;
}

bool controlIsColor(Map<String, dynamic> key) =>
    ['color', 'colorPicker'].contains(key['control']);

class DeckView extends StatefulWidget {
  const DeckView({super.key, required this.receiver});
  final ReceiverController receiver;
  @override
  State<DeckView> createState() => _DeckViewState();
}

class _DeckViewState extends State<DeckView> {
  int profile = 0, page = 0;
  final history = <int>[];
  Map<String, dynamic> get layout => widget.receiver.content!.layout;
  List<Map<String, dynamic>> get profiles => objects(layout['profiles']).isEmpty
      ? [
          {'id': 'default', 'name': 'Default', 'pages': layout['pages']},
        ]
      : objects(layout['profiles']);
  List<Map<String, dynamic>> get pages => objects(profiles[profile]['pages']);
  @override
  void initState() {
    super.initState();
    profile = math.max(
      0,
      profiles.indexWhere((p) => p['id'] == layout['defaultProfileId']),
    );
    WidgetsBinding.instance.addPostFrameCallback((_) => report());
  }

  void report() {
    if (pages.isNotEmpty && layout['reportVisibility'] == true) {
      widget.receiver.session?.event({
        'buttonId': pages[page]['id'],
        'event': 'view',
        'active': false,
      });
    }
  }

  void navigate(int to, {bool nested = false}) {
    if (pages.isEmpty) return;
    setState(() {
      if (nested) {
        history.add(page);
      } else {
        history.clear();
      }
      page = (to + pages.length) % pages.length;
    });
    report();
  }

  void activateKey(Map<String, dynamic> key, String gesture) {
    final action = text(key['action']).toLowerCase();
    if (action == 'page') {
      final to = pages.indexWhere(
        (p) => p['id'] == key['value'] || p['name'] == key['value'],
      );
      if (to >= 0) navigate(to, nested: true);
    } else if (action == 'home') {
      navigate(0);
    } else if (action == 'back') {
      if (history.isNotEmpty) {
        setState(() => page = history.removeLast());
        report();
      }
    } else {
      final state = widget.receiver.states[text(key['id'])] ?? {};
      final current = state['active'] == true;
      widget.receiver.session?.event({
        'buttonId': key['id'],
        'event': gesture,
        'active':
            key['toggle'] == true &&
                action != 'smarthome' &&
                action != 'spotify'
            ? !current
            : current,
      });
    }
  }

  @override
  Widget build(BuildContext context) {
    final r = widget.receiver;
    final selected = text(r.states['']?['profileId']);
    final index = profiles.indexWhere((p) => p['id'] == selected);
    if (index >= 0 && index != profile) {
      profile = index;
      page = 0;
      history.clear();
      WidgetsBinding.instance.addPostFrameCallback((_) => report());
    }
    if (pages.isEmpty) {
      return Center(child: Text(r.tr('This Deck has no pages.', '這個控制台沒有頁面。')));
    }
    // The whole screen is the deck's body, camera cutout included; only the
    // keys and the page buttons keep clear of it.
    final safe = MediaQuery.paddingOf(context);
    final frame = Color.alphaBlend(
      deckColor(layout['frameColor'], const Color(0xff191919)).withValues(
        alpha: number(layout['panelOpacity'], 1).clamp(0.0, 1.0),
      ),
      DeckStyle.background,
    );
    return ColoredBox(
      color: frame,
      child: LayoutBuilder(
        builder: (context, box) {
          final columns = integer(layout['columns'], 3).clamp(1, 100);
          final rows = integer(layout['rows'], 2).clamp(1, 100);
          final navigation = pages.length > 1;
          final geometry = DeckGeometry(
            Size(box.maxWidth, box.maxHeight),
            columns,
            rows,
            navigation,
            safe,
          );
          final placed = deckVisibleKeys(pages, page);
          final occupied = <String>{
            for (final key in placed)
              for (var c = 0; c < integer(key['columnSpan'], 1); c++)
                for (var rw = 0; rw < integer(key['rowSpan'], 1); rw++)
                  '${integer(key['column']) + c}:${integer(key['row']) + rw}',
          };
          return Stack(
            children: [
              // Every cell nothing was placed in still reads as a key, unless
              // the layout says to hide them.
              if (layout['hideEmptyKeys'] != true)
                for (var row = 0; row < rows; row++)
                  for (var column = 0; column < columns; column++)
                    if (!occupied.contains('$column:$row'))
                      Positioned.fromRect(
                        rect: geometry.key({'column': column, 'row': row}),
                        child: CustomPaint(
                          painter: DeckFacePainter(
                            DeckAppearance(const {}, const {}),
                            geometry.cell,
                            glass: true,
                            pixels: layout['lcdStyle'] == 'pixels',
                          ),
                        ),
                      ),
              for (final key in placed)
                Positioned.fromRect(
                  rect: geometry.key(key),
                  child: DeckKey(
                    key: ValueKey<String>(text(key['id'])),
                    spec: key,
                    state: r.states[text(key['id'])] ?? {},
                    receiver: r,
                    cell: geometry.cell,
                    activate: (gesture) => activateKey(key, gesture),
                  ),
                ),
              if (navigation)
                Positioned.fromRect(
                  rect: geometry.navigation,
                  child: DeckNavigation(
                    pages: pages.length,
                    page: page,
                    frame: frame,
                    receiver: r,
                    onHome: () => navigate(0),
                    onPrevious: () => navigate(page - 1),
                    onNext: () => navigate(page + 1),
                  ),
                ),
            ],
          );
        },
      ),
    );
  }
}

class DeckKey extends StatefulWidget {
  const DeckKey({
    super.key,
    required this.spec,
    required this.state,
    required this.receiver,
    required this.activate,
    this.cell,
  });
  final Map<String, dynamic> spec, state;
  final ReceiverController receiver;
  final void Function(String gesture) activate;
  final double? cell;
  @override
  State<DeckKey> createState() => _DeckKeyState();
}

/// What a knob or fader was just dragged to, held until the host confirms it.
///
/// Letting go used to drop straight back to the last reading the host sent,
/// so the handle jumped backwards for as long as the round trip took. The
/// intent stands for five seconds, or until a reading arrives close enough
/// to it to be the answer.
class LevelPreview {
  static const window = Duration(seconds: 5);
  static const tolerance = .015;
  double? _level;
  DateTime _expires = DateTime.fromMillisecondsSinceEpoch(0);

  void hold(double level) {
    _level = level.clamp(0.0, 1.0);
    _expires = DateTime.now().add(window);
  }

  double resolve(
    double actual, {
    required bool confirmed,
    required bool enabled,
  }) {
    final held = _level;
    if (held == null) return actual;
    if (!enabled ||
        !DateTime.now().isBefore(_expires) ||
        confirmed && (actual - held).abs() <= tolerance) {
      _level = null;
      return actual;
    }
    return held;
  }

  void clear() => _level = null;
}

class _DeckKeyState extends State<DeckKey> {
  bool pressed = false;
  bool focused = false;
  final preview = LevelPreview();

  /// Scrubbing the playback bar holds its own intent: the position the host
  /// reports keeps advancing while a finger is on it.
  final seek = LevelPreview();
  int lastSent = 0;
  void level(double v, {bool finalValue = false}) {
    final held = v.clamp(0.0, 1.0);
    setState(() => preview.hold(held));
    final now = DateTime.now().millisecondsSinceEpoch;
    if (!finalValue && now - lastSent < 80) return;
    lastSent = now;
    widget.receiver.session?.event({
      'buttonId': widget.spec['id'],
      'event': 'level',
      'level': (held * 100).round(),
    });
  }

  @override
  Widget build(BuildContext context) => LayoutBuilder(
    builder: (context, box) {
      final k = widget.spec, s = widget.state, r = widget.receiver;
      final appearance = DeckAppearance(k, s, pressed: pressed);
      if (_hsv != null && appearance.led != null) {
        appearance.led = _hsv!.toColor();
      }
      final enabled = appearance.enabled;
      final known =
          s.isNotEmpty &&
          s['stateKnown'] != false &&
          text(s['quality'], 'confirmed') == 'confirmed';
      final active = appearance.active;
      final cell =
          widget.cell ??
          math.min(
            box.maxWidth /
                (number(k['columnSpan'], 1) +
                    .225 * (number(k['columnSpan'], 1) - 1)),
            box.maxHeight /
                (number(k['rowSpan'], 1) +
                    .225 * (number(k['rowSpan'], 1) - 1)),
          );
      final unit =
          cell *
          math.min(
            1.35,
            1 +
                (math.min(number(k['columnSpan'], 1), number(k['rowSpan'], 1)) -
                        1) *
                    .22,
          );
      final color = appearance.accent;
      final title = text(s['title']).isEmpty
          ? text(k['title'])
          : text(s['title']);
      final control = text(k['control'], 'key');
      final mode = deckIsLightMode(k);
      final showTitle = k['showTitle'] == true || mode;
      final continuous = [
        'trackList',
        'color',
        'colorPicker',
        'slider',
        'fader',
        'dial',
      ].contains(control);
      Widget body;
      if (control == 'trackList') {
        body = _Tracks(
          key: ValueKey('${k['id']}:${object(s['trackList'])['contextId']}'),
          spec: k,
          state: object(s['trackList']),
          cell: cell,
          receiver: r,
          send: (id) => r.session?.event({
            'buttonId': k['id'],
            'event': 'track',
            'trackId': id,
          }),
        );
      } else if (controlIsColor(k)) {
        body = LayoutBuilder(
          builder: (context, palette) => GestureDetector(
            onPanDown: enabled
                ? (d) => _color(d.localPosition, palette.biggest, true)
                : null,
            onPanUpdate: enabled
                ? (d) => _color(d.localPosition, palette.biggest, false)
                : null,
            onPanEnd: enabled
                ? (_) => _color(null, palette.biggest, true)
                : null,
            child: SizedBox.expand(
              child: CustomPaint(
                painter: DeckColorPainter(
                  _hsv ?? HSVColor.fromColor(color),
                  showTitle ? title : '',
                ),
              ),
            ),
          ),
        );
      } else if (['slider', 'fader', 'dial'].contains(control)) {
        final actual = number(s['level'], enabled ? .5 : -1);
        body = DeckLevelControl(
          cell: cell,
          level: preview.resolve(actual, confirmed: known, enabled: enabled),
          enabled: enabled,
          accent: color,
          icon: text(k['icon']),
          dial: control == 'dial',
          vertical: integer(k['rowSpan'], 1) >= integer(k['columnSpan'], 1),
          temperature: k['colorMode'] == 'temperature',
          minimum: number(k['minimum'], 2700),
          maximum: number(k['maximum'], 6500),
          title: showTitle ? title : '',
          onChanged: level,
          onEnd: (v) => level(v, finalValue: true),
        );
      } else if (s['monitor'] is Map) {
        body = MetricFace(
          // The computer resolves the colour, thresholds included, and sends
          // it beside the reading; the key's own colour stands in until then.
          spec: {
            ...object(s['monitor']),
            if ((s['color'] ?? k['color']) case final Object color) 'color': color,
          },
          value: object(s['monitor'])['value'],
          title: text(k['title']),
          receiver: r,
        );
      } else {
        final icon = text(s['icon']).isEmpty
            ? text(active ? k['activeIcon'] : k['icon'])
            : text(s['icon']);
        final resolvedIcon = icon.isEmpty ? text(k['icon']) : icon;
        final art = deckArt(r, resolvedIcon);
        final picture = art == 'photo';
        Widget artwork = DeckArtwork(
          icon: resolvedIcon,
          color: appearance.ink,
          receiver: r,
          fill: picture,
        );
        var image = resolvedIcon.startsWith('asset:');
        final encoded = text(s['iconData']);
        if (encoded.isNotEmpty && encoded.length <= 2 * 1024 * 1024) {
          try {
            final bytes = base64Decode(encoded);
            artwork =
                utf8
                    .decode(bytes.take(80).toList(), allowMalformed: true)
                    .trimLeft()
                    .startsWith('<')
                ? SvgPicture.memory(bytes)
                : Image.memory(
                    bytes,
                    fit: BoxFit.contain,
                    gaplessPlayback: true,
                    errorBuilder: (_, _, _) => const SizedBox.shrink(),
                  );
            image = true;
          } on FormatException {
            /* Keep configured art. */
          }
        }
        final progress = number(s['progress'], -1);
        if (progress >= 0) {
          body = DeckPlaybackFace(
            cell: cell,
            unit: unit,
            artwork: artwork,
            title: title,
            subtitle: text(s['subtitle']),
            wide: integer(k['columnSpan'], 1) > integer(k['rowSpan'], 1),
            progress: seek.resolve(
              progress.clamp(0, 1),
              confirmed: known,
              enabled: enabled,
            ),
            enabled: enabled,
            color: color,
            cover: image,
            onChanged: (v) {
              setState(() => seek.hold(v));
              level(v);
            },
            onEnd: (v) {
              setState(() => seek.hold(v));
              level(v, finalValue: true);
            },
          );
        } else {
          // A glyph or a logo cut to its edges fills the smaller box; an
          // app icon brings its own padding and takes the whole icon box.
          // The key's own size for its icon, 50% to 150% of the default; a
          // picture zooms about its centre instead, cropped by the LCD.
          final zoom = number(k['iconScale'], 1).clamp(.5, 1.5).toDouble();
          final iconSize =
              unit *
              (showTitle ? .56 : .64) *
              (image && art != 'logo' ? 1 : .65) *
              zoom;
          // A picture is the key's face, edge to edge, as a Stream Deck key
          // image is; an app's icon or a glyph stands on the LCD.
          final drawn = picture && encoded.isEmpty;
          body = Stack(
            children: [
              if (drawn) ...[
                Positioned.fill(
                  child: Transform.scale(scale: zoom, child: artwork),
                ),
                if (showTitle && title.isNotEmpty)
                  const Positioned.fill(
                    child: DecoratedBox(
                      decoration: BoxDecoration(
                        gradient: LinearGradient(
                          begin: Alignment.topCenter,
                          end: Alignment.bottomCenter,
                          stops: [.55, 1],
                          colors: [Color(0x00000000), Color(0x99000000)],
                        ),
                      ),
                    ),
                  ),
              ] else
                Align(
                  alignment: Alignment(0, showTitle ? -.2 : 0),
                  child: SizedBox.square(dimension: iconSize, child: artwork),
                ),
              if (showTitle && title.isNotEmpty)
                Positioned(
                  left: cell * .04,
                  right: cell * .04,
                  bottom: cell * .03,
                  child: DeckMarquee(title, style: deckTitleStyle(unit)),
                ),
            ],
          );
        }
      }
      return FocusableActionDetector(
        enabled: enabled,
        onShowFocusHighlight: (v) => setState(() => focused = v),
        shortcuts: const {
          SingleActivator(LogicalKeyboardKey.enter): ActivateIntent(),
          SingleActivator(LogicalKeyboardKey.space): ActivateIntent(),
        },
        actions: {
          ActivateIntent: CallbackAction<ActivateIntent>(
            onInvoke: (_) {
              if (!continuous) widget.activate('press');
              return null;
            },
          ),
        },
        child: Semantics(
          button: !continuous,
          enabled: enabled,
          label: title.isEmpty ? text(k['action'], 'Deck key') : title,
          value: k['toggle'] == true
              ? (!known
                    ? 'Unknown'
                    : active
                    ? 'On'
                    : 'Off')
              : null,
          child: GestureDetector(
            behavior: HitTestBehavior.opaque,
            onTap: enabled && !continuous
                ? () => widget.activate('press')
                : null,
            onDoubleTap: enabled && !continuous && k['hasDouble'] == true
                ? () => widget.activate('double')
                : null,
            onLongPress: enabled && !continuous && k['hasLong'] == true
                ? () => widget.activate('long')
                : null,
            onTapDown: enabled && !continuous
                ? (_) => setState(() => pressed = true)
                : null,
            onTapUp: (_) => setState(() => pressed = false),
            onTapCancel: () => setState(() => pressed = false),
            child: AnimatedScale(
              scale: pressed && !continuous ? .95 : 1,
              duration: MediaQuery.disableAnimationsOf(context)
                  ? Duration.zero
                  : const Duration(milliseconds: 70),
              // A knob is the control itself, sitting on the panel the way a
              // Stream Deck+ dial sits in its body: no cap, no LCD behind it.
              child: control == 'dial'
                  ? Opacity(
                      opacity: enabled ? 1 : .38,
                      child: SizedBox.expand(child: body),
                    )
                  : CustomPaint(
                      painter: DeckFacePainter(
                        appearance,
                        cell,
                        focused: focused,
                      ),
                      child: Padding(
                        padding: EdgeInsets.all(DeckStyle.lcdInset(cell)),
                        child: ClipRRect(
                          borderRadius: BorderRadius.circular(
                            DeckStyle.lcdCorner(cell),
                          ),
                          // The glass lies over the art, as an LCD's does.
                          child: CustomPaint(
                            foregroundPainter: DeckGlassPainter(
                              cell,
                              r.content?.layout['lcdStyle'] == 'pixels',
                            ),
                            child: Opacity(
                              opacity: enabled ? 1 : .38,
                              child: SizedBox.expand(child: body),
                            ),
                          ),
                        ),
                      ),
                    ),
            ),
          ),
        ),
      );
    },
  );

  /// The colour being picked, kept between touches so hue, saturation and
  /// brightness are three separate choices rather than one.
  HSVColor? _hsv;

  /// Which part of the picker the current drag started on: 2 the brightness
  /// bar, 1 the palette, 0 none yet.
  int _colorRegion = 0;
  void _color(Offset? at, Size size, bool finalValue) {
    final geometry = DeckColorGeometry(Offset.zero & size);
    if (at != null) {
      if (_colorRegion == 0) {
        _colorRegion = geometry.regionAt(at);
        if (_colorRegion == 0) return;
      }
      _hsv = geometry.select(
        _hsv ??
            HSVColor.fromColor(
              deckColor(widget.state['color'], deckColor(widget.spec['color'])),
            ),
        at,
        _colorRegion,
      );
      setState(() {});
    }
    if (finalValue) _colorRegion = 0;
    if (_hsv == null) return;
    final now = DateTime.now().millisecondsSinceEpoch;
    if (!finalValue && now - lastSent < 80) return;
    lastSent = now;
    widget.receiver.session?.event({
      'buttonId': widget.spec['id'],
      'event': 'color',
      'color': deckColorHex(_hsv!.toColor()),
    });
  }
}

/// How the host says a key image is drawn: 'photo' fills the LCD, 'appicon'
/// takes the icon box, 'logo' the smaller box a built-in mark fills (see
/// VirtualDeckAsset.Art). Empty for a built-in mark.
String deckArt(ReceiverController receiver, String icon) {
  if (!icon.startsWith('asset:')) return '';
  for (final asset in objects(receiver.content?.layout['assets'])) {
    if (asset['id'] == icon.substring(6)) return text(asset['art']);
  }
  return '';
}

class DeckArtwork extends StatelessWidget {
  const DeckArtwork({
    super.key,
    required this.icon,
    required this.color,
    required this.receiver,
    this.fill = false,
  });
  final String icon;
  final Color color;
  final ReceiverController receiver;

  /// Cover the box rather than fit inside it: a picture filling a key.
  final bool fill;
  static final icons = rootBundle
      .loadString('packages/secondo_assets/deck-icons.json')
      .then(
        (v) => _loaded = object(jsonDecode(v))['icons'] as Map<String, dynamic>,
      );
  static Map<String, dynamic> _loaded = {};

  /// The shared drawing for one icon name, once the table has loaded. The
  /// navigation glyphs come from the same table every key mark does.
  static Object? pathFor(String icon) => _loaded[icon.toLowerCase()];
  @override
  Widget build(BuildContext context) {
    if (icon.startsWith('asset:')) {
      final file = receiver.content?.files[icon.substring(6)];
      if (file != null) {
        return file.path.endsWith('.svg')
            ? SvgPicture.file(file)
            : Image.file(
                file,
                fit: fill ? BoxFit.cover : BoxFit.contain,
                errorBuilder: (_, _, _) => const Icon(Icons.broken_image),
              );
      }
    }
    return FutureBuilder(
      future: icons,
      builder: (context, snapshot) {
        final shape = DeckIconPainter.forName(icon);
        return shape == null
            ? const SizedBox.shrink()
            : CustomPaint(
                painter: DeckIconPainter(shape, color),
                child: const SizedBox.expand(),
              );
      },
    );
  }
}

class _Tracks extends StatefulWidget {
  const _Tracks({
    super.key,
    required this.spec,
    required this.state,
    required this.send,
    required this.cell,
    required this.receiver,
  });
  final Map<String, dynamic> spec, state;
  final void Function(String id) send;
  final double cell;
  final ReceiverController receiver;
  @override
  State<_Tracks> createState() => _TracksState();
}

class _TracksState extends State<_Tracks> {
  int requestedCount = -1;

  /// Covers the PC sent, decoded once: decoding them again on every rebuild
  /// made the rows flicker as the list refreshed.
  final covers = <String, Uint8List?>{};

  /// Rows whose cover has been asked of the PC, so each is asked once.
  final askedCovers = <String>{};

  /// A cover this phone could not fetch (no internet of its own, as on USB)
  /// is fetched by the PC instead and comes back on the row.
  void askCover(String id) {
    if (id.isEmpty || !askedCovers.add(id)) return;
    WidgetsBinding.instance.addPostFrameCallback((_) => widget.send('cover:$id'));
  }

  Uint8List? cover(Map<String, dynamic> row) {
    final data = text(row['imageData']);
    if (data.isEmpty) return null;
    final url = text(row['imageUrl']);
    return covers.putIfAbsent(url.isNotEmpty ? url : data, () {
      try {
        return base64Decode(data);
      } on FormatException {
        return null;
      }
    });
  }

  @override
  Widget build(BuildContext context) {
    final rows = objects(widget.state['rows']);
    if (rows.isEmpty) {
      return Center(
        child: Padding(
          padding: const EdgeInsets.all(16),
          child: Text(
            trackListCaption(text(widget.state['message']), widget.receiver),
            style: TextStyle(
              fontSize: math.max(12, widget.cell * .12),
              color: DeckStyle.muted,
            ),
          ),
        ),
      );
    }
    return NotificationListener<ScrollNotification>(
      onNotification: (scroll) {
        if (scroll.metrics.extentAfter < 160 &&
            widget.state['hasMore'] == true &&
            requestedCount != rows.length) {
          requestedCount = rows.length;
          widget.send('more');
        }
        return false;
      },
      child: ListView.builder(
        padding: EdgeInsets.all(math.max(4, widget.cell * 8 / 96)),
        itemCount: rows.length,
        itemBuilder: (context, i) {
          final row = rows[i], image = text(rows[i]['imageUrl']);
          final bytes = cover(row);
          final side = math.max(
            24.0,
            number(widget.spec['trackCoverSize'], 40) * widget.cell / 96,
          );
          final current = row['current'] == true && row['playing'] == true;
          return Material(
            color: current ? const Color(0xff092117) : Colors.transparent,
            borderRadius: BorderRadius.circular(8),
            child: InkWell(
              onTap: row['enabled'] == false
                  ? null
                  : () => widget.send(text(row['id'])),
              child: Padding(
                padding: const EdgeInsets.all(8),
                child: Row(
                  children: [
                    // The PC's copy when it has sent one; otherwise the
                    // phone fetches it, and asks the PC when it cannot.
                    if (bytes != null || image.startsWith('https://'))
                      Padding(
                        padding: const EdgeInsets.only(right: 10),
                        child: bytes != null
                            ? Image.memory(
                                bytes,
                                width: side,
                                height: side,
                                fit: BoxFit.cover,
                                gaplessPlayback: true,
                                errorBuilder: (_, _, _) =>
                                    SizedBox(width: side, height: side),
                              )
                            : Image.network(
                                image,
                                width: side,
                                height: side,
                                fit: BoxFit.cover,
                                errorBuilder: (_, _, _) {
                                  askCover(text(row['id']));
                                  return SizedBox(width: side, height: side);
                                },
                              ),
                      ),
                    Expanded(
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Text(
                            text(row['title']),
                            maxLines: 1,
                            overflow: TextOverflow.ellipsis,
                            style: TextStyle(
                              fontSize: math.max(
                                12,
                                number(widget.spec['trackFontSize'], 18) *
                                    widget.cell /
                                    96,
                              ),
                              color: current
                                  ? const Color(0xff1db954)
                                  : Colors.white,
                            ),
                          ),
                          if (widget.spec['trackShowArtist'] != false)
                            Text(
                              text(row['artist']),
                              maxLines: 1,
                              overflow: TextOverflow.ellipsis,
                              style: TextStyle(
                                color: DeckStyle.muted,
                                fontSize:
                                    math.max(
                                      12,
                                      number(widget.spec['trackFontSize'], 18) *
                                          widget.cell /
                                          96,
                                    ) *
                                    .8,
                              ),
                            ),
                        ],
                      ),
                    ),
                  ],
                ),
              ),
            ),
          );
        },
      ),
    );
  }
}

class MetricFace extends StatelessWidget {
  const MetricFace({
    super.key,
    required this.spec,
    required this.value,
    this.title = '',
    this.receiver,
  });
  final Map<String, dynamic> spec;
  final Object? value;
  final String title;
  final ReceiverController? receiver;

  /// Repaints once the glyph table has loaded, so the metric's mark is there
  /// from the first frame the table allows.
  @override
  Widget build(BuildContext context) => FutureBuilder(
    future: DeckArtwork.icons,
    builder: (context, _) => CustomPaint(
      painter: DeckMetricPainter(
        spec,
        value,
        label: spec['showTitle'] == false ? '' : text(spec['label'], title),
      ),
      child: const SizedBox.expand(),
    ),
  );
}

String monitorIcon(String metric) {
  var source = metric.toLowerCase();
  if (source.startsWith('sensor:')) {
    try {
      source = utf8
          .decode(base64Url.decode(base64Url.normalize(metric.substring(7))))
          .toLowerCase();
    } on FormatException {
      return 'gauge';
    }
  }
  if (source.contains('gpu')) return 'gpu';
  if (source.contains('cpu')) return 'chip';
  if (source.startsWith('memory') || source.contains('/ram')) return 'memory';
  if (source.contains('network')) return 'network';
  if (source.contains('storage') ||
      source.contains('/hdd') ||
      source.contains('/ssd') ||
      source.contains('/nvme')) {
    return 'storage';
  }
  if (source.contains('/fan')) return 'fan';
  if (source.contains('battery')) return 'battery';
  if (source.contains('/power') || source.contains('psu')) return 'power';
  if (source.contains('/temperature')) return 'temperature';
  return 'gauge';
}

/// The four ways a monitor key is drawn. Ring and dual ring were dropped
/// in review; keys saved with them draw as the arc, which reads the same.
String monitorKind(Object? kind) => switch (text(kind).toLowerCase()) {
  'bar' || 'linear' || 'linear-bar' => 'linear-bar',
  'chart' || 'mini-chart' || 'sparkline' => 'sparkline',
  'ring' ||
  'circle' ||
  'circular-ring' ||
  'dualring' ||
  'dual-ring' ||
  'arc' => 'arc',
  _ => 'text',
};

/// A monitor key as key art: the metric's mark and name, the reading as the
/// largest thing on the LCD, and the history, bar or gauge in the key's
/// colour. Wide text and arc keys stack the mark over the name in a left
/// column; the rest run the name along the top and keep the foot free.
/// Proportions are fractions of the LCD's short side, so a key looks the
/// same at any size.
class DeckMetricPainter extends CustomPainter {
  DeckMetricPainter(this.spec, this.value, {this.label = ''});
  final Map<String, dynamic> spec;
  final Object? value;
  final String label;

  @override
  void paint(Canvas canvas, Size size) {
    final valid = value is num && (value as num).isFinite;
    final n = number(value),
        minimum = number(spec['minimum']),
        maximum = number(spec['maximum'], 100);
    double fraction(double v) => maximum > minimum
        ? ((v - minimum) / (maximum - minimum)).clamp(0, 1)
        : 0;
    var accent = deckColor(spec['color'], const Color(0xff34d6c4));
    for (final threshold in objects(
      spec['thresholds'],
    )..sort((a, b) => number(a['value']).compareTo(number(b['value'])))) {
      if (valid && n >= number(threshold['value'])) {
        accent = deckColor(threshold['color'], accent);
      }
    }
    // The old teal-grey default reads as a stain on the LCD; it and an unset
    // track draw the neutral one.
    final track =
        const [
          '#2b393f',
          '#29353b',
        ].contains(text(spec['trackColor']).toLowerCase())
        ? const Color(0xff2e2e33)
        : deckColor(spec['trackColor'], const Color(0xff2e2e33));
    final kind = monitorKind(spec['visualization'] ?? spec['kind']);
    final w = size.width, h = size.height, u = math.min(w, h);
    // A gauge beside the name needs about twice the key's height across;
    // narrower (a 3x2 key) it goes under the name. Same rule as the PC.
    final wide = w > h * (kind == 'arc' ? 2.0 : 1.35);
    final stacked = wide && (kind == 'text' || kind == 'arc');
    final column = u * 1.08;
    final pen = Paint()..isAntiAlias = true;

    if (kind == 'sparkline') {
      final values = spec['history'] is List
          ? [
              for (final v in spec['history'] as List)
                if (v is num && v.isFinite) fraction(v.toDouble()),
            ]
          : <double>[];
      if (values.length > 1) {
        final rise = h * (wide ? .42 : .30);
        final line = Path()..moveTo(0, h);
        for (var i = 0; i < values.length; i++) {
          line.lineTo(i * w / (values.length - 1), h - values[i] * rise);
        }
        line
          ..lineTo(w, h)
          ..close();
        canvas.drawPath(
          line,
          pen
            ..shader = LinearGradient(
              begin: Alignment.topCenter,
              end: Alignment.bottomCenter,
              colors: [accent.withAlpha(191), accent.withAlpha(20)],
            ).createShader(Rect.fromLTRB(0, h - rise, w, h)),
        );
        pen.shader = null;
      }
    } else if (kind == 'linear-bar') {
      final t = u * (wide ? .10 : .077), side = u * (wide ? .15 : .13);
      final bar = Rect.fromLTRB(
        side,
        h - u * (wide ? .15 : .14) - t,
        w - side,
        h - u * (wide ? .15 : .14),
      );
      final round = Radius.circular(t / 2);
      canvas.drawRRect(RRect.fromRectAndRadius(bar, round), pen..color = track);
      if (valid && fraction(n) > 0) {
        canvas.drawRRect(
          RRect.fromRectAndRadius(
            Rect.fromLTWH(bar.left, bar.top, bar.width * fraction(n), t),
            round,
          ),
          pen..color = accent,
        );
      }
    }

    Offset? pin;
    var opening = 0.0;
    if (kind == 'arc') {
      final center = wide
          ? Offset(column + (w - column) / 2, h / 2 + u * .077)
          : Offset(w / 2, u * .69);
      final r = u * (wide ? .42 : .32), stroke = u * (wide ? .09 : .077);
      opening = (r - stroke / 2) * 2;
      final ring = Rect.fromCircle(center: center, radius: r);
      const start = math.pi * 150 / 180, sweep = math.pi * 240 / 180;
      pen
        ..style = PaintingStyle.stroke
        ..strokeWidth = stroke
        ..strokeCap = StrokeCap.round;
      canvas.drawArc(ring, start, sweep, false, pen..color = track);
      if (valid && fraction(n) > 0) {
        canvas.drawArc(
          ring,
          start,
          sweep * fraction(n),
          false,
          pen..color = accent,
        );
      }
      pen.style = PaintingStyle.fill;
      pin = center - Offset(u * (wide ? .064 : .05), 0);
    } else if (kind == 'text') {
      pin = wide
          ? Offset(column + (w - column) / 2 - u * .077, h / 2)
          : Offset(w / 2, u * .59);
    }

    // The name and the metric's mark.
    final mark = DeckIconPainter.forName(monitorIcon(text(spec['metric'])));
    void glyph(Offset center, double side) {
      if (mark == null) return;
      canvas.save();
      canvas.translate(center.dx - side / 2, center.dy - side / 2);
      DeckIconPainter(mark, accent).paint(canvas, Size.square(side));
      canvas.restore();
    }

    // The reading, measured before the name: on a wide key they share the
    // top row, and the name runs up to where the reading starts.
    final metric = text(spec['metric']);
    final suffix = text(
      spec['unit'],
      metric.endsWith('usage')
          ? '%'
          : metric.endsWith('temperature')
          ? '°C'
          : metric.endsWith('power')
          ? 'W'
          : metric.endsWith('clock')
          ? 'MHz'
          : metric.startsWith('memory.')
          ? 'GB'
          : metric.startsWith('network.')
          ? 'Mbps'
          : '',
    ).trim();
    final decimals = integer(
      spec['decimals'],
      metric.startsWith('network.') ? 1 : 0,
    ).clamp(0, 3);
    final figure = valid ? n.toStringAsFixed(decimals) : '—';
    var font = switch (kind) {
      'arc' => u * (wide ? .31 : .24),
      'text' => u * (wide ? .51 : .36),
      'linear-bar' => u * (wide ? .36 : .27),
      _ => u * (wide ? .36 : .28),
    };
    TextPainter piece(String value, double size, Color color) => TextPainter(
      text: TextSpan(
        text: value,
        style: TextStyle(
          color: color,
          fontSize: size,
          fontFamily: 'monospace',
          height: 1,
          shadows: DeckStyle.titleShadow,
        ),
      ),
      maxLines: 1,
      textDirection: TextDirection.ltr,
    )..layout();
    var digits = piece(figure, font, Colors.white);
    var unit = valid && suffix.isNotEmpty
        ? piece(suffix, font * .45, const Color(0xc7ffffff))
        : null;
    var total = digits.width + (unit?.width ?? 0);
    // Inside a gauge the reading has the ring's opening: a long one (a
    // four-digit clock and its MHz) shrinks to fit. Same rule as the PC.
    if (opening > 0 && total > opening * .85) {
      font *= opening * .85 / total;
      digits = piece(figure, font, Colors.white);
      unit = unit == null ? null : piece(suffix, font * .45, const Color(0xc7ffffff));
      total = digits.width + (unit?.width ?? 0);
    }

    TextPainter name(double font) => TextPainter(
      text: TextSpan(
        text: label,
        style: TextStyle(
          color: Colors.white,
          fontSize: font,
          fontWeight: FontWeight.w600,
          fontFamily: 'Roboto',
          shadows: DeckStyle.titleShadow,
        ),
      ),
      maxLines: 1,
      ellipsis: '…',
      textDirection: TextDirection.ltr,
    );
    if (stacked) {
      final g = u * .38, gap = u * .077;
      final words = name(u * .17)..layout(maxWidth: column - u * .1);
      final top = (h - g - (label.isEmpty ? 0 : gap + words.height)) / 2;
      glyph(Offset(column / 2, top + g / 2), g);
      if (label.isNotEmpty) {
        words.paint(
          canvas,
          Offset(column / 2 - words.width / 2, top + g + gap),
        );
      }
    } else if (wide) {
      final g = u * .23, x = u * .15, y = u * .115;
      glyph(Offset(x + g / 2, y + g / 2), g);
      if (label.isNotEmpty) {
        final start = x + g + u * .077;
        final words = name(u * .17)
          ..layout(
            maxWidth: math.max(1.0, w - u * .18 - total - u * .1 - start),
          );
        words.paint(canvas, Offset(start, y + g / 2 - words.height / 2));
      }
    } else {
      final g = u * .17, y = u * .09;
      final words = name(u * .14)..layout(maxWidth: w - g - u * .2);
      final row = g + (label.isEmpty ? 0 : u * .05 + words.width);
      final x = w / 2 - row / 2;
      glyph(Offset(x + g / 2, y + g / 2), g);
      if (label.isNotEmpty) {
        words.paint(
          canvas,
          Offset(x + g + u * .05, y + g / 2 - words.height / 2),
        );
      }
    }

    // The reading: the number large, the unit small off its right edge.
    Offset at;
    if (pin != null) {
      at = Offset(pin.dx - digits.width / 2, pin.dy - digits.height / 2);
    } else if (wide) {
      at = Offset(w - u * .18 - total, u * .10);
    } else {
      at = Offset(w / 2 - total / 2, u * (kind == 'linear-bar' ? .35 : .33));
    }
    digits.paint(canvas, at);
    unit?.paint(
      canvas,
      Offset(at.dx + digits.width, at.dy + digits.height - unit.height),
    );
  }

  @override
  bool shouldRepaint(covariant DeckMetricPainter old) => true;
}

String trackListCaption(String message, ReceiverController receiver) =>
    switch (message) {
      'disconnected' => receiver.tr(
        'Connect Spotify',
        '\u8acb\u9023\u63a5 Spotify',
      ),
      'idle' => receiver.tr(
        'Start playback on this PC',
        '\u96fb\u8166\u4e0a\u7684 Spotify \u5c1a\u672a\u64ad\u653e',
      ),
      'loading' => receiver.tr(
        'Loading tracks\u2026',
        '\u8f09\u5165\u6b4c\u66f2\u2026',
      ),
      'unavailable' => receiver.tr(
        'Track list unavailable',
        '\u7121\u6cd5\u8b80\u53d6\u6b4c\u66f2\u6e05\u55ae',
      ),
      'rateLimited' => receiver.tr(
        'Spotify is busy. Retrying automatically.',
        'Spotify \u66ab\u6642\u9650\u5236\u8acb\u6c42\uff0c\u7a0d\u5f8c\u81ea\u52d5\u91cd\u8a66',
      ),
      'quotaExceeded' => receiver.tr(
        'Spotify request limit reached. Local controls are available.',
        'Spotify \u8acb\u6c42\u5df2\u9054\u4e0a\u9650\uff0c\u672c\u6a5f\u64ad\u653e\u63a7\u5236\u4ecd\u53ef\u4f7f\u7528',
      ),
      _ => receiver.tr('No tracks', '\u6c92\u6709\u6b4c\u66f2'),
    };
