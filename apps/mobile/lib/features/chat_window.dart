import 'dart:async';
import 'dart:typed_data';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core/api_client.dart';
import '../core/files.dart';
import '../core/links.dart';
import '../core/providers.dart';
import 'chat_parts.dart';
import 'provider_widgets.dart';

const _reactions = ['👍', '❤️', '😂', '😮', '😢', '🙏'];

/// One chat: messages with replies, reactions, media and read state, plus everything you can do to a message and to the chat.
class ChatWindow extends ConsumerStatefulWidget {
  const ChatWindow({super.key, required this.app, required this.connectionId, required this.chat, this.others = const []});
  final String app, connectionId;
  final ChatSummary chat;

  /// The person's other chats, so a message can be forwarded to one of them.
  final List<ChatSummary> others;
  @override
  ConsumerState<ChatWindow> createState() => _ChatWindowState();
}

class _ChatWindowState extends ConsumerState<ChatWindow> {
  final _text = TextEditingController();
  final _scroll = ScrollController();
  bool _away = false;
  int _unseen = 0;

  /// The quoted message being jumped to: marked so it can be scrolled into view.
  String? _found;
  final _foundKey = GlobalKey();
  List<ChatMessage>? _messages;
  String? _error;
  String _presence = '';
  bool _sending = false, _typing = false;
  ChatMessage? _replyTo, _editing;
  Timer? _poll, _typingOff;
  late bool _pinned = widget.chat.pinned, _archived = widget.chat.archived;

  bool get _wa => widget.app == 'whatsapp';
  bool get _channel => widget.chat.isChannel;
  // Kept as a field: `ref` cannot be read once the screen is closing, and leaving must still say we stopped typing.
  late final DakshApi _api = ref.read(apiProvider);
  String get _cid => widget.connectionId;
  String get _chatId => widget.chat.chatId;

  @override
  void initState() {
    super.initState();
    _load();
    _scroll.addListener(() {
      final away = _scroll.offset > 240;
      if (away != _away) {
        setState(() {
          _away = away;
          if (!away) _unseen = 0;
        });
      }
    });
    _api.chatMarkRead(widget.app, _cid, _chatId).catchError((Object _) {});
    _poll = Timer.periodic(const Duration(seconds: 8), (_) => _load());
  }

  @override
  void dispose() {
    _poll?.cancel();
    _typingOff?.cancel();
    if (_typing) _api.chatTyping(widget.app, _cid, _chatId, false);
    _text.dispose();
    _scroll.dispose();
    super.dispose();
  }

