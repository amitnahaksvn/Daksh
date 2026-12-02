import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core/api_client.dart';
import '../core/app_models.dart';
import '../core/files.dart';
import '../core/links.dart';
import '../core/providers.dart';
import 'mail_compose_screen.dart';
import 'provider_widgets.dart';

String _clock(DateTime? d) => d == null ? '' : '${d.day}/${d.month}/${d.year} ${d.hour.toString().padLeft(2, '0')}:${d.minute.toString().padLeft(2, '0')}';
String _size(int b) => b >= 1 << 20 ? '${(b / (1 << 20)).toStringAsFixed(1)} MB' : '${(b / 1024).ceil()} KB';

/// A whole conversation: every message, with archive, trash, star, read state, labels, reply, reply all, forward, a summary and a suggested reply.
class MailThreadScreen extends ConsumerStatefulWidget {
  const MailThreadScreen({super.key, required this.summary});
  final MailSummary summary;
  @override
  ConsumerState<MailThreadScreen> createState() => _MailThreadScreenState();
}

class _MailThreadScreenState extends ConsumerState<MailThreadScreen> {
  late Future<MailThread> _thread = _load();
  String? _summary;
  bool _starred = false;

  @override
  void initState() {
    super.initState();
    _starred = widget.summary.starred;
  }

  Future<MailThread> _load() async {
    final api = ref.read(apiProvider);
    final id = widget.summary.threadId;
    if (id.isNotEmpty) return api.gmailThread(id);
    // Older servers do not send a thread id: show the single message.
    final m = await api.mailMessage(widget.summary.id);
    return MailThread(widget.summary.id, [ThreadMessage(id: widget.summary.id, from: m.from, to: m.to, cc: '', subject: m.subject, date: DateTime.tryParse(m.date)?.toLocal(), text: m.body, labels: const [], attachments: 0)]);
  }

