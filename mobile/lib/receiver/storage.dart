import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:path_provider/path_provider.dart';
import 'package:pointycastle/export.dart';

import '../protocol/security.dart';

Future<File> fetchVerified(
  Uri uri, {
  required int length,
  required String sha256,
  required File into,
}) async {
  final http = HttpClient();
  http.connectionTimeout = const Duration(seconds: 15);
  final digest = SHA256Digest();
  var written = 0;
  final handle = await into.open(mode: FileMode.write);
  try {
    final response = await (await http.getUrl(uri)).close();
    if (response.statusCode != HttpStatus.ok) {
      throw FormatException(
        'The computer refused the update download (${response.statusCode}).',
      );
    }
    await for (final chunk in response) {
      written += chunk.length;
      if (written > length) {
        throw const FormatException('The update download is larger than the computer stated.');
      }
      final bytes = chunk is Uint8List ? chunk : Uint8List.fromList(chunk);
      digest.update(bytes, 0, bytes.length);
      await handle.writeFrom(bytes);
    }
    final result = Uint8List(32);
    digest.doFinal(result, 0);
    if (written != length || _hex(result) != sha256.toLowerCase()) {
      throw const FormatException(
        'The update download does not match the copy on the computer.',
      );
    }
    await handle.flush();
  } finally {
    await handle.close();
    http.close(force: true);
  }
  return into;
}

String _hex(List<int> value) =>
    value.map((byte) => byte.toRadixString(16).padLeft(2, '0')).join();

final class ReceiverIdentity {
  ReceiverIdentity({FlutterSecureStorage? storage})
    : _storage = storage ?? const FlutterSecureStorage();
  final FlutterSecureStorage _storage;
  final Map<String, String> _tokens = {};
  late String id;

  Future<void> initialize({String? legacyId}) async {
    id =
        await _storage.read(key: 'deviceId') ??
        legacyId ??
        base64UrlEncode(BridgeSecurity.randomBytes(24)).replaceAll('=', '');
    await _storage.write(key: 'deviceId', value: id);
  }

  String _key(String host) =>
      'host_${base64UrlEncode(BridgeSecurity.hash(utf8.encode(host))).replaceAll('=', '')}';

  Future<String?> token(String host) async =>
      _tokens[host] ?? await _storage.read(key: _key(host));

  Future<bool> remembered(String host) async =>
      await _storage.read(key: _key(host)) != null;

  Future<void> remember(String host, String token, bool persist) async {
    _tokens[host] = token;
    if (persist) {
      await _storage.write(key: _key(host), value: token);
    } else {
      await _storage.delete(key: _key(host));
    }
  }

  Future<void> forgetAll() async {
    _tokens.clear();
    final values = await _storage.readAll();
    for (final key in values.keys.where((key) => key.startsWith('host_'))) {
      await _storage.delete(key: key);
    }
  }
}

final class IncomingAsset {
  IncomingAsset(Map<String, dynamic> value)
    : id = value['id'] as String? ?? '',
      hash = value['sha256'] as String? ?? '',
      mime = value['mime'] as String? ?? '',
      length = (value['length'] as num?)?.toInt() ?? 0,
      cached = value['cached'] == true {
    if (!RegExp(r'^[a-fA-F0-9]{64}$').hasMatch(hash) ||
        length < 1 ||
        length > 512 * 1024 * 1024 ||
        !extensions.containsKey(mime)) {
      throw const FormatException('Invalid image or media asset.');
    }
  }
  final String id, hash, mime;
  final int length;
  final bool cached;
  static const extensions = {
    'image/png': 'png',
    'image/jpeg': 'jpg',
    'image/gif': 'gif',
    'image/webp': 'webp',
    'image/svg+xml': 'svg',
    'video/mp4': 'mp4',
    'video/webm': 'webm',
    'font/ttf': 'ttf',
    'font/otf': 'otf',
  };
}

final class ReceiverAssets {
  static const cacheBudget = 256 * 1024 * 1024;

