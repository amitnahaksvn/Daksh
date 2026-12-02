import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core/api_client.dart';
import '../core/files.dart';
import '../core/providers.dart';
import 'provider_widgets.dart';

/// A new message, or an existing draft being finished. Replies and forwards start with the fields filled in.
class MailComposeScreen extends ConsumerStatefulWidget {
  const MailComposeScreen({super.key, this.draft, this.to = '', this.subject = '', this.body = '', this.title = 'New message', this.onSend, this.offerOriginalAttachments = false});
  final MailDraft? draft;
  final String to, subject, body, title;

  /// Replaces the plain "send a new message" step (used by reply and forward, which go through their own endpoints).
  final Future<void> Function(String to, String subject, String body, List<OutFile> files, bool includeOriginal)? onSend;

  /// Forwarding: offers to send the original message's attachments too.
  final bool offerOriginalAttachments;
  @override
  ConsumerState<MailComposeScreen> createState() => _MailComposeScreenState();
}

class _MailComposeScreenState extends ConsumerState<MailComposeScreen> {
  late final _to = TextEditingController(text: widget.draft?.to ?? widget.to);
  late final _cc = TextEditingController(text: widget.draft?.cc ?? '');
  late final _subject = TextEditingController(text: widget.draft?.subject ?? widget.subject);
  late final _body = TextEditingController(text: widget.draft?.body ?? widget.body);
  bool _busy = false, _includeOriginal = false;
  final _files = <OutFile>[];

  @override
  void dispose() {
    _to.dispose();
    _cc.dispose();
    _subject.dispose();
    _body.dispose();
    super.dispose();
  }

  void _say(String m) => ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(m)));

  Future<void> _send() async {
    if (_to.text.trim().isEmpty) return _say('Add who it is for.');
    setState(() => _busy = true);
    try {
      final api = ref.read(apiProvider);
      if (widget.onSend != null) {
        await widget.onSend!(_to.text.trim(), _subject.text.trim(), _body.text, _files, _includeOriginal);
      } else if (widget.draft != null) {
        await api.gmailSaveDraft(id: widget.draft!.id, to: _to.text.trim(), cc: _cc.text.trim(), subject: _subject.text.trim(), body: _body.text, attachments: _files);
        await api.gmailSendDraft(widget.draft!.id);
      } else {
        await api.gmailSend(_to.text.trim(), _subject.text.trim(), _body.text, attachments: _files);
      }
      if (!mounted) return;
      _say('Sent.');
      Navigator.of(context).pop();
    } catch (e) {
      if (mounted) {
        setState(() => _busy = false);
        _say(errorText(e));
      }
    }
  }

  Future<void> _saveDraft() async {
    setState(() => _busy = true);
    try {
      await ref.read(apiProvider).gmailSaveDraft(id: widget.draft?.id, to: _to.text.trim(), cc: _cc.text.trim(), subject: _subject.text.trim(), body: _body.text, attachments: _files);
      ref.invalidate(gmailDraftsProvider);
      if (!mounted) return;
      _say('Draft saved.');
      Navigator.of(context).pop();
    } catch (e) {
      if (mounted) {
        setState(() => _busy = false);
        _say(errorText(e));
      }
    }
  }

  int get _filesSize => _files.fold(0, (n, f) => n + f.bytes.length);

  Future<void> _attach() async {
    final picked = await ref.read(filePickerProvider)();
    if (picked == null) return;
    if (_files.length >= 10) return _say('Attach at most 10 files.');
    if (_filesSize + picked.bytes.length > 18 * 1024 * 1024) return _say('Attachments can be at most 18 MB in total.');
    setState(() => _files.add(OutFile(picked.name, picked.bytes)));
  }

  Future<void> _discard() async {
    final id = widget.draft?.id;
    if (id != null) {
      try {
        await ref.read(apiProvider).gmailDeleteDraft(id);
      } catch (e) {
        if (mounted) return _say(errorText(e));
      }
    }
    if (mounted) Navigator.of(context).pop();
  }

  @override
  Widget build(BuildContext context) => Scaffold(
    appBar: AppBar(
      title: Text(widget.draft != null ? 'Draft' : widget.title),
      actions: [
        if (widget.onSend == null) IconButton(tooltip: 'Save draft', icon: const Icon(Icons.save_outlined), onPressed: _busy ? null : _saveDraft),
        if (widget.draft != null) IconButton(tooltip: 'Delete draft', icon: const Icon(Icons.delete_outline), onPressed: _busy ? null : _discard),
        IconButton(tooltip: 'Attach a file', icon: const Icon(Icons.attach_file), onPressed: _busy ? null : _attach),
        IconButton(tooltip: 'Send', icon: const Icon(Icons.send), onPressed: _busy ? null : _send),
      ],
    ),
    body: ListView(
      padding: const EdgeInsets.all(16),
      children: [
        TextField(controller: _to, keyboardType: TextInputType.emailAddress, decoration: const InputDecoration(labelText: 'To')),
        if (widget.onSend == null) TextField(controller: _cc, keyboardType: TextInputType.emailAddress, decoration: const InputDecoration(labelText: 'Cc')),
        TextField(controller: _subject, decoration: const InputDecoration(labelText: 'Subject')),
        const SizedBox(height: 8),
        TextField(controller: _body, minLines: 10, maxLines: null, decoration: const InputDecoration(labelText: 'Message', alignLabelWithHint: true, border: OutlineInputBorder())),
        if (widget.offerOriginalAttachments) CheckboxListTile(contentPadding: EdgeInsets.zero, value: _includeOriginal, onChanged: (v) => setState(() => _includeOriginal = v == true), title: const Text('Include the original attachments')),
        if (_files.isNotEmpty) Wrap(spacing: 8, children: [for (final f in _files) InputChip(avatar: const Icon(Icons.attach_file, size: 16), label: Text(f.name), onDeleted: () => setState(() => _files.remove(f)))]),
      ],
    ),
  );
}