  void _say(String m) => ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(m)));

  Future<void> _act(String id, String action, {String? done, bool leave = false}) async {
    try {
      await ref.read(apiProvider).gmailAction(id, action);
      if (!mounted) return;
      if (done != null) _say(done);
      if (leave) {
        Navigator.of(context).pop();
      } else {
        setState(() { _thread = _load(); });
      }
    } catch (e) {
      if (mounted) _say(errorText(e));
    }
  }

  Future<void> _labels(ThreadMessage m) async {
    final all = await ref.read(apiProvider).gmailLabels();
    if (!mounted) return;
    final chosen = {...m.labels};
    final original = {...m.labels};
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => StatefulBuilder(
        builder: (c, set) => AlertDialog(
          title: const Text('Labels'),
          content: SizedBox(
            width: double.maxFinite,
            child: ListView(
              shrinkWrap: true,
              children: [
                for (final l in all.where((l) => !l.system || const {'IMPORTANT', 'STARRED'}.contains(l.id)))
                  CheckboxListTile(
                    value: chosen.contains(l.id),
                    title: Text(l.name),
                    onChanged: (v) => set(() => v == true ? chosen.add(l.id) : chosen.remove(l.id)),
                  ),
              ],
            ),
          ),
          actions: [
            TextButton(onPressed: () => _newLabel(c).then((_) => Navigator.pop(c, false)), child: const Text('New label')),
            TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Cancel')),
            FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('Apply')),
          ],
        ),
      ),
    );
    if (ok != true) return;
    final add = chosen.difference(original).toList(), remove = original.difference(chosen).where((id) => all.any((l) => l.id == id)).toList();
    if (add.isEmpty && remove.isEmpty) return;
    try {
      await ref.read(apiProvider).gmailModifyLabels(m.id, add: add, remove: remove);
      if (!mounted) return;
      setState(() { _thread = _load(); });
      _say('Labels updated.');
    } catch (e) {
      if (mounted) _say(errorText(e));
    }
  }

  Future<void> _newLabel(BuildContext context) async {
    final name = TextEditingController();
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: const Text('New label'),
        content: TextField(controller: name, decoration: const InputDecoration(labelText: 'Name')),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Cancel')),
          FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('Create')),
        ],
      ),
    );
    if (ok != true || name.text.trim().isEmpty) return;
    try {
      await ref.read(apiProvider).gmailCreateLabel(name.text.trim());
      ref.invalidate(gmailLabelsProvider);
    } catch (e) {
      if (mounted) _say(errorText(e));
    }
  }

  Future<void> _reply(ThreadMessage m, {required bool all}) async {
    await Navigator.of(context).push(MaterialPageRoute<void>(
      builder: (_) => MailComposeScreen(
        title: all ? 'Reply all' : 'Reply',
        to: m.from,
        subject: m.subject.toLowerCase().startsWith('re:') ? m.subject : 'Re: ${m.subject}',
        onSend: (to, subject, body, files, _) => ref.read(apiProvider).gmailReply(m.id, body, replyAll: all, attachments: files).then((_) {}),
      ),
    ));
    if (mounted) setState(() { _thread = _load(); });
  }

  Future<void> _forward(ThreadMessage m) async {
    await Navigator.of(context).push(MaterialPageRoute<void>(
      builder: (_) => MailComposeScreen(
        title: 'Forward',
        subject: m.subject.toLowerCase().startsWith('fwd:') ? m.subject : 'Fwd: ${m.subject}',
        offerOriginalAttachments: m.attachments > 0,
        onSend: (to, subject, note, files, include) async {
          final skipped = await ref.read(apiProvider).gmailForward(m.id, to, note, includeAttachments: include, attachments: files);
          if (skipped.isNotEmpty && mounted) _say('Left out for safety or size: ${skipped.join(', ')}');
        },
      ),
    ));
  }

  Future<void> _suggest(String threadId, ThreadMessage last) async {
    try {
      final text = await ref.read(apiProvider).gmailReplyDraft(threadId);
      if (!mounted) return;
      await Navigator.of(context).push(MaterialPageRoute<void>(
        builder: (_) => MailComposeScreen(
          title: 'Suggested reply',
          to: last.from,
          subject: last.subject.toLowerCase().startsWith('re:') ? last.subject : 'Re: ${last.subject}',
          body: text,
          onSend: (to, subject, body, files, _) => ref.read(apiProvider).gmailReply(last.id, body, attachments: files).then((_) {}),
        ),
      ));
    } catch (e) {
      if (mounted) _say(errorText(e));
    }
  }

  Future<void> _summarise(String threadId) async {
    try {
      final s = await ref.read(apiProvider).gmailSummarise(threadId);
      if (mounted) setState(() => _summary = s.isEmpty ? 'Nothing to summarise.' : s);
    } catch (e) {
      if (mounted) _say(errorText(e));
    }
  }

  @override
  Widget build(BuildContext context) => FutureBuilder<MailThread>(
    future: _thread,
    builder: (context, snap) {
      final t = snap.data;
      final last = t?.messages.isEmpty ?? true ? null : t!.messages.last;
      final subject = t?.messages.firstOrNull?.subject ?? widget.summary.subject;
      return Scaffold(
        appBar: AppBar(
          title: const Text('Email'),
          actions: [
            if (last != null) ...[
              IconButton(
                tooltip: _starred ? 'Remove star' : 'Star',
                icon: Icon(_starred ? Icons.star : Icons.star_border, color: _starred ? Colors.amber : null),
                onPressed: () {
                  _starred = !_starred;
                  _act(last.id, _starred ? 'star' : 'unstar');
                },
              ),
              IconButton(tooltip: 'Archive', icon: const Icon(Icons.archive_outlined), onPressed: () => _act(last.id, 'archive', done: 'Archived.', leave: true)),
              IconButton(tooltip: 'Move to trash', icon: const Icon(Icons.delete_outline), onPressed: () => _act(last.id, 'trash', done: 'Moved to trash.', leave: true)),
              PopupMenuButton<String>(
                onSelected: (v) {
                  switch (v) {
                    case 'unread':
                      _act(last.id, 'unread', done: 'Marked unread.', leave: true);
                    case 'important':
                      _act(last.id, last.labels.contains('IMPORTANT') ? 'unimportant' : 'important', done: 'Updated.');
                    case 'labels':
                      _labels(last);
                    case 'summary':
                      _summarise(t!.id);
                    case 'spam':
                      ref.read(apiProvider).gmailModifyLabels(last.id, add: const ['SPAM'], remove: const ['INBOX']).then((_) {
                        if (mounted) {
                          _say('Reported as spam.');
                          Navigator.of(context).pop();
                        }
                      }).catchError((Object e) {
                        if (mounted) _say(errorText(e));
                      });
                    case 'web':
                      ref.read(linkOpenerProvider)('$webUrl/apps/gmail');
                  }
                },
                itemBuilder: (_) => const [
                  PopupMenuItem(value: 'unread', child: Text('Mark as unread')),
                  PopupMenuItem(value: 'important', child: Text('Toggle important')),
                  PopupMenuItem(value: 'labels', child: Text('Labels…')),
                  PopupMenuItem(value: 'summary', child: Text('Summarise conversation')),
                  PopupMenuItem(value: 'spam', child: Text('Report spam')),
                  PopupMenuItem(value: 'web', child: Text('Open in browser')),
                ],
              ),
            ],
          ],
        ),
        body: snap.connectionState != ConnectionState.done
            ? const Center(child: CircularProgressIndicator())
            : snap.hasError
                ? Center(child: Padding(padding: const EdgeInsets.all(16), child: Text(errorText(snap.error!))))
                : ListView(
                    padding: const EdgeInsets.all(16),
                    children: [
                      Text(subject, style: Theme.of(context).textTheme.titleLarge),
                      if (_summary != null)
                        Card(margin: const EdgeInsets.only(top: 12), child: Padding(padding: const EdgeInsets.all(12), child: Text(_summary!))),
                      for (final m in t!.messages) _MessageCard(key: ValueKey(m.id), message: m, onReply: () => _reply(m, all: false), onReplyAll: () => _reply(m, all: true), onForward: () => _forward(m)),
                      if (last != null)
                        Padding(
                          padding: const EdgeInsets.only(top: 8),
                          child: Wrap(spacing: 8, runSpacing: 8, children: [
                            FilledButton.icon(onPressed: () => _reply(last, all: false), icon: const Icon(Icons.reply), label: const Text('Reply')),
                            OutlinedButton.icon(onPressed: () => _reply(last, all: true), icon: const Icon(Icons.reply_all), label: const Text('Reply all')),
                            OutlinedButton.icon(onPressed: () => _forward(last), icon: const Icon(Icons.forward), label: const Text('Forward')),
                            OutlinedButton.icon(onPressed: () => _suggest(t.id, last), icon: const Icon(Icons.auto_awesome), label: const Text('Suggest a reply')),
                          ]),
                        ),
                    ],
                  ),
      );
    },
  );
}

