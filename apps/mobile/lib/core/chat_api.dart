part of 'api_client.dart';

class GroupMember {
  GroupMember(this.id, this.name, this.isAdmin, this.isMe);
  final String id, name;
  final bool isAdmin, isMe;
}

class GroupInfo {
  GroupInfo(this.subject, this.description, this.members);
  factory GroupInfo.fromJson(Map<String, dynamic> j) => GroupInfo(
    (j['subject'] as String?) ?? '',
    j['description'] as String?,
    [
      for (final m in ((j['members'] as List?) ?? const []).cast<Map<String, dynamic>>())
        GroupMember(m['id'] as String, (m['name'] as String?) ?? (m['id'] as String), m['isAdmin'] == true, m['isMe'] == true),
    ],
  );
  final String subject;
  final String? description;
  final List<GroupMember> members;
}

class ChatHit {
  ChatHit(this.messageId, this.chatId, this.chatName, this.fromMe, this.text, this.at);
  factory ChatHit.fromJson(Map<String, dynamic> j) => ChatHit(
    j['messageId'] as String,
    j['chatId'] as String,
    j['chatName'] as String?,
    j['fromMe'] == true,
    (j['text'] as String?) ?? '',
    DateTime.tryParse((j['timestamp'] as String?) ?? '')?.toLocal(),
  );
  final String messageId, chatId, text;
  final String? chatName;
  final bool fromMe;
  final DateTime? at;
}

/// Everything in a WhatsApp or Telegram chat beyond reading and sending text. The two apps share most of it; only the paths differ.
extension ChatApi on DakshApi {
  static String _e(String s) => Uri.encodeComponent(s);
  static String _chat(String app, String cid, String chat) => '/api/integrations/$app/$cid/chats/${_e(chat)}';
  // WhatsApp keeps message actions off the chat path; Telegram nests them under the chat.
  static String _msg(String app, String cid, String chat, String mid) =>
      app == 'whatsapp' ? '/api/integrations/whatsapp/$cid/messages/${_e(mid)}' : '${_chat(app, cid, chat)}/messages/${_e(mid)}';

  Future<void> chatMarkRead(String app, String cid, String chat) => _send('POST', '${_chat(app, cid, chat)}/read');

  /// A short line such as "typing…" or "online"; empty when nothing is known.
  Future<String> chatPresence(String app, String cid, String chat) async {
    final j = await _send('GET', '${_chat(app, cid, chat)}/presence') as Map<String, dynamic>?;
    switch (j?['state']) {
      case 'typing':
      case 'composing':
        return 'typing…';
      case 'recording':
        return 'recording…';
      case 'online':
      case 'available':
        return 'online';
      default:
        return '';
    }
  }

  /// Tells the other side you are typing. Failures are ignored on purpose: this is a nicety.
  Future<void> chatTyping(String app, String cid, String chat, bool typing) async {
    try {
      if (app == 'telegram') {
        await _send('POST', '${_chat(app, cid, chat)}/typing', {'typing': typing});
      } else {
        await _send('POST', '${_chat(app, cid, chat)}/presence', {'state': typing ? 'composing' : 'paused'});
      }
    } catch (_) {}
  }

  Future<void> chatEdit(String app, String cid, String chat, String mid, String text) => _send('POST', '${_msg(app, cid, chat, mid)}/edit', {'text': text});
  Future<void> chatDelete(String app, String cid, String chat, String mid, {required bool forEveryone}) => _send('POST', '${_msg(app, cid, chat, mid)}/delete', {'forEveryone': forEveryone});
  Future<void> chatForward(String app, String cid, String chat, String mid, String toChatId) => _send('POST', '${_msg(app, cid, chat, mid)}/forward', {'toChatId': toChatId});
  Future<void> chatStar(String app, String cid, String chat, String mid, bool starred) => _send('POST', '${_msg(app, cid, chat, mid)}/star', {'starred': starred});
  Future<void> chatReact(String app, String cid, String chat, String mid, String emoji) => _send('POST', '${_msg(app, cid, chat, mid)}/react', {'emoji': emoji});

  /// Pin, archive or mute. [muteHours] 0 un-mutes; null leaves it alone.
  Future<void> chatPrefs(String app, String cid, String chat, {bool? pinned, bool? archived, int? muteHours}) =>
      _send('PUT', '${_chat(app, cid, chat)}/prefs', {
        if (pinned != null) 'pinned': pinned,
        if (archived != null) 'archived': archived,
        if (muteHours != null) 'muteHours': muteHours,
      });

  Future<GroupInfo> chatGroup(String app, String cid, String chat) async => GroupInfo.fromJson(await _send('GET', '${_chat(app, cid, chat)}/group') as Map<String, dynamic>);

  /// WhatsApp group changes: rename, description, invite, leave, add, remove, promote, demote. Returns the invite link for `invite`.
  Future<String?> chatGroupAction(String cid, String chat, String action, {String? text, List<String>? people}) async {
    final j = await _send('POST', '${_chat('whatsapp', cid, chat)}/group-action', {'action': action, 'text': text, 'participants': people}) as Map<String, dynamic>?;
    return j?['link'] as String?;
  }

  Future<void> chatDisappearing(String cid, String chat, int seconds) => _send('POST', '${_chat('whatsapp', cid, chat)}/disappearing', {'seconds': seconds});
  Future<void> chatBlock(String cid, String chat, bool blocked) => _send('POST', '${_chat('whatsapp', cid, chat)}/block', {'blocked': blocked});
  Future<void> chatClear(String cid, String chat) => _send('POST', '${_chat('whatsapp', cid, chat)}/clear');

  /// Telegram only: fetches older messages from before [beforeId].
  Future<void> chatLoadEarlier(String cid, String chat, String? beforeId) => _send('POST', '${_chat('telegram', cid, chat)}/history', {'beforeId': beforeId});

  Future<List<ChatHit>> chatSearch(String app, String cid, String q) async => [
    for (final h in (await _send('GET', '/api/integrations/$app/$cid/search?q=${_e(q)}') as List).cast<Map<String, dynamic>>()) ChatHit.fromJson(h),
  ];

  /// Starts a WhatsApp conversation with a number (digits with country code).
  Future<void> whatsappSendNew(String cid, String to, String text) => _send('POST', '/api/integrations/whatsapp/$cid/send', {'to': to, 'text': text});

  /// summary, suggest or translate. Suggest returns a few replies; the others return text.
  Future<({String? text, List<String> suggestions})> chatAssist(String app, String cid, String chat, String mode, {String? messageId, String? language}) async {
    final j = await _send('POST', '/api/integrations/ai/chat-assist', {
      'channel': app, 'connectionId': cid, 'chatId': chat, 'mode': mode,
      if (messageId != null) 'messageId': messageId,
      if (language != null) 'language': language,
    }) as Map<String, dynamic>;
    return (text: j['text'] as String?, suggestions: ((j['suggestions'] as List?) ?? const []).cast<String>());
  }

  /// Sends a picture, video, voice note or document (up to 14 MB).
  Future<void> chatSendFile(String app, String cid, String chat, {required List<int> bytes, required String fileName, String? caption, String? replyToId, bool voiceNote = false}) =>
      _sendFile('${_chat(app, cid, chat)}/media', bytes, fileName, {
        if (caption != null && caption.isNotEmpty) 'caption': caption,
        if (replyToId != null) (app == 'whatsapp' ? 'quotedMessageId' : 'replyToId'): replyToId,
        if (voiceNote) 'voiceNote': 'true',
      });
}
