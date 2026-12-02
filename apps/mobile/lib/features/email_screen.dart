import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core/api_client.dart';
import '../core/app_models.dart';
import '../core/providers.dart';
import '../core/widgets.dart';
import 'mail_compose_screen.dart';
import 'mail_thread_screen.dart';
import 'mail_tools_screen.dart';
import 'provider_widgets.dart';

const _filters = [
  ('Inbox', 'in:inbox'),
  ('Unread', 'is:unread'),
  ('Starred', 'is:starred'),
  ('Important', 'is:important'),
  ('Sent', 'in:sent'),
  ('Drafts', 'in:drafts'),
  ('Spam', 'in:spam'),
  ('Trash', 'in:trash'),
  ('All mail', 'in:anywhere'),
];

/// The web's Email page: your Gmail inbox with search, labels and saved searches, conversations, and a new message.
class EmailScreen extends ConsumerStatefulWidget {
  const EmailScreen({super.key});
  @override
  ConsumerState<EmailScreen> createState() => _EmailScreenState();
}

class _EmailScreenState extends ConsumerState<EmailScreen> {
  String _query = _filters.first.$2;
  final _search = TextEditingController();
  final _more = <MailSummary>[];
  String? _next;
  bool _loadingMore = false;

  @override
  void dispose() {
    _search.dispose();
    super.dispose();
  }

  void _pick(String q) => setState(() {
    _query = q;
    _more.clear();
    _next = null;
  });

  void _refresh() {
    _more.clear();
    _next = null;
    ref.invalidate(mailProvider(_query));
  }