class _MessageCard extends ConsumerStatefulWidget {
  const _MessageCard({super.key, required this.message, required this.onReply, required this.onReplyAll, required this.onForward});
  final ThreadMessage message;
  final VoidCallback onReply, onReplyAll, onForward;
  @override
  ConsumerState<_MessageCard> createState() => _MessageCardState();
}

class _MessageCardState extends ConsumerState<_MessageCard> {
  List<MailAttachment>? _attachments;
  String? _attachmentError;

  @override
  void initState() {
    super.initState();
    if (widget.message.attachments > 0) {
      ref.read(apiProvider).gmailAttachments(widget.message.id).then((a) {
        if (mounted) setState(() => _attachments = a);
      }).catchError((Object e) {
        if (mounted) setState(() => _attachmentError = errorText(e));
      });
    }
  }

  Future<void> _download(MailAttachment a) async {
    final messenger = ScaffoldMessenger.of(context);
    try {
      final bytes = await ref.read(apiProvider).gmailAttachmentBytes(widget.message.id, a.id);
      final err = await ref.read(fileOpenerProvider)(a.fileName, bytes);
      if (err != null) messenger.showSnackBar(SnackBar(content: Text(err)));
    } catch (e) {
      messenger.showSnackBar(SnackBar(content: Text(errorText(e))));
    }
  }

