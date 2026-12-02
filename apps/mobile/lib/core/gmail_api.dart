part of 'api_client.dart';

/// A file chosen to go with an email.
class OutFile {
  OutFile(this.name, this.bytes);
  final String name;
  final List<int> bytes;

  static const _types = {
    'pdf': 'application/pdf', 'png': 'image/png', 'jpg': 'image/jpeg', 'jpeg': 'image/jpeg', 'gif': 'image/gif', 'webp': 'image/webp',
    'txt': 'text/plain', 'csv': 'text/csv', 'doc': 'application/msword', 'zip': 'application/zip',
    'docx': 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
    'xlsx': 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
    'pptx': 'application/vnd.openxmlformats-officedocument.presentationml.presentation',
  };

  Map<String, String> toJson() => {
    'fileName': name,
    'mimeType': _types[name.split('.').last.toLowerCase()] ?? 'application/octet-stream',
    'data': base64Encode(bytes),
  };
}

List<Map<String, String>> _files(List<OutFile> f) => [for (final x in f) x.toJson()];

/// A Gmail label (Inbox, Starred, or one the person made).
class GmailLabel {
  GmailLabel(this.id, this.name, this.system);
  factory GmailLabel.fromJson(Map<String, dynamic> j) => GmailLabel(
    j['id'] as String,
    (j['name'] as String?) ?? (j['id'] as String),
    j['type'] == 'system',
  );
  final String id, name;
  final bool system;
}

/// One message inside a conversation.
class ThreadMessage {
  ThreadMessage({
    required this.id,
    required this.from,
    required this.to,
    required this.cc,
    required this.subject,
    required this.date,
    required this.text,
    required this.labels,
    required this.attachments,
  });
  factory ThreadMessage.fromJson(Map<String, dynamic> j) => ThreadMessage(
    id: (j['id'] ?? j['Id']) as String,
    from: (j['from'] as String?) ?? '',
    to: (j['to'] as String?) ?? '',
    cc: (j['cc'] as String?) ?? '',
    subject: (j['subject'] as String?) ?? '(no subject)',
    date: DateTime.tryParse((j['date'] as String?) ?? '')?.toLocal(),
    text: (j['text'] as String?) ?? '',
    labels: ((j['labels'] as List?) ?? const []).cast<String>(),
    attachments: (j['attachments'] as num?)?.toInt() ?? 0,
  );
  final String id, from, to, cc, subject, text;
  final DateTime? date;
  final List<String> labels;
  final int attachments;
  bool get unread => labels.contains('UNREAD');
  bool get starred => labels.contains('STARRED');
}

class MailAttachment {
  MailAttachment(this.id, this.fileName, this.mimeType, this.size, this.blocked, this.reason);
  factory MailAttachment.fromJson(Map<String, dynamic> j) => MailAttachment(
    (j['attachmentId'] ?? j['AttachmentId']) as String,
    (j['fileName'] as String?) ?? 'attachment',
    (j['mimeType'] ?? j['MimeType'] ?? '') as String,
    ((j['size'] ?? j['Size']) as num?)?.toInt() ?? 0,
    j['blocked'] == true,
    j['reason'] as String?,
  );
  final String id, fileName, mimeType;
  final int size;
  final bool blocked;
  final String? reason;
}

class MailDraft {
  MailDraft(this.id, this.to, this.cc, this.subject, this.body);
  factory MailDraft.fromJson(Map<String, dynamic> j) => MailDraft(
    j['id'] as String,
    (j['to'] as String?) ?? '',
    (j['cc'] as String?) ?? '',
    (j['subject'] as String?) ?? '',
    (j['body'] as String?) ?? '',
  );
  final String id, to, cc, subject, body;
}

class SavedSearch {
  SavedSearch(this.id, this.name, this.query);
  factory SavedSearch.fromJson(Map<String, dynamic> j) => SavedSearch(
    (j['id'] ?? j['Id']) as String,
    ((j['name'] ?? j['Name']) as String?) ?? '',
    ((j['query'] ?? j['Query']) as String?) ?? '',
  );
  final String id, name, query;
}