  Future<void> _loadMore(String? token) async {
    if (token == null || _loadingMore) return;
    setState(() => _loadingMore = true);
    try {
      final page = await ref.read(apiProvider).mail(_query, pageToken: token);
      if (!mounted) return;
      setState(() {
        _more.addAll(page.messages);
        _next = page.nextPageToken ?? '';
      });
    } catch (e) {
      if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(errorText(e))));
    } finally {
      if (mounted) setState(() => _loadingMore = false);
    }
  }

  Future<void> _open(MailSummary m) async {
    await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => MailThreadScreen(summary: m)));
    if (mounted) _refresh();
  }

  Future<void> _toggleStar(MailSummary m) async {
    try {
      await ref.read(apiProvider).gmailAction(m.id, m.starred ? 'unstar' : 'star');
      _refresh();
    } catch (e) {
      if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(errorText(e))));
    }
  }

  @override
  Widget build(BuildContext context) {
    final labels = ref.watch(gmailLabelsProvider).value ?? const <GmailLabel>[];
    final saved = ref.watch(gmailSavedSearchesProvider).value ?? const <SavedSearch>[];
    return Scaffold(
      floatingActionButton: FloatingActionButton.extended(
        onPressed: () async {
          await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => const MailComposeScreen()));
          if (mounted) _refresh();
        },
        icon: const Icon(Icons.edit_outlined),
        label: const Text('Write'),
      ),
      body: Column(
        children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(12, 8, 12, 0),
            child: TextField(
              controller: _search,
              textInputAction: TextInputAction.search,
              decoration: InputDecoration(
                hintText: 'Search mail (from:, subject:, has:attachment…)',
                prefixIcon: const Icon(Icons.search),
                suffixIcon: Row(mainAxisSize: MainAxisSize.min, children: [
                  if (_search.text.isNotEmpty)
                    IconButton(
                      tooltip: 'Save this search',
                      icon: const Icon(Icons.bookmark_add_outlined),
                      onPressed: () => _saveSearch(_search.text.trim()),
                    ),
                  PopupMenuButton<String>(
                    tooltip: 'Mail settings',
                    icon: const Icon(Icons.tune),
                    onSelected: (v) => v == 'tools'
                        ? Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => const MailToolsScreen()))
                        : showMailSettings(context, ref),
                    itemBuilder: (_) => const [
                      PopupMenuItem(value: 'tools', child: Text('Mail tools')),
                      PopupMenuItem(value: 'vacation', child: Text('Out-of-office reply')),
                    ],
                  ),
                ]),
                border: const OutlineInputBorder(),
                isDense: true,
              ),
              onChanged: (_) => setState(() {}),
              onSubmitted: (v) => v.trim().isEmpty ? _pick(_filters.first.$2) : _pick(v.trim()),
            ),
          ),
          SizedBox(
            height: 52,
            child: ListView(
              scrollDirection: Axis.horizontal,
              padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
              children: [
                for (final (label, q) in _filters) _chip(label, q),
                for (final s in saved) _chip('★ ${s.name}', s.query, onDelete: () => _deleteSearch(s)),
                for (final l in labels.where((l) => !l.system)) _chip(l.name, 'label:${l.name.replaceAll(' ', '-')}'),
              ],
            ),
          ),
          Expanded(
            child: _query == 'in:drafts' ? _drafts() : AsyncBody<MailPage>(
              value: ref.watch(mailProvider(_query)),
              onRetry: _refresh,
              builder: (page) {
                final all = [...page.messages, ..._more];
                final token = _next ?? page.nextPageToken;
                if (all.isEmpty) return const Center(child: Text('No messages.'));
                return RefreshIndicator(
                  onRefresh: () async => _refresh(),
                  child: ListView.separated(
                    padding: const EdgeInsets.fromLTRB(12, 0, 12, 88),
                    itemCount: all.length + (token != null && token.isNotEmpty ? 1 : 0),
                    separatorBuilder: (_, _) => const Divider(height: 1),
                    itemBuilder: (context, i) {
                      if (i == all.length) {
                        return Padding(
                          padding: const EdgeInsets.all(12),
                          child: Center(
                            child: _loadingMore
                                ? const CircularProgressIndicator()
                                : OutlinedButton(onPressed: () => _loadMore(token), child: const Text('Load more')),
                          ),
                        );
                      }
                      final m = all[i];
                      return ListTile(
                        title: Text(
                          m.subject,
                          maxLines: 1,
                          overflow: TextOverflow.ellipsis,
                          style: TextStyle(fontWeight: m.unread ? FontWeight.w800 : FontWeight.w500),
                        ),
                        subtitle: Text('${m.from}\n${m.snippet}', maxLines: 2, overflow: TextOverflow.ellipsis),
                        isThreeLine: true,
                        trailing: IconButton(
                          tooltip: m.starred ? 'Remove star' : 'Star',
                          icon: Icon(m.starred ? Icons.star : Icons.star_border, color: m.starred ? Colors.amber : null),
                          onPressed: () => _toggleStar(m),
                        ),
                        onTap: () => _open(m),
                      );
                    },
                  ),
                );
              },
            ),
          ),
        ],
      ),
    );
  }

  Widget _drafts() => AsyncBody<List<MailDraft>>(
    value: ref.watch(gmailDraftsProvider),
    onRetry: () => ref.invalidate(gmailDraftsProvider),
    builder: (drafts) => drafts.isEmpty
        ? const Center(child: Text('No drafts.'))
        : ListView.separated(
            padding: const EdgeInsets.fromLTRB(12, 0, 12, 88),
            itemCount: drafts.length,
            separatorBuilder: (_, _) => const Divider(height: 1),
            itemBuilder: (context, i) {
              final d = drafts[i];
              return ListTile(
                leading: const Icon(Icons.drafts_outlined),
                title: Text(d.subject.isEmpty ? '(no subject)' : d.subject, maxLines: 1, overflow: TextOverflow.ellipsis),
                subtitle: Text('To ${d.to}\n${d.body}', maxLines: 2, overflow: TextOverflow.ellipsis),
                isThreeLine: true,
                onTap: () async {
                  await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => MailComposeScreen(draft: d)));
                  ref.invalidate(gmailDraftsProvider);
                },
              );
            },
          ),
  );

  Widget _chip(String label, String q, {VoidCallback? onDelete}) => Padding(
    padding: const EdgeInsets.only(right: 8),
    child: InputChip(
      label: Text(label),
      selected: q == _query,
      showCheckmark: false,
      onPressed: () => _pick(q),
      onDeleted: onDelete,
      deleteIcon: onDelete == null ? null : const Icon(Icons.close, size: 16),
    ),
  );

  Future<void> _saveSearch(String query) async {
    if (query.isEmpty) return;
    final name = TextEditingController(text: query.length > 30 ? query.substring(0, 30) : query);
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: const Text('Save this search'),
        content: TextField(controller: name, decoration: const InputDecoration(labelText: 'Name')),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Cancel')),
          FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('Save')),
        ],
      ),
    );
    if (ok != true || name.text.trim().isEmpty) return;
    try {
      await ref.read(apiProvider).gmailSaveSearch(name.text.trim(), query);
      ref.invalidate(gmailSavedSearchesProvider);
    } catch (e) {
      if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(errorText(e))));
    }
  }

  Future<void> _deleteSearch(SavedSearch s) async {
    try {
      await ref.read(apiProvider).gmailDeleteSearch(s.id);
      ref.invalidate(gmailSavedSearchesProvider);
      if (_query == s.query) _pick(_filters.first.$2);
    } catch (e) {
      if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(errorText(e))));
    }
  }
}