  @override
  Widget build(BuildContext context) {
    final m = widget.message;
    final muted = TextStyle(color: Theme.of(context).colorScheme.onSurfaceVariant);
    return Card(
      margin: const EdgeInsets.only(top: 12),
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(m.from, style: TextStyle(fontWeight: m.unread ? FontWeight.w800 : FontWeight.w600)),
            Text('To ${m.to}${m.cc.isEmpty ? '' : '\nCc ${m.cc}'}\n${_clock(m.date)}', style: muted),
            const Divider(height: 20),
            SelectableText(m.text.isEmpty ? '(no text)' : m.text),
            if (m.attachments > 0) ...[
              const SizedBox(height: 12),
              Text('Attachments', style: Theme.of(context).textTheme.labelLarge),
              if (_attachmentError != null) Text(_attachmentError!, style: muted),
              if (_attachments == null && _attachmentError == null) const LinearProgressIndicator(),
              for (final a in _attachments ?? const <MailAttachment>[])
                ListTile(
                  dense: true,
                  contentPadding: EdgeInsets.zero,
                  leading: Icon(a.blocked ? Icons.block : Icons.attach_file),
                  title: Text(a.fileName),
                  subtitle: Text(a.blocked ? (a.reason ?? 'Blocked for your safety') : '${a.mimeType} · ${_size(a.size)}'),
                  trailing: a.blocked ? null : IconButton(tooltip: 'Open attachment', icon: const Icon(Icons.download_outlined), onPressed: () => _download(a)),
                ),
            ],
          ],
        ),
      ),
    );
  }
}

/// The vacation reply, in a sheet. Everything else lives in the web's Gmail settings.
Future<void> showMailSettings(BuildContext context, WidgetRef ref) async {
  final subject = TextEditingController(), body = TextEditingController();
  var on = false, contactsOnly = false;
  final saved = await showModalBottomSheet<bool>(
    context: context,
    isScrollControlled: true,
    builder: (c) => StatefulBuilder(
      builder: (c, set) => Padding(
        padding: EdgeInsets.fromLTRB(16, 16, 16, 16 + MediaQuery.of(c).viewInsets.bottom),
        child: SingleChildScrollView(
          child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('Out-of-office reply', style: Theme.of(c).textTheme.titleMedium),
            SwitchListTile(contentPadding: EdgeInsets.zero, title: const Text('Reply automatically'), value: on, onChanged: (v) => set(() => on = v)),
            TextField(controller: subject, decoration: const InputDecoration(labelText: 'Subject')),
            TextField(controller: body, minLines: 3, maxLines: 6, decoration: const InputDecoration(labelText: 'Message')),
            SwitchListTile(contentPadding: EdgeInsets.zero, title: const Text('Only reply to my contacts'), value: contactsOnly, onChanged: (v) => set(() => contactsOnly = v)),
            Align(alignment: Alignment.centerRight, child: FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('Save'))),
          ]),
        ),
      ),
    ),
  );
  if (saved != true || !context.mounted) return;
  try {
    await ref.read(apiProvider).gmailSaveVacation(on: on, subject: subject.text.trim(), body: body.text, contactsOnly: contactsOnly);
    if (context.mounted) ScaffoldMessenger.of(context).showSnackBar(const SnackBar(content: Text('Out-of-office reply saved.')));
  } catch (e) {
    if (context.mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(errorText(e))));
  }
}