/// Everything the Gmail app does that the inbox list does not: conversations, actions, labels, drafts, searches and the vacation reply.
extension GmailApi on DakshApi {
  static const _base = '/api/integrations/gmail';
  static String _e(String s) => Uri.encodeComponent(s);

  Future<MailThread> gmailThread(String threadId) async {
    final j = await _send('GET', '$_base/threads/${_e(threadId)}') as Map<String, dynamic>;
    return MailThread(threadId, [for (final m in (j['messages'] as List).cast<Map<String, dynamic>>()) ThreadMessage.fromJson(m)]);
  }

  /// archive, unarchive, read, unread, star, unstar, important, unimportant, trash or untrash.
  Future<void> gmailAction(String messageId, String action) => _send('POST', '$_base/messages/${_e(messageId)}/actions/$action');

  Future<void> gmailDeleteForever(String messageId) => _send('DELETE', '$_base/messages/${_e(messageId)}?confirm=true');

  Future<void> gmailModifyLabels(String messageId, {List<String> add = const [], List<String> remove = const []}) =>
      _send('POST', '$_base/messages/${_e(messageId)}/labels', {'add': add, 'remove': remove});

  Future<List<GmailLabel>> gmailLabels() async => [
    for (final l in ((await _send('GET', '$_base/labels') as Map<String, dynamic>)['labels'] as List).cast<Map<String, dynamic>>()) GmailLabel.fromJson(l),
  ];

  Future<void> gmailCreateLabel(String name) => _send('POST', '$_base/labels', {'name': name});
  Future<void> gmailDeleteLabel(String id) => _send('DELETE', '$_base/labels/${_e(id)}');

  /// Sends a reply, or saves it as a draft when [send] is false. Returns the draft id for a draft.
  Future<String?> gmailReply(String messageId, String body, {bool replyAll = false, bool send = true, List<OutFile> attachments = const []}) async {
    final j = await _send('POST', '$_base/messages/${_e(messageId)}/reply', {'body': body, 'replyAll': replyAll, 'send': send, if (attachments.isNotEmpty) 'attachments': _files(attachments)}) as Map<String, dynamic>?;
    return j?['draftId'] as String?;
  }

  /// Forwards a message. With [includeAttachments] the original's safe attachments go along; the result lists any that were left out.
  Future<List<String>> gmailForward(String messageId, String to, String note, {bool includeAttachments = false, List<OutFile> attachments = const []}) async {
    final j = await _send('POST', '$_base/messages/${_e(messageId)}/forward', {
      'to': to, 'note': note, if (includeAttachments) 'includeAttachments': true, if (attachments.isNotEmpty) 'attachments': _files(attachments),
    }) as Map<String, dynamic>?;
    return ((j?['skipped'] as List?) ?? const []).cast<String>();
  }

  Future<void> gmailSend(String to, String subject, String body, {List<OutFile> attachments = const []}) =>
      _send('POST', '$_base/messages', {'to': to, 'subject': subject, 'body': body, if (attachments.isNotEmpty) 'attachments': _files(attachments)});

  Future<List<MailAttachment>> gmailAttachments(String messageId) async => [
    for (final a in ((await _send('GET', '$_base/messages/${_e(messageId)}/attachments') as Map<String, dynamic>)['attachments'] as List).cast<Map<String, dynamic>>()) MailAttachment.fromJson(a),
  ];

  /// The bytes of one attachment (the server refuses unsafe ones).
  Future<List<int>> gmailAttachmentBytes(String messageId, String attachmentId) => getBytes('$_base/messages/${_e(messageId)}/attachments/${_e(attachmentId)}');

  /// Plain-language summary of a long conversation (needs the AI setting on).
  Future<String> gmailSummarise(String threadId) async {
    final j = await _send('POST', '$_base/threads/${_e(threadId)}/summarise') as Map<String, dynamic>;
    return ((j['summary'] ?? j['Summary']) as String?) ?? '';
  }

  /// Asks Daksha to write a reply to the conversation and saves it as a draft; returns the draft text.
  Future<String> gmailReplyDraft(String threadId) async {
    final j = await _send('POST', '$_base/threads/${_e(threadId)}/reply-draft') as Map<String, dynamic>;
    return (j['body'] as String?) ?? '';
  }