  void _say(String m) {
    if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(m)));
  }

  // The list is reversed, so offset 0 is the newest message.
  void _toBottom() {
    if (_scroll.hasClients) _scroll.animateTo(0, duration: const Duration(milliseconds: 200), curve: Curves.easeOut);
  }

  void _reply(ChatMessage m) => setState(() {
        _replyTo = m;
        _editing = null;
      });

  /// Scrolls to the message a reply quotes. The list only builds what is near the screen, so it moves up until that one exists.
  Future<void> _showQuoted(String id) async {
    if (!(_messages?.any((m) => m.id == id) ?? false)) return _say('That message is not loaded here.');
    setState(() => _found = id);
    for (var i = 0; i < 200; i++) {
      await WidgetsBinding.instance.endOfFrame;
      if (!mounted || !_scroll.hasClients) return;
      final target = _foundKey.currentContext;
      if (target != null && target.mounted) {
        await Scrollable.ensureVisible(target, alignment: 0.5, duration: const Duration(milliseconds: 200));
        break;
      }
      final at = _scroll.position;
      if (at.pixels >= at.maxScrollExtent) break;
      _scroll.jumpTo((at.pixels + at.viewportDimension * 0.8).clamp(0, at.maxScrollExtent));
      setState(() {});
    }
    await Future<void>.delayed(const Duration(milliseconds: 1200));
    if (mounted && _found == id) setState(() => _found = null);
  }

  Future<void> _load() async {
    try {
      final m = await _api.chatMessages(widget.app, _cid, _chatId);
      final p = await _api.chatPresence(widget.app, _cid, _chatId).catchError((Object _) => '');
      if (mounted) {
        // Reading older messages: count what arrived and keep the same ones on screen.
        final seen = {for (final old in _messages ?? const <ChatMessage>[]) old.id};
        final fresh = _messages == null ? 0 : m.where((x) => !seen.contains(x.id)).length;
        final arrived = fresh > 0 && m.isNotEmpty && !seen.contains(m.last.id);
        final extent = arrived && _away && _scroll.hasClients ? _scroll.position.maxScrollExtent : null;
        if (extent != null) {
          _unseen += m.where((x) => !x.fromMe && !seen.contains(x.id)).length;
          WidgetsBinding.instance.addPostFrameCallback((_) {
            if (_scroll.hasClients) _scroll.jumpTo(_scroll.offset + _scroll.position.maxScrollExtent - extent);
          });
        }
        setState(() {
          _messages = m;
          _presence = p;
          _error = null;
        });
      }
    } catch (e) {
      if (mounted && _messages == null) setState(() => _error = errorText(e));
    }
  }

  void _onTyping(String v) {
    if (v.isNotEmpty && !_typing) {
      _typing = true;
      _api.chatTyping(widget.app, _cid, _chatId, true);
    }
    _typingOff?.cancel();
    _typingOff = Timer(const Duration(seconds: 4), () {
      if (_typing) {
        _typing = false;
        _api.chatTyping(widget.app, _cid, _chatId, false);
      }
    });
  }

  Future<void> _send() async {
    final t = _text.text.trim();
    if (t.isEmpty || _sending) return;
    setState(() => _sending = true);
    try {
      if (_editing != null) {
        await _api.chatEdit(widget.app, _cid, _chatId, _editing!.id, t);
      } else {
        await _api.sendChatMessage(widget.app, _cid, _chatId, t, replyToId: _replyTo?.id.isEmpty ?? true ? null : _replyTo!.id);
      }
      _text.clear();
      setState(() {
        _replyTo = null;
        _editing = null;
      });
      await _load();
      _toBottom();
    } catch (e) {
      _say(errorText(e));
    } finally {
      if (mounted) setState(() => _sending = false);
    }
  }

  Future<void> _attach() async {
    final picked = await ref.read(filePickerProvider)();
    if (picked == null) return;
    if (picked.bytes.length > 14 * 1024 * 1024) return _say('That file is too large to send (limit 14 MB).');
    setState(() => _sending = true);
    try {
      await _api.chatSendFile(widget.app, _cid, _chatId, bytes: picked.bytes, fileName: picked.name, caption: _text.text.trim(), replyToId: _replyTo?.id.isEmpty ?? true ? null : _replyTo!.id);
      _text.clear();
      setState(() => _replyTo = null);
      await _load();
    } catch (e) {
      _say(errorText(e));
    } finally {
      if (mounted) setState(() => _sending = false);
    }
  }

  Future<void> _messageMenu(ChatMessage m) async {
    if (m.id.isEmpty || m.deleted) return;
    final choice = await showModalBottomSheet<String>(
      context: context,
      builder: (c) => SafeArea(
        child: SingleChildScrollView(
          child: Column(mainAxisSize: MainAxisSize.min, children: [
            if (!_channel) Padding(
              padding: const EdgeInsets.symmetric(vertical: 8),
              child: Row(mainAxisAlignment: MainAxisAlignment.spaceEvenly, children: [
                for (final e in _reactions) InkWell(onTap: () => Navigator.pop(c, 'react:$e'), child: Padding(padding: const EdgeInsets.all(8), child: Text(e, style: const TextStyle(fontSize: 26)))),
              ]),
            ),
            const Divider(height: 1),
            if (!_channel) ListTile(leading: const Icon(Icons.reply), title: const Text('Reply'), onTap: () => Navigator.pop(c, 'reply')),
            if (m.text.isNotEmpty) ListTile(leading: const Icon(Icons.copy), title: const Text('Copy'), onTap: () => Navigator.pop(c, 'copy')),
            ListTile(leading: const Icon(Icons.forward), title: const Text('Forward'), onTap: () => Navigator.pop(c, 'forward')),
            ListTile(leading: Icon(m.starred ? Icons.star : Icons.star_border), title: Text(m.starred ? 'Remove star' : 'Star'), onTap: () => Navigator.pop(c, 'star')),
            if (m.text.isNotEmpty) ListTile(leading: const Icon(Icons.translate), title: const Text('Translate'), onTap: () => Navigator.pop(c, 'translate')),
            if (!_channel && m.fromMe && m.text.isNotEmpty && !m.hasMedia) ListTile(leading: const Icon(Icons.edit_outlined), title: const Text('Edit'), onTap: () => Navigator.pop(c, 'edit')),
            ListTile(leading: const Icon(Icons.delete_outline), title: const Text('Delete…'), onTap: () => Navigator.pop(c, 'delete')),
          ]),
        ),
      ),
    );
    if (choice == null || !mounted) return;
    try {
      if (choice.startsWith('react:')) {
        await _api.chatReact(widget.app, _cid, _chatId, m.id, choice.substring(6));
        await _load();
      } else {
        switch (choice) {
          case 'reply':
            _reply(m);
          case 'copy':
            await Clipboard.setData(ClipboardData(text: m.text));
            _say('Copied.');
          case 'forward':
            await _forward(m);
          case 'star':
            await _api.chatStar(widget.app, _cid, _chatId, m.id, !m.starred);
            await _load();
          case 'translate':
            final r = await _api.chatAssist(widget.app, _cid, _chatId, 'translate', messageId: m.id);
            if (mounted) await _showText('Translation', r.text ?? 'No translation.');
          case 'edit':
            setState(() {
              _editing = m;
              _replyTo = null;
              _text.text = m.text;
            });
          case 'delete':
            await _delete(m);
        }
      }
    } catch (e) {
      _say(errorText(e));
    }
  }

  Future<void> _delete(ChatMessage m) async {
    final choice = await showDialog<String>(
      context: context,
      builder: (c) => SimpleDialog(title: const Text('Delete message'), children: [
        SimpleDialogOption(onPressed: () => Navigator.pop(c, 'me'), child: const Text('Delete for me')),
        if (!_channel && m.fromMe) SimpleDialogOption(onPressed: () => Navigator.pop(c, 'all'), child: const Text('Delete for everyone')),
        SimpleDialogOption(onPressed: () => Navigator.pop(c), child: const Text('Cancel')),
      ]),
    );
    if (choice == null) return;
    await _api.chatDelete(widget.app, _cid, _chatId, m.id, forEveryone: choice == 'all');
    await _load();
  }

  Future<void> _forward(ChatMessage m) async {
    final targets = widget.others.where((c) => c.chatId != _chatId && !c.isChannel).toList();
    if (targets.isEmpty) return _say('You have no other chats to forward to.');
    final to = await showDialog<ChatSummary>(
      context: context,
      builder: (c) => SimpleDialog(title: const Text('Forward to'), children: [
        for (final t in targets.take(40)) SimpleDialogOption(onPressed: () => Navigator.pop(c, t), child: Text(t.name)),
      ]),
    );
    if (to == null) return;
    await _api.chatForward(widget.app, _cid, _chatId, m.id, to.chatId);
    _say('Forwarded to ${to.name}.');
  }

  Future<void> _showText(String title, String body) => showDialog<void>(
    context: context,
    builder: (c) => AlertDialog(
      title: Text(title),
      content: SingleChildScrollView(child: SelectableText(body)),
      actions: [TextButton(onPressed: () => Navigator.pop(c), child: const Text('Close'))],
    ),
  );

  Future<void> _assist(String mode) async {
    try {
      final r = await _api.chatAssist(widget.app, _cid, _chatId, mode);
      if (!mounted) return;
      if (mode == 'suggest' && r.suggestions.isNotEmpty) {
        final pick = await showModalBottomSheet<String>(
          context: context,
          builder: (c) => SafeArea(child: Column(mainAxisSize: MainAxisSize.min, children: [for (final s in r.suggestions) ListTile(title: Text(s), onTap: () => Navigator.pop(c, s))])),
        );
        if (pick != null) _text.text = pick;
      } else {
        await _showText(mode == 'summary' ? 'Summary' : 'Suggestions', r.text ?? 'Nothing to show.');
      }
    } catch (e) {
      _say(errorText(e));
    }
  }

  Future<void> _prefs({bool? pinned, bool? archived, int? mute}) async {
    try {
      await _api.chatPrefs(widget.app, _cid, _chatId, pinned: pinned, archived: archived, muteHours: mute);
      if (!mounted) return;
      setState(() {
        _pinned = pinned ?? _pinned;
        _archived = archived ?? _archived;
      });
      _say('Done.');
    } catch (e) {
      _say(errorText(e));
    }
  }

  Future<void> _confirm(String title, Future<void> Function() action, {bool pop = false}) async {
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: Text(title),
        actions: [TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Cancel')), FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('Yes'))],
      ),
    );
    if (ok != true) return;
    try {
      await action();
      if (!mounted) return;
      _say('Done.');
      if (pop) Navigator.of(context).pop();
      await _load();
    } catch (e) {
      _say(errorText(e));
    }
  }

  Future<void> _menu(String v) async {
    switch (v) {
      case 'group':
        await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => GroupInfoScreen(app: widget.app, connectionId: _cid, chat: widget.chat)));
      case 'pin':
        await _prefs(pinned: !_pinned);
      case 'archive':
        await _prefs(archived: !_archived);
      case 'mute8':
        await _prefs(mute: 8);
      case 'mute168':
        await _prefs(mute: 24 * 7);
      case 'unmute':
        await _prefs(mute: 0);
      case 'summary':
        await _assist('summary');
      case 'suggest':
        await _assist('suggest');
      case 'earlier':
        await _confirm('Load earlier messages?', () => _api.chatLoadEarlier(_cid, _chatId, _messages?.firstOrNull?.id));
      case 'disappear':
        await _confirm('Make new messages disappear after 24 hours?', () => _api.chatDisappearing(_cid, _chatId, 86400));
      case 'appear':
        await _confirm('Turn off disappearing messages?', () => _api.chatDisappearing(_cid, _chatId, 0));
      case 'block':
        await _confirm('Block this contact?', () => _api.chatBlock(_cid, _chatId, true), pop: true);
      case 'clear':
        await _confirm('Clear this chat from WhatsApp?', () => _api.chatClear(_cid, _chatId));
      case 'web':
        await ref.read(linkOpenerProvider)('$webUrl/apps/$_appPath');
    }
  }

  String get _appPath => widget.app;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final messages = _messages;
    return Scaffold(
      appBar: AppBar(
        title: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text(widget.chat.name, overflow: TextOverflow.ellipsis),
          if (_presence.isNotEmpty) Text(_presence, style: const TextStyle(fontSize: 12)),
        ]),
        actions: [
          PopupMenuButton<String>(
            onSelected: _menu,
            itemBuilder: (_) => [
              if (widget.chat.isGroup) const PopupMenuItem(value: 'group', child: Text('Group info')),
              PopupMenuItem(value: 'pin', child: Text(_pinned ? 'Unpin chat' : 'Pin chat')),
              PopupMenuItem(value: 'archive', child: Text(_archived ? 'Unarchive chat' : 'Archive chat')),
              const PopupMenuItem(value: 'mute8', child: Text('Mute for 8 hours')),
              const PopupMenuItem(value: 'mute168', child: Text('Mute for a week')),
              const PopupMenuItem(value: 'unmute', child: Text('Unmute')),
              const PopupMenuItem(value: 'summary', child: Text('Summarise this chat')),
              if (!_channel) const PopupMenuItem(value: 'suggest', child: Text('Suggest a reply')),
              if (!_wa) const PopupMenuItem(value: 'earlier', child: Text('Load earlier messages')),
              if (_wa) const PopupMenuItem(value: 'disappear', child: Text('Disappearing messages: 24 hours')),
              if (_wa) const PopupMenuItem(value: 'appear', child: Text('Disappearing messages: off')),
              if (_wa && !widget.chat.isGroup) const PopupMenuItem(value: 'block', child: Text('Block contact')),
              if (_wa) const PopupMenuItem(value: 'clear', child: Text('Clear chat')),
              const PopupMenuItem(value: 'web', child: Text('Open in browser')),
            ],
          ),
        ],
      ),
      body: Column(children: [
        Expanded(
          child: messages == null
              ? Center(child: _error != null ? Padding(padding: const EdgeInsets.all(24), child: Text(_error!)) : const CircularProgressIndicator())
              : messages.isEmpty
                  ? const Center(child: Text('No messages yet.'))
                  : Stack(children: [
                      ListView.builder(
                        controller: _scroll,
                        reverse: true,
                        padding: const EdgeInsets.all(12),
                        itemCount: messages.length,
                        itemBuilder: (_, i) {
                          final m = messages[messages.length - 1 - i];
                          final row = SwipeToReply(key: ValueKey(m.id), onReply: _channel || m.deleted || m.id.isEmpty ? null : () => _reply(m), child: _bubble(m, scheme));
                          if (m.id != _found) return row;
                          return ColoredBox(key: _foundKey, color: scheme.primary.withValues(alpha: 0.12), child: row);
                        },
                      ),
                      if (_away)
                        Positioned(
                          right: 12,
                          bottom: 8,
                          child: Badge(isLabelVisible: _unseen > 0, label: Text('$_unseen'), child: FloatingActionButton.small(tooltip: 'Jump to latest', onPressed: _toBottom, child: const Icon(Icons.keyboard_double_arrow_down))),
                        ),
                    ]),
        ),
        if (_replyTo != null || _editing != null)
          Container(
            color: scheme.surfaceContainerHighest,
            padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 6),
            child: Row(children: [
              Icon(_editing != null ? Icons.edit : Icons.reply, size: 18),
              const SizedBox(width: 8),
              Expanded(child: Text(_editing != null ? 'Editing message' : 'Replying: ${(_replyTo!.text.isEmpty ? '(media)' : _replyTo!.text)}', maxLines: 1, overflow: TextOverflow.ellipsis)),
              IconButton(
                tooltip: 'Cancel',
                icon: const Icon(Icons.close, size: 18),
                onPressed: () => setState(() {
                  if (_editing != null) _text.clear();
                  _replyTo = null;
                  _editing = null;
                }),
              ),
            ]),
          ),
        if (_channel)
          SafeArea(top: false, child: Padding(padding: const EdgeInsets.all(12), child: Text('This is a channel. You can read its posts here but not reply.', textAlign: TextAlign.center, style: TextStyle(fontSize: 12, color: scheme.onSurfaceVariant))))
        else SafeArea(
          top: false,
          child: Padding(
            padding: const EdgeInsets.fromLTRB(4, 6, 10, 8),
            child: Row(children: [
              IconButton(tooltip: 'Attach a file', onPressed: _sending || _editing != null ? null : _attach, icon: const Icon(Icons.attach_file)),
              Expanded(
                child: TextField(
                  controller: _text,
                  minLines: 1,
                  maxLines: 4,
                  textInputAction: TextInputAction.send,
                  onChanged: _onTyping,
                  onSubmitted: (_) => _send(),
                  decoration: InputDecoration(hintText: 'Write a message…', isDense: true, border: OutlineInputBorder(borderRadius: BorderRadius.circular(24))),
                ),
              ),
              const SizedBox(width: 8),
              IconButton.filled(onPressed: _sending ? null : _send, icon: Icon(_editing != null ? Icons.check : Icons.send), tooltip: 'Send'),
            ]),
          ),
        ),
      ]),
    );
  }

  Widget _bubble(ChatMessage m, ColorScheme scheme) {
    final muted = TextStyle(fontSize: 10, color: scheme.onSurfaceVariant);
    return Align(
      alignment: m.fromMe ? Alignment.centerRight : Alignment.centerLeft,
      child: GestureDetector(
        onLongPress: () => _messageMenu(m),
        child: Container(
          margin: const EdgeInsets.symmetric(vertical: 3),
          padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
          constraints: BoxConstraints(maxWidth: MediaQuery.of(context).size.width * 0.78),
          decoration: BoxDecoration(color: m.fromMe ? scheme.primaryContainer : scheme.surfaceContainerHighest, borderRadius: BorderRadius.circular(16)),
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            if (!m.fromMe && widget.chat.isGroup && m.sender != null) Text(m.sender!, style: TextStyle(fontSize: 11, fontWeight: FontWeight.w700, color: scheme.primary)),
            if (m.quotedText != null && m.quotedText!.isNotEmpty)
              InkWell(
                onTap: m.quotedId == null ? null : () => _showQuoted(m.quotedId!),
                child: Container(
                  margin: const EdgeInsets.only(bottom: 4),
                  padding: const EdgeInsets.only(left: 8),
                  decoration: BoxDecoration(border: Border(left: BorderSide(color: scheme.primary, width: 3))),
                  child: Text(m.quotedText!, maxLines: 2, overflow: TextOverflow.ellipsis, style: muted),
                ),
              ),
            if (m.hasMedia) _MediaView(app: widget.app, connectionId: _cid, chatId: _chatId, message: m),
            if (m.location != null && !m.deleted) LocationCard(location: m.location!, onTap: () => ref.read(linkOpenerProvider)(mapsUrl(m.location!))),
            if (m.deleted)
              Text('This message was deleted', style: TextStyle(fontStyle: FontStyle.italic, color: scheme.onSurfaceVariant))
            else if (m.text.isNotEmpty && !(m.location != null && m.text.startsWith('📍')))
              Text(m.text)
            else if (!m.hasMedia && m.location == null)
              const Text('(empty)'),
            if (m.reactions.isNotEmpty)
              Padding(
                padding: const EdgeInsets.only(top: 4),
                child: Wrap(spacing: 4, children: [for (final r in m.reactions) Text('${r.emoji}${r.count > 1 ? ' ${r.count}' : ''}', style: const TextStyle(fontSize: 13))]),
              ),
            Row(mainAxisSize: MainAxisSize.min, children: [
              Text('${m.starred ? '★ ' : ''}${m.at == null ? '' : TimeOfDay.fromDateTime(m.at!).format(context)}${m.edited ? ' · edited' : ''}', style: muted),
              if (m.fromMe && m.status != null) Padding(padding: const EdgeInsets.only(left: 4), child: MessageTicks(m.status)),
            ]),
          ]),
        ),
      ),
    );
  }
}

