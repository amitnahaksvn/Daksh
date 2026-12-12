import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core/api_client.dart';
import '../core/links.dart';
import '../core/providers.dart';
import '../core/widgets.dart';
import 'chat_parts.dart';
import 'chat_window.dart';
import 'whatsapp_assistant_screen.dart';
import 'provider_widgets.dart' show errorText;

export 'chat_window.dart' show ChatWindow;

/// Which chat app a list or window belongs to.
const _apps = [('telegram', 'Telegram'), ('whatsapp', 'WhatsApp')];

/// One chat app's linked accounts, the one being shown (null when none is connected) and its chats.
class _ChatList {
  _ChatList(this.accounts, this.connectionId, this.chats);
  final List<ChatAccount> accounts;
  final String? connectionId;
  final List<ChatSummary> chats;
}

/// Keyed by app and the account the person picked (null for the first one).
final _chatListProvider = FutureProvider.autoDispose.family<_ChatList, (String, String?)>((ref, key) async {
  final (app, wanted) = key;
  final api = ref.watch(apiProvider);
  final accounts = await api.chatAccounts(app);
  final id = accounts.any((a) => a.connectionId == wanted) ? wanted : accounts.firstOrNull?.connectionId;
  return _ChatList(accounts, id, id == null ? const [] : await api.chats(app, id));
});

/// The Chats tab: Telegram and WhatsApp, one list each.
class ChatsScreen extends StatelessWidget {
  const ChatsScreen({super.key});

  @override
  Widget build(BuildContext context) => DefaultTabController(
        length: _apps.length,
        child: Column(children: [
          TabBar(tabs: [for (final a in _apps) Tab(text: a.$2)]),
          Expanded(child: TabBarView(children: [for (final a in _apps) _ChatListView(app: a.$1, label: a.$2)])),
        ]),
      );
}

class _ChatListView extends ConsumerStatefulWidget {
  const _ChatListView({required this.app, required this.label});
  final String app, label;
  @override
  ConsumerState<_ChatListView> createState() => _ChatListViewState();
}

class _ChatListViewState extends ConsumerState<_ChatListView> {
  bool _showArchived = false;
  String? _account;
  (String, String?) get _key => (widget.app, _account);
  final _search = TextEditingController();
  List<ChatHit>? _hits;

  Timer? _refresh;

  @override
  void initState() {
    super.initState();
    // New messages and ticks appear without pulling to refresh, as on the web.
    _refresh = Timer.periodic(const Duration(seconds: 8), (_) {
      if (mounted && (ModalRoute.of(context)?.isCurrent ?? true)) ref.invalidate(_chatListProvider(_key));
    });
  }

  @override
  void dispose() {
    _refresh?.cancel();
    _search.dispose();
    super.dispose();
  }