  Future<List<MailDraft>> gmailDrafts() async => [
    for (final d in ((await _send('GET', '$_base/drafts') as Map<String, dynamic>)['drafts'] as List).cast<Map<String, dynamic>>()) MailDraft.fromJson(d),
  ];

  Future<void> gmailSaveDraft({String? id, required String to, String cc = '', required String subject, required String body, List<OutFile> attachments = const []}) =>
      _send(id == null ? 'POST' : 'PUT', id == null ? '$_base/drafts' : '$_base/drafts/${_e(id)}', {'to': to, 'cc': cc, 'subject': subject, 'body': body, if (attachments.isNotEmpty) 'attachments': _files(attachments)});

  Future<void> gmailSendDraft(String id) => _send('POST', '$_base/drafts/${_e(id)}/send');
  Future<void> gmailDeleteDraft(String id) => _send('DELETE', '$_base/drafts/${_e(id)}');

  Future<List<SavedSearch>> gmailSavedSearches() async => [
    for (final s in (await _send('GET', '$_base/saved-searches') as List).cast<Map<String, dynamic>>()) SavedSearch.fromJson(s),
  ];

  /// Saves the Gmail search [query] under [name].
  Future<void> gmailSaveSearch(String name, String query) => _send('POST', '$_base/saved-searches', {'name': name, 'criteria': {'raw': query}});
  Future<void> gmailDeleteSearch(String id) => _send('DELETE', '$_base/saved-searches/${_e(id)}');

  Future<void> gmailSaveVacation({required bool on, required String subject, required String body, String? start, String? end, bool contactsOnly = false}) =>
      _send('PUT', '$_base/account-settings/vacation', {
        'enableAutoReply': on, 'subject': subject, 'body': body, 'startDate': start ?? '', 'endDate': end ?? '', 'restrictToContacts': contactsOnly, 'restrictToDomain': false,
      });
}

class MailThread {
  MailThread(this.id, this.messages);
  final String id;
  final List<ThreadMessage> messages;
}

class MailActionItem {
  MailActionItem(this.key, this.kind, this.title, this.due);
  factory MailActionItem.fromJson(Map<String, dynamic> j) => MailActionItem(
    (j['key'] ?? j['Key']) as String,
    ((j['kind'] ?? j['Kind']) as String?) ?? 'task',
    ((j['title'] ?? j['Title']) as String?) ?? '',
    DateTime.tryParse(((j['dueUtc'] ?? j['DueUtc']) as String?) ?? '')?.toLocal(),
  );
  final String key, kind, title;
  final DateTime? due;
}

class MailFollowUp {
  MailFollowUp(this.threadId, this.subject, this.counterparty, this.status, this.due);
  factory MailFollowUp.fromJson(Map<String, dynamic> j) => MailFollowUp(
    j['threadId'] as String,
    (j['subject'] as String?) ?? '(no subject)',
    (j['counterparty'] as String?) ?? '',
    (j['status'] as String?) ?? '',
    DateTime.tryParse((j['dueAtUtc'] as String?) ?? '')?.toLocal(),
  );
  final String threadId, subject, counterparty, status;
  final DateTime? due;
}

class MailAlert {
  MailAlert(this.key, this.title, this.body, this.read);
  factory MailAlert.fromJson(Map<String, dynamic> j) => MailAlert(j['key'] as String, (j['title'] as String?) ?? '', (j['body'] as String?) ?? '', j['read'] == true);
  final String key, title, body;
  final bool read;
}

class MailRule {
  MailRule(this.id, this.name, this.description, this.enabled);
  factory MailRule.fromJson(Map<String, dynamic> j) => MailRule(j['id'] as String, (j['name'] as String?) ?? '', (j['description'] as String?) ?? '', j['enabled'] == true);
  final String id, name, description;
  final bool enabled;
}

class MailFilter {
  MailFilter(this.id, this.summary);
  factory MailFilter.fromJson(Map<String, dynamic> j) {
    final c = (j['criteria'] as Map<String, dynamic>?) ?? const {}, a = (j['action'] as Map<String, dynamic>?) ?? const {};
    String list(Map<String, dynamic> m) => [for (final e in m.entries) if (e.value != null && e.value != '' && e.value != false) '${e.key}: ${e.value is List ? (e.value as List).join(', ') : e.value}'].join(', ');
    return MailFilter(j['id'] as String, 'If ${list(c)} then ${list(a)}');
  }
  final String id, summary;
}