/// A photo or sticker shown in place; any other file (voice note, video, document) downloads and opens when tapped.
class _MediaView extends ConsumerStatefulWidget {
  const _MediaView({required this.app, required this.connectionId, required this.chatId, required this.message});
  final String app, connectionId, chatId;
  final ChatMessage message;
  @override
  ConsumerState<_MediaView> createState() => _MediaViewState();
}

class _MediaViewState extends ConsumerState<_MediaView> {
  Future<List<int>>? _image;
  bool _busy = false;

  bool get _isImage =>
      const {'image', 'photo', 'sticker'}.contains(widget.message.mediaKind) ||
      (widget.message.mediaKind == 'document' && const {'image/jpeg', 'image/png', 'image/gif', 'image/webp'}.contains(widget.message.mimeType));

  @override
  void initState() {
    super.initState();
    if (_isImage) _image = ref.read(apiProvider).chatMedia(widget.app, widget.connectionId, widget.chatId, widget.message.id);
  }

  Future<void> _open() async {
    final m = widget.message;
    setState(() => _busy = true);
    try {
      final bytes = await ref.read(apiProvider).chatMedia(widget.app, widget.connectionId, widget.chatId, m.id);
      final err = await ref.read(fileOpenerProvider)(m.fileName ?? (m.voiceNote ? 'voice-message.ogg' : 'file'), bytes);
      if (err != null && mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(err)));
    } catch (e) {
      if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(errorText(e))));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  void _view(Uint8List bytes) => Navigator.of(context).push(MaterialPageRoute<void>(fullscreenDialog: true, builder: (_) => PhotoViewer(bytes: bytes, onOpenElsewhere: _open)));

  Widget _chip() {
    final m = widget.message;
    return InkWell(
      onTap: _busy ? null : _open,
      child: Row(mainAxisSize: MainAxisSize.min, children: [
        _busy
            ? const SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2))
            : Icon(m.voiceNote ? Icons.mic : m.mediaKind == 'video' ? Icons.videocam_outlined : Icons.attach_file, size: 18),
        const SizedBox(width: 6),
        Flexible(child: Text(m.fileName ?? (m.voiceNote ? 'Voice message' : m.mediaKind ?? 'File'))),
      ]),
    );
  }

  @override
  Widget build(BuildContext context) {
    if (!_isImage) return _chip();
    return FutureBuilder<List<int>>(
      future: _image,
      builder: (context, snap) {
        if (snap.connectionState != ConnectionState.done) return const SizedBox(height: 60, child: Center(child: CircularProgressIndicator(strokeWidth: 2)));
        if (snap.hasError) return _chip();
        final bytes = Uint8List.fromList(snap.data!);
        return InkWell(
          onTap: () => _view(bytes),
          child: ClipRRect(
            borderRadius: BorderRadius.circular(8),
            child: Image.memory(bytes, height: 200, fit: BoxFit.cover, errorBuilder: (_, _, _) => _chip()),
          ),
        );
      },
    );
  }
}