  void _say(String m) {
    if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(m)));
  }

  Future<void> _find(String q, _ChatList list) async {
    if (q.trim().length < 2) return setState(() => _hits = null);
    try {
      final h = await ref.read(apiProvider).chatSearch(widget.app, list.connectionId!, q.trim());
      if (mounted) setState(() => _hits = h);
    } catch (e) {
      _say(errorText(e));
    }
  }

  void _open(_ChatList list, ChatSummary c) => Navigator.of(context)
      .push(MaterialPageRoute<void>(builder: (_) => ChatWindow(app: widget.app, connectionId: list.connectionId!, chat: c, others: list.chats)))
      .then((_) => ref.invalidate(_chatListProvider(_key)));

  Future<void> _prefs(_ChatList list, ChatSummary c, {bool? pinned, bool? archived, int? mute}) async {
    try {
      await ref.read(apiProvider).chatPrefs(widget.app, list.connectionId!, c.chatId, pinned: pinned, archived: archived, muteHours: mute);
      ref.invalidate(_chatListProvider(_key));
    } catch (e) {
      _say(errorText(e));
    }
  }

  Future<void> _chatMenu(_ChatList list, ChatSummary c) async {
    final v = await showModalBottomSheet<String>(
      context: context,
      builder: (ctx) => SafeArea(
        child: Column(mainAxisSize: MainAxisSize.min, children: [
          ListTile(leading: Icon(c.pinned ? Icons.push_pin : Icons.push_pin_outlined), title: Text(c.pinned ? 'Unpin' : 'Pin'), onTap: () => Navigator.pop(ctx, 'pin')),
          ListTile(leading: const Icon(Icons.archive_outlined), title: Text(c.archived ? 'Unarchive' : 'Archive'), onTap: () => Navigator.pop(ctx, 'archive')),
          ListTile(leading: Icon(c.muted ? Icons.notifications_active_outlined : Icons.notifications_off_outlined), title: Text(c.muted ? 'Unmute' : 'Mute for a week'), onTap: () => Navigator.pop(ctx, 'mute')),
        ]),
      ),
    );
    if (v == null) return;
    switch (v) {
      case 'pin':
        await _prefs(list, c, pinned: !c.pinned);
      case 'archive':
        await _prefs(list, c, archived: !c.archived);
      case 'mute':
        await _prefs(list, c, mute: c.muted ? 0 : 24 * 7);
    }
  }

  Future<void> _newChat(_ChatList list) async {
    final to = TextEditingController(), text = TextEditingController();
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: const Text('New WhatsApp chat'),
        content: Column(mainAxisSize: MainAxisSize.min, children: [
          TextField(controller: to, keyboardType: TextInputType.phone, decoration: const InputDecoration(labelText: 'Phone number with country code')),
          TextField(controller: text, minLines: 2, maxLines: 4, decoration: const InputDecoration(labelText: 'Message')),
        ]),
        actions: [TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Cancel')), FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('Send'))],
      ),
    );
    if (ok != true || to.text.trim().isEmpty || text.text.trim().isEmpty) return;
    try {
      await ref.read(apiProvider).whatsappSendNew(list.connectionId!, to.text.replaceAll(RegExp(r'[^0-9]'), ''), text.text.trim());
      _say('Sent.');
      ref.invalidate(_chatListProvider(_key));
    } catch (e) {
      _say(errorText(e));
    }
  }

  @override
  Widget build(BuildContext context) {
    final latest = ref.watch(_chatListProvider(_key));
    return AsyncBody(
        // A refresh that fails keeps the list already on screen.
        value: latest.hasValue ? AsyncData(latest.requireValue) : latest,
        onRetry: () => ref.invalidate(_chatListProvider(_key)),
        builder: (list) {
          if (list.connectionId == null) {
            return Center(
              child: Padding(
                padding: const EdgeInsets.all(24),
                child: Column(mainAxisSize: MainAxisSize.min, children: [
                  Text('${widget.label} is not connected. Connecting needs a QR scan from another device, so do it on the web.', textAlign: TextAlign.center),
                  const SizedBox(height: 12),
                  FilledButton(onPressed: () => ref.read(linkOpenerProvider)('$webUrl/apps/${widget.app}'), child: const Text('Open the web app')),
                ]),
              ),
            );
          }
          final visible = [for (final c in list.chats) if (c.archived == _showArchived) c]..sort((a, b) => (b.pinned ? 1 : 0).compareTo(a.pinned ? 1 : 0));
          final archivedCount = list.chats.where((c) => c.archived).length;
          return Scaffold(
            floatingActionButton: widget.app == 'whatsapp' ? FloatingActionButton(tooltip: 'New chat', onPressed: () => _newChat(list), child: const Icon(Icons.chat)) : null,
            body: Column(children: [
              if (list.accounts.length > 1)
                SingleChildScrollView(
                  scrollDirection: Axis.horizontal,
                  padding: const EdgeInsets.fromLTRB(12, 8, 12, 0),
                  child: Row(children: [
                    for (final a in list.accounts)
                      Padding(
                        padding: const EdgeInsets.only(right: 8),
                        child: ChoiceChip(
                          label: Text(a.name),
                          selected: a.connectionId == list.connectionId,
                          onSelected: (_) => setState(() {
                            _account = a.connectionId;
                            _hits = null;
                            _search.clear();
                            _showArchived = false;
                          }),
                        ),
                      ),
                  ]),
                ),
              Padding(
                padding: const EdgeInsets.fromLTRB(12, 8, 12, 4),
                child: Row(children: [
                  Expanded(child: TextField(
                  controller: _search,
                  textInputAction: TextInputAction.search,
                  decoration: const InputDecoration(hintText: 'Search messages', prefixIcon: Icon(Icons.search), border: OutlineInputBorder(), isDense: true),
                  onSubmitted: (q) => _find(q, list),
                  onChanged: (q) {
                    if (q.isEmpty) setState(() => _hits = null);
                  },
                )),
                  if (widget.app == 'whatsapp')
                    IconButton(
                      tooltip: 'WhatsApp assistant',
                      icon: const Icon(Icons.smart_toy_outlined),
                      onPressed: () => Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => WhatsAppAssistantScreen(connectionId: list.connectionId!))),
                    ),
                ]),
              ),
              if (_hits == null && archivedCount > 0)
                SwitchListTile(dense: true, title: Text('Archived ($archivedCount)'), value: _showArchived, onChanged: (v) => setState(() => _showArchived = v)),
              Expanded(
                child: _hits != null
                    ? (_hits!.isEmpty
                        ? const Center(child: Text('No messages found.'))
                        : ListView(children: [
                            for (final h in _hits!)
                              ListTile(
                                title: Text(h.chatName ?? h.chatId, maxLines: 1, overflow: TextOverflow.ellipsis),
                                subtitle: Text('${h.fromMe ? 'You: ' : ''}${h.text}', maxLines: 2, overflow: TextOverflow.ellipsis),
                                onTap: () {
                                  final c = list.chats.where((x) => x.chatId == h.chatId).firstOrNull ?? ChatSummary(h.chatId, h.chatName ?? h.chatId, h.chatId.endsWith('@g.us'), '', 0);
                                  _open(list, c);
                                },
                              ),
                          ]))
                    : visible.isEmpty
                        ? Center(child: Text(_showArchived ? 'No archived chats.' : 'No chats yet.'))
                        : RefreshIndicator(
                            onRefresh: () async => ref.invalidate(_chatListProvider(_key)),
                            child: ListView.separated(
                              itemCount: visible.length,
                              separatorBuilder: (_, _) => const Divider(height: 1, indent: 72),
                              itemBuilder: (context, i) {
                                final c = visible[i];
                                return ListTile(
                                  leading: CircleAvatar(child: Icon(c.isChannel ? Icons.campaign : c.isGroup ? Icons.group : Icons.person)),
                                  title: Text(c.name, maxLines: 1, overflow: TextOverflow.ellipsis),
                                  subtitle: Row(children: [
                                    if (c.lastStatus != null) Padding(padding: const EdgeInsets.only(right: 4), child: MessageTicks(c.lastStatus)),
                                    Expanded(child: Text(c.isChannel ? 'Channel · ${c.preview}' : c.preview, maxLines: 1, overflow: TextOverflow.ellipsis)),
                                  ]),
                                  trailing: Row(mainAxisSize: MainAxisSize.min, children: [
                                    if (c.pinned) const Icon(Icons.push_pin, size: 16),
                                    if (c.muted) const Icon(Icons.notifications_off, size: 16),
                                    if (c.unread > 0) Padding(padding: const EdgeInsets.only(left: 6), child: Badge(label: Text('${c.unread}'))),
                                  ]),
                                  onTap: () => _open(list, c),
                                  onLongPress: () => _chatMenu(list, c),
                                );
                              },
                            ),
                          ),
              ),
            ]),
          );
        },
      );
  }
}