class MailAccount {
  MailAccount(this.id, this.email, this.nickname, this.isDefault, this.enabled, this.status, this.syncStatus, this.lastSuccess);
  factory MailAccount.fromJson(Map<String, dynamic> j) => MailAccount(
    j['id'] as String,
    (j['email'] as String?) ?? '',
    (j['nickname'] as String?) ?? '',
    j['isDefault'] == true,
    j['enabled'] != false,
    (j['status'] as String?) ?? '',
    (j['syncStatus'] as String?) ?? '',
    DateTime.tryParse((j['lastSuccessUtc'] as String?) ?? '')?.toLocal(),
  );
  final String id, email, nickname, status, syncStatus;
  final bool isDefault, enabled;
  final DateTime? lastSuccess;
}

/// The Gmail control centre on the phone: what needs doing, who to chase, rules, alerts, labels, filters and accounts.
extension GmailToolsApi on DakshApi {
  static const _base = '/api/integrations/gmail';
  static String _e(String s) => Uri.encodeComponent(s);

  Future<List<MailActionItem>> gmailActionItems() async => [
    for (final i in ((await _send('GET', '$_base/action-items') as Map<String, dynamic>)['items'] as List).cast<Map<String, dynamic>>()) MailActionItem.fromJson(i),
  ];
  Future<void> gmailActionItemDone(String key) => _send('POST', '$_base/action-items/${_e(key)}/done');

  Future<List<MailFollowUp>> gmailFollowUps() async => [
    for (final i in ((await _send('GET', '$_base/follow-ups') as Map<String, dynamic>)['items'] as List).cast<Map<String, dynamic>>()) MailFollowUp.fromJson(i),
  ];

  /// status: Completed, Ignored, AwaitingMyResponse or AwaitingTheirResponse.
  Future<void> gmailFollowUpStatus(String threadId, String status) => _send('PATCH', '$_base/follow-ups/${_e(threadId)}', {'status': status});

  /// Writes a follow-up message as a draft and returns its text.
  Future<String> gmailFollowUpDraft(String threadId) async => ((await _send('POST', '$_base/follow-ups/${_e(threadId)}/draft') as Map<String, dynamic>)['body'] as String?) ?? '';

  Future<(List<MailAlert>, int)> gmailAlerts() async {
    final j = await _send('GET', '$_base/notifications') as Map<String, dynamic>;
    return ([for (final i in (j['items'] as List).cast<Map<String, dynamic>>()) MailAlert.fromJson(i)], (j['unreadCount'] as num?)?.toInt() ?? 0);
  }

  Future<void> gmailAlertsRead() => _send('POST', '$_base/notifications/read', {'all': true});

  Future<List<MailRule>> gmailRules() async => [
    for (final r in ((await _send('GET', '$_base/rules') as Map<String, dynamic>)['rules'] as List).cast<Map<String, dynamic>>()) MailRule.fromJson(r),
  ];
  Future<void> gmailRuleEnabled(String id, bool on) => _send('POST', '$_base/rules/${_e(id)}/enabled?on=$on');
  Future<void> gmailRuleDelete(String id) => _send('DELETE', '$_base/rules/${_e(id)}');

  Future<List<MailFilter>> gmailFilters() async => [
    for (final f in ((await _send('GET', '$_base/filters') as Map<String, dynamic>)['filters'] as List).cast<Map<String, dynamic>>()) MailFilter.fromJson(f),
  ];
  Future<void> gmailFilterDelete(String id) => _send('DELETE', '$_base/filters/${_e(id)}');

  Future<List<MailAccount>> gmailAccounts() async => [
    for (final a in (await _send('GET', '$_base/accounts') as List).cast<Map<String, dynamic>>()) MailAccount.fromJson(a),
  ];
  Future<void> gmailAccountDefault(String id) => _send('PATCH', '$_base/accounts/${_e(id)}', {'isDefault': true});
  Future<void> gmailSyncNow(String accountId) => _send('POST', '$_base/sync/run?accountId=${_e(accountId)}');
}