  late Directory root;
  RandomAccessFile? _sink;
  SHA256Digest? _digest;
  IncomingAsset? _incoming;
  int _written = 0;

  Future<void> initialize({Directory? directory}) async {
    root =
        directory ??
        Directory(
          '${(await getApplicationSupportDirectory()).path}/media-panel',
        );
    await root.create(recursive: true);
    final partial = File('${root.path}/incoming.part');
    if (await partial.exists()) await partial.delete();
  }

  File file(IncomingAsset asset) => File(
    '${root.path}/asset-${asset.hash.toLowerCase()}.${IncomingAsset.extensions[asset.mime]}',
  );

  Future<bool> contains(IncomingAsset asset) async {
    final item = file(asset);
    if (!await item.exists() || await item.length() != asset.length) {
      return false;
    }
    final digest = SHA256Digest();
    await for (final chunk in item.openRead()) {
      final data = Uint8List.fromList(chunk);
      digest.update(data, 0, data.length);
    }
    final result = Uint8List(32);
    digest.doFinal(result, 0);
    return _hex(result) == asset.hash.toLowerCase();
  }

  Future<List<String>> hashes() async {
    final result = <String>[];
    await for (final item in root.list()) {
      final name = item.uri.pathSegments.last;
      final match = RegExp(r'^asset-([a-f0-9]{64})\.').firstMatch(name);
      if (match != null && item is File) result.add(match[1]!);
    }
    return result;
  }

  Future<void> begin(IncomingAsset asset) async {
    await abort();
    _incoming = asset;
    _digest = SHA256Digest();
    _written = 0;
    _sink = await File('${root.path}/incoming.part').open(mode: FileMode.write);
  }

  Future<void> append(Uint8List bytes) async {
    final incoming = _incoming;
    if (incoming == null ||
        bytes.isEmpty ||
        _written + bytes.length > incoming.length) {
      throw const FormatException('Invalid media transfer length.');
    }
    _digest!.update(bytes, 0, bytes.length);
    await _sink!.writeFrom(bytes);
    _written += bytes.length;
  }

  Future<File> commit() async {
    final incoming = _incoming;
    if (incoming == null) {
      throw const FormatException('No media transfer is active.');
    }
    final digest = Uint8List(32);
    _digest!.doFinal(digest, 0);
    if (_written != incoming.length ||
        _hex(digest) != incoming.hash.toLowerCase()) {
      await abort();
      throw const FormatException(
        'The transferred media could not be verified.',
      );
    }
    await _sink!.flush();
    await _sink!.close();
    _sink = null;
    final destination = file(incoming);
    if (await destination.exists()) await destination.delete();
    final result = await File('${root.path}/incoming.part')
        .rename(destination.path);
    _incoming = null;
    _digest = null;
    return result;
  }

  Future<void> prune(Iterable<String> keep) async {
    final kept = {for (final hash in keep) hash.toLowerCase()};
    final files = <File>[];
    var total = 0;
    await for (final item in root.list()) {
      if (item is! File) continue;
      files.add(item);
      total += await item.length();
    }
    if (total <= cacheBudget) return;
    final ages = <File, DateTime>{
      for (final item in files) item: (await item.stat()).modified,
    };
    files.sort((a, b) => ages[a]!.compareTo(ages[b]!));
    for (final item in files) {
      if (total <= cacheBudget) return;
      final match = RegExp(
        r'^asset-([a-f0-9]{64})\.',
      ).firstMatch(item.uri.pathSegments.last);
      if (match != null && kept.contains(match[1])) continue;
      final size = await item.length();
      try {
        await item.delete();
        total -= size;
      } on FileSystemException catch (_) {}
    }
  }

  Future<void> abort() async {
    await _sink?.close();
    _sink = null;
    _digest = null;
    _incoming = null;
    final partial = File('${root.path}/incoming.part');
    if (await partial.exists()) await partial.delete();
  }

}