/// Members of a group, and (on WhatsApp) the changes an admin can make.
class GroupInfoScreen extends ConsumerStatefulWidget {
  const GroupInfoScreen({super.key, required this.app, required this.connectionId, required this.chat});
  final String app, connectionId;
  final ChatSummary chat;
  @override
  ConsumerState<GroupInfoScreen> createState() => _GroupInfoScreenState();
}

class _GroupInfoScreenState extends ConsumerState<GroupInfoScreen> {
  late Future<GroupInfo> _info = ref.read(apiProvider).chatGroup(widget.app, widget.connectionId, widget.chat.chatId);

  Future<void> _act(String action, {String? text, List<String>? people, String? done}) async {
    try {
      final link = await ref.read(apiProvider).chatGroupAction(widget.connectionId, widget.chat.chatId, action, text: text, people: people);
      if (!mounted) return;
      if (link != null) {
        await showDialog<void>(context: context, builder: (c) => AlertDialog(title: const Text('Invite link'), content: SelectableText(link), actions: [TextButton(onPressed: () => Navigator.pop(c), child: const Text('Close'))]));
      } else {
        ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(done ?? 'Done.')));
      }
      if (action == 'leave') {
        Navigator.of(context).pop();
      } else {
        setState(() => _info = ref.read(apiProvider).chatGroup(widget.app, widget.connectionId, widget.chat.chatId));
      }
    } catch (e) {
      if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(errorText(e))));
    }
  }

  Future<void> _ask(String title, String action, String initial) async {
    final c = TextEditingController(text: initial);
    final ok = await showDialog<bool>(
      context: context,
      builder: (d) => AlertDialog(
        title: Text(title),
        content: TextField(controller: c, autofocus: true),
        actions: [TextButton(onPressed: () => Navigator.pop(d, false), child: const Text('Cancel')), FilledButton(onPressed: () => Navigator.pop(d, true), child: const Text('Save'))],
      ),
    );
    if (ok == true) await _act(action, text: c.text.trim());
  }

  @override
  Widget build(BuildContext context) {
    final wa = widget.app == 'whatsapp';
    return Scaffold(
      appBar: AppBar(title: const Text('Group info')),
      body: FutureBuilder<GroupInfo>(
        future: _info,
        builder: (context, snap) {
          if (snap.connectionState != ConnectionState.done) return const Center(child: CircularProgressIndicator());
          if (snap.hasError) return Center(child: Padding(padding: const EdgeInsets.all(16), child: Text(errorText(snap.error!))));
          final g = snap.data!;
          return ListView(children: [
            ListTile(title: Text(g.subject, style: Theme.of(context).textTheme.titleLarge), subtitle: Text(g.description ?? 'No description'), trailing: wa ? IconButton(tooltip: 'Rename', icon: const Icon(Icons.edit_outlined), onPressed: () => _ask('Group name', 'rename', g.subject)) : null),
            if (wa) ...[
              ListTile(leading: const Icon(Icons.notes), title: const Text('Change description'), onTap: () => _ask('Description', 'description', g.description ?? '')),
              ListTile(leading: const Icon(Icons.link), title: const Text('Invite link'), onTap: () => _act('invite')),
              ListTile(leading: const Icon(Icons.logout), title: const Text('Leave group'), onTap: () => _act('leave')),
            ],
            const Divider(),
            Padding(padding: const EdgeInsets.fromLTRB(16, 8, 16, 0), child: Text('${g.members.length} members', style: Theme.of(context).textTheme.labelLarge)),
            for (final m in g.members)
              ListTile(
                leading: const CircleAvatar(child: Icon(Icons.person)),
                title: Text(m.isMe ? '${m.name} (you)' : m.name),
                subtitle: m.isAdmin ? const Text('Admin') : null,
                trailing: wa && !m.isMe
                    ? PopupMenuButton<String>(
                        onSelected: (v) => _act(v, people: [m.id]),
                        itemBuilder: (_) => [PopupMenuItem(value: m.isAdmin ? 'demote' : 'promote', child: Text(m.isAdmin ? 'Remove as admin' : 'Make admin')), const PopupMenuItem(value: 'remove', child: Text('Remove from group'))],
                      )
                    : null,
              ),
          ]);
        },
      ),
    );
  }
}
