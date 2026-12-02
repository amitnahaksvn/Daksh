import 'dart:io';

import 'package:file_picker/file_picker.dart';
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

/// Lets tests (and platforms with no file chooser) hand over a file without the system picker.
typedef FilePick = Future<({List<int> bytes, String name})?> Function();

Future<({List<int> bytes, String name})?> pickFileFromDevice() async {
  final files = await FilePicker.pickFiles();
  if (files.isEmpty) return null;
  final f = files.first;
  return (bytes: await f.readAsBytes(), name: f.name);
}

final filePickerProvider = Provider<FilePick>((ref) => pickFileFromDevice);
