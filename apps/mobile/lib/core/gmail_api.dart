part of 'api_client.dart';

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
  Future<String?> gmailReply(String messageId, String body, {bool replyAll = false, bool send = true}) async {
    final j = await _send('POST', '$_base/messages/${_e(messageId)}/reply', {'body': body, 'replyAll': replyAll, 'send': send}) as Map<String, dynamic>?;
    return j?['draftId'] as String?;
  }

  Future<void> gmailForward(String messageId, String to, String note) => _send('POST', '$_base/messages/${_e(messageId)}/forward', {'to': to, 'note': note});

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

  Future<void> gmailSaveDraft({String? id, required String to, String cc = '', required String subject, required String body}) =>
      _send(id == null ? 'POST' : 'PUT', id == null ? '$_base/drafts' : '$_base/drafts/${_e(id)}', {'to': to, 'cc': cc, 'subject': subject, 'body': body});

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
