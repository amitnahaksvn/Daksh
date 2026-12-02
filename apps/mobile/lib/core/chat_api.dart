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

  /// The bytes of a photo, voice note, video or document in a chat.
  Future<List<int>> chatMedia(String app, String cid, String chat, String mid) =>
      getBytes(app == 'whatsapp' ? '/api/integrations/whatsapp/$cid/media/${_e(mid)}' : '/api/integrations/telegram/$cid/media/${_e(chat)}/${_e(mid)}');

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

class PendingReply {
  PendingReply(this.id, this.chatId, this.chatName, this.text);
  factory PendingReply.fromJson(Map<String, dynamic> j) => PendingReply(j['id'] as String, (j['chatId'] as String?) ?? '', j['chatName'] as String?, (j['text'] as String?) ?? '');
  final String id, chatId, text;
  final String? chatName;
}

class WaInsight {
  WaInsight(this.id, this.chatName, this.kind, this.text, this.value, this.dueAt, this.done);
  factory WaInsight.fromJson(Map<String, dynamic> j) => WaInsight(
    j['id'] as String,
    j['chatName'] as String?,
    (j['kind'] as String?) ?? '',
    (j['text'] as String?) ?? '',
    j['value'] as String?,
    DateTime.tryParse((j['dueAt'] as String?) ?? '')?.toLocal(),
    j['done'] == true,
  );
  final String id, kind, text;
  final String? chatName, value;
  final DateTime? dueAt;
  final bool done;
}

class WaRule {
  WaRule(this.id, this.name, this.enabled, this.trigger, this.keyword);
  factory WaRule.fromJson(Map<String, dynamic> j) => WaRule(j['id'] as String, (j['name'] as String?) ?? '', j['enabled'] == true, (j['trigger'] as String?) ?? '', j['keyword'] as String?);
  final String id, name, trigger;
  final bool enabled;
  final String? keyword;
}

/// The switches that matter day to day; every other WhatsApp setting is edited on the web.
class WaAssistantSettings {
  WaAssistantSettings(this.paused, this.autoReply, this.requireApproval, this.inGroups);
  final bool paused, autoReply, requireApproval, inGroups;
}

/// The WhatsApp assistant: replies waiting for your approval, what it noticed, automation rules and the main switches.
extension WhatsAppAssistantApi on DakshApi {
  static String _b(String cid) => '/api/integrations/whatsapp/$cid';
  static String _e(String s) => Uri.encodeComponent(s);

  Future<List<PendingReply>> waPendingReplies(String cid) async => [
    for (final r in (await _send('GET', '${_b(cid)}/pending-replies') as List).cast<Map<String, dynamic>>()) PendingReply.fromJson(r),
  ];
  Future<void> waApproveReply(String cid, String id) => _send('POST', '${_b(cid)}/pending-replies/${_e(id)}/approve');
  Future<void> waDiscardReply(String cid, String id) => _send('DELETE', '${_b(cid)}/pending-replies/${_e(id)}');

  Future<List<WaInsight>> waInsights(String cid) async => [
    for (final i in (await _send('GET', '${_b(cid)}/insights') as List).cast<Map<String, dynamic>>()) WaInsight.fromJson(i),
  ];
  Future<void> waToggleInsight(String cid, String id) => _send('POST', '${_b(cid)}/insights/${_e(id)}/toggle-done');
  Future<void> waDeleteInsight(String cid, String id) => _send('DELETE', '${_b(cid)}/insights/${_e(id)}');

  Future<List<WaRule>> waRules(String cid) async => [
    for (final r in (await _send('GET', '${_b(cid)}/automation-rules') as List).cast<Map<String, dynamic>>()) WaRule.fromJson(r),
  ];
  Future<void> waSetRuleEnabled(String cid, String id, bool on) => _send('PUT', '${_b(cid)}/automation-rules/${_e(id)}', {'enabled': on});
  Future<void> waDeleteRule(String cid, String id) => _send('DELETE', '${_b(cid)}/automation-rules/${_e(id)}');

  Future<WaAssistantSettings> waSettings(String cid) async {
    final j = await _send('GET', '${_b(cid)}/full-settings') as Map<String, dynamic>;
    final g = (j['general'] as Map<String, dynamic>?) ?? const {}, a = (j['autoReply'] as Map<String, dynamic>?) ?? const {};
    return WaAssistantSettings(g['paused'] == true, a['enabled'] == true, a['requireApproval'] == true, a['inGroups'] == true);
  }

  Future<void> waSaveSettings(String cid, {bool? paused, bool? autoReply, bool? requireApproval, bool? inGroups}) => _send('PATCH', '${_b(cid)}/full-settings', {
    if (paused != null) 'general': {'paused': paused},
    if (autoReply != null || requireApproval != null || inGroups != null)
      'autoReply': {if (autoReply != null) 'enabled': autoReply, if (requireApproval != null) 'requireApproval': requireApproval, if (inGroups != null) 'inGroups': inGroups},
  });
}
