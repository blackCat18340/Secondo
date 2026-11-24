part of 'deck.dart';

bool deckIsLightMode(Map<String, dynamic> key) => objects(key['actions']).any(
  (action) =>
      text(action['type'] ?? action['Type']).toLowerCase() == 'smarthome' &&
      text(object(action['settings'] ?? action['Settings'])['capability'])
              .toLowerCase() ==
          'lightmode',
);

class _DeckPathProxy extends PathProxy {
  final path = Path();
  @override
  void moveTo(double x, double y) => path.moveTo(x, y);
  @override
  void lineTo(double x, double y) => path.lineTo(x, y);
  @override
  void cubicTo(
    double x1,
    double y1,
    double x2,
    double y2,
    double x3,
    double y3,
  ) => path.cubicTo(x1, y1, x2, y2, x3, y3);
  @override
  void close() => path.close();
}

/// Windows fits the ink's bounds, rather than the SVG's 256-unit canvas.
class DeckIconPainter extends CustomPainter {
  DeckIconPainter(this.shape, this.color, {this.fitHeight = false});
  final Path shape;
  final Color color;
  final bool fitHeight;
  static final _cache = <String, Path>{};
  static Path? forName(String name) {
    final canonical = name.toLowerCase();
    if (_cache.containsKey(canonical)) return _cache[canonical];
    final drawing = text(DeckArtwork.pathFor(canonical));
    if (drawing.isEmpty) return null;
    final proxy = _DeckPathProxy();
    try {
      writeSvgPathDataToPath(drawing, proxy);
    } on Object {
      return null;
    }
    final bounds = proxy.path.getBounds();
    if (bounds.isEmpty || !bounds.isFinite) return null;
    return _cache[canonical] = proxy.path;
  }

  @override
  void paint(Canvas canvas, Size size) {
    final ink = shape.getBounds();
    if (ink.isEmpty || size.isEmpty) return;
    final scale = fitHeight
        ? size.height / ink.height
        : math.min(size.width / ink.width, size.height / ink.height);
    canvas.save();
    canvas.translate(size.width / 2, size.height / 2);
    canvas.scale(scale);
    canvas.translate(-ink.center.dx, -ink.center.dy);
    canvas.drawPath(
      shape,
      Paint()
        ..isAntiAlias = true
        ..color = color,
    );
    canvas.restore();
  }

  @override
  bool shouldRepaint(covariant DeckIconPainter old) =>
      old.shape != shape || old.color != color || old.fitHeight != fitHeight;
}
