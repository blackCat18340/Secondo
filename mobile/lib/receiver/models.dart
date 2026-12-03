import 'dart:io';

enum ReceiverMode { waiting, display, touchpad, media, deck }

final class PairingPrompt {
  PairingPrompt({
    required this.host,
    required this.code,
    required this.expiresAt,
    required this.respond,
  });
  final String host, code;
  final DateTime expiresAt;
  final void Function(bool approved, bool remember) respond;
}

Map<String, dynamic> object(Object? value) =>
    value is Map ? Map<String, dynamic>.from(value) : <String, dynamic>{};
List<Map<String, dynamic>> objects(Object? value) =>
    value is List ? value.map(object).toList() : <Map<String, dynamic>>[];
int integer(Object? value, [int fallback = 0]) =>
    value is num ? value.toInt() : fallback;
double number(Object? value, [double fallback = 0]) =>
    value is num && value.isFinite ? value.toDouble() : fallback;
/// One of the four built-in faces, a bundled font's id or an imported
/// font's key: the same rule MediaWidgetStyle.IsFontKey keeps on Windows.
bool isFontKey(String value) => RegExp(r'^[a-z0-9][a-z0-9-]{0,63}$').hasMatch(value);

String text(Object? value, [String fallback = '']) =>
    value is String ? value : fallback;

final class DeckStateOrder {
  String? _epoch;
  final Map<String, int> _sequences = {};
  bool accept(Map<String, dynamic> update) {
    final epoch = text(update['stateSession']);
    final sequence = integer(update['sequence']);
    if (epoch.isEmpty || sequence <= 0) return false;
    _epoch ??= epoch;
    if (_epoch != epoch) return false;
    final key = text(update['buttonId'], '@profile');
    if (sequence <= (_sequences[key] ?? 0)) return false;
    _sequences[key] = sequence;
    return true;
  }
}

final class ActiveComposition {
  const ActiveComposition(this.layout, this.files);
  final Map<String, dynamic> layout;
  final Map<String, File> files;
}
