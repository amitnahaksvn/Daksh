import 'dart:io';

import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:open_filex/open_filex.dart';

/// Saves a downloaded file where the phone can open it, and opens it. Returns an error message, or null when it opened.
typedef FileOpener = Future<String?> Function(String name, List<int> bytes);

/// Keeps only characters that are safe in a file name, so a sender cannot pick a path.
String safeFileName(String name) {
  final base = name.split(RegExp(r'[\\/]')).last.replaceAll(RegExp(r'[^A-Za-z0-9._ -]'), '_').trim();
  return base.isEmpty || base == '.' || base == '..' ? 'file' : base;
}

Future<String?> openBytes(String name, List<int> bytes) async {
  try {
    final dir = await Directory(Directory.systemTemp.path + Platform.pathSeparator + 'daksh_files').create(recursive: true);
    final file = File(dir.path + Platform.pathSeparator + safeFileName(name));
    await file.writeAsBytes(bytes, flush: true);
    final r = await OpenFilex.open(file.path);
    return r.type == ResultType.done ? null : (r.message.isEmpty ? 'No app on this phone can open that file.' : r.message);
  } catch (e) {
    return 'Could not open the file.';
  }
}

final fileOpenerProvider = Provider<FileOpener>((ref) => openBytes);
