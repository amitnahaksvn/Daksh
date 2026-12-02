import 'package:daksh_mobile/core/api_client.dart';
import 'package:daksh_mobile/core/files.dart';
import 'package:daksh_mobile/core/providers.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:http/http.dart' as http;
import 'package:daksh_mobile/features/email_screen.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

import 'apps_screens_test.dart' show pumpWith;
import 'fake_server.dart';

const _gm = '/api/integrations/gmail';

Map<String, dynamic> _row(String id, {String thread = 't1', bool starred = false}) => {
      'id': id, 'threadId': thread, 'from': 'asha@x.co', 'subject': 'Plan', 'snippet': 'Preview', 'isUnread': true, 'isStarred': starred, 'date': null,
    };

FakeServer _server() => FakeServer({
      'GET $_gm/messages': (r) => {'messages': [_row('m2')], 'nextPageToken': r.url.queryParameters['pageToken'] == null ? 'p2' : null},
      'POST $_gm/messages/m2/labels': (_) => {'id': 'm2'},
      'PUT $_gm/account-settings/vacation': (_) => {'ok': true},
      'GET $_gm/labels': (_) => {'labels': [{'id': 'INBOX', 'name': 'INBOX', 'type': 'system'}, {'id': 'Label_1', 'name': 'Bills', 'type': 'user'}]},
      'GET $_gm/saved-searches': (_) => [{'id': 's1', 'name': 'From Asha', 'query': 'from:asha'}],
      'GET $_gm/drafts': (_) => {'drafts': [{'id': 'd1', 'to': 'raj@x.co', 'cc': '', 'subject': 'Draft subject', 'body': 'half written'}]},
      'GET $_gm/threads/t1': (_) => {'id': 't1', 'messages': [
        {'Id': 'm1', 'from': 'asha@x.co', 'to': 'me@x.co', 'cc': '', 'subject': 'Plan', 'date': '2026-12-01T10:00:00Z', 'text': 'First message', 'labels': ['INBOX'], 'attachments': 1},
        {'Id': 'm2', 'from': 'me@x.co', 'to': 'asha@x.co', 'cc': '', 'subject': 'Re: Plan', 'date': '2026-12-01T11:00:00Z', 'text': 'Second message', 'labels': ['INBOX', 'UNREAD'], 'attachments': 0},
      ]},
      'GET $_gm/messages/m1/attachments/a1': (_) => http.Response.bytes([37, 80, 68, 70], 200, headers: {'content-type': 'application/octet-stream'}),
      'GET $_gm/messages/m1/attachments': (_) => {'attachments': [{'attachmentId': 'a1', 'fileName': 'plan.pdf', 'mimeType': 'application/pdf', 'size': 2048, 'blocked': false}]},
      'POST $_gm/messages/m2/actions/archive': (_) => {'id': 'm2'},
      'POST $_gm/messages/m2/actions/star': (_) => {'id': 'm2'},
      'POST $_gm/messages/m2/reply': (_) => {'messageId': 'x'},
      'POST $_gm/messages/m2/forward': (_) => {'messageId': 'x'},
      'POST $_gm/threads/t1/summarise': (_) => {'summary': 'Asha proposed a plan.'},
      'POST $_gm/threads/t1/reply-draft': (_) => {'draftId': 'd9', 'body': 'Thanks, sounds good.'},
      'PUT $_gm/drafts/d1': (_) => {'draftId': 'd1'},
      'POST $_gm/drafts/d1/send': (_) => {'messageId': 'x'},
      'POST $_gm/saved-searches': (_) => {'id': 's2'},
      'POST $_gm/messages': (_) => {'messageId': 'x'},
    });

void _wide(WidgetTester tester) {
  tester.view.physicalSize = const Size(2600, 1400);
  tester.view.devicePixelRatio = 1;
  addTearDown(tester.view.reset);
}

void main() {
  group('Gmail API calls', () {
    test('actions, labels, reply, forward and drafts hit the right endpoints with the right bodies', () async {
      final s = _server();
      final api = s.api;
      await api.gmailAction('m2', 'archive');
      await api.gmailModifyLabels('m2', add: ['Label_1'], remove: ['INBOX']);
      await api.gmailReply('m2', 'Hi', replyAll: true);
      await api.gmailForward('m2', 'raj@x.co', 'FYI');
      await api.gmailSaveVacation(on: true, subject: 'Away', body: 'Back soon', contactsOnly: true);
      expect(s.where('POST', '$_gm/messages/m2/actions/archive'), hasLength(1));
      expect(s.bodyOf(s.where('POST', '$_gm/messages/m2/labels').single), {'add': ['Label_1'], 'remove': ['INBOX']});
      expect(s.bodyOf(s.where('POST', '$_gm/messages/m2/reply').single), {'body': 'Hi', 'replyAll': true, 'send': true});
      expect(s.bodyOf(s.where('POST', '$_gm/messages/m2/forward').single), {'to': 'raj@x.co', 'note': 'FYI'});
      expect(s.bodyOf(s.where('PUT', '$_gm/account-settings/vacation').single)['restrictToContacts'], isTrue);
    });

    test('attachments are sent base64 with send, reply and forward', () async {
      final s = _server();
      final f = [OutFile('a.txt', [104, 105])];
      await s.api.gmailSend('raj@x.co', 'Hi', 'Body', attachments: f);
      await s.api.gmailReply('m2', 'Hi', attachments: f);
      await s.api.gmailForward('m2', 'raj@x.co', 'FYI', includeAttachments: true, attachments: f);
      for (final path in ['$_gm/messages', '$_gm/messages/m2/reply', '$_gm/messages/m2/forward']) {
        final att = s.bodyOf(s.where('POST', path).single)['attachments'] as List;
        expect(att.single['fileName'], 'a.txt');
      }
      expect(s.bodyOf(s.where('POST', '$_gm/messages/m2/forward').single)['includeAttachments'], isTrue);
    });

    test('a thread parses every message and a permanent delete asks for confirmation', () async {
      final s = _server();
      final t = await s.api.gmailThread('t1');
      expect(t.messages.map((m) => m.text), ['First message', 'Second message']);
      expect(t.messages.last.unread, isTrue);
      s.routes['DELETE $_gm/messages/m2'] = (_) => null;
      await s.api.gmailDeleteForever('m2');
      expect(s.calls.last.url.queryParameters['confirm'], 'true');
    });
  });

  group('Gmail screens', () {
    testWidgets('the inbox offers every folder, saved searches and labels, and loads more', (tester) async {
      _wide(tester);
      final s = _server();
      await pumpWith(tester, s, const EmailScreen());
      for (final c in ['Inbox', 'Unread', 'Starred', 'Sent', 'Drafts', 'Spam', 'Trash', '★ From Asha', 'Bills']) {
        expect(find.widgetWithText(InputChip, c), findsOneWidget, reason: c);
      }
      await tester.tap(find.text('Load more'));
      await tester.pumpAndSettle();
      expect(s.where('GET', '$_gm/messages').last.url.queryParameters['pageToken'], 'p2');
    });

    testWidgets('searching sends the typed query and a saved search runs its own', (tester) async {
      _wide(tester);
      final s = _server();
      await pumpWith(tester, s, const EmailScreen());
      await tester.enterText(find.byType(TextField), 'from:asha has:attachment');
      await tester.testTextInput.receiveAction(TextInputAction.search);
      await tester.pumpAndSettle();
      expect(s.where('GET', '$_gm/messages').last.url.queryParameters['q'], 'from:asha has:attachment');
      await tester.tap(find.widgetWithText(InputChip, '★ From Asha'));
      await tester.pumpAndSettle();
      expect(s.where('GET', '$_gm/messages').last.url.queryParameters['q'], 'from:asha');
    });

    testWidgets('starring a row from the list posts the star action', (tester) async {
      final s = _server();
      await pumpWith(tester, s, const EmailScreen());
      await tester.tap(find.byTooltip('Star'));
      await tester.pumpAndSettle();
      expect(s.where('POST', '$_gm/messages/m2/actions/star'), hasLength(1));
    });

    testWidgets('the drafts folder lists drafts and sending one saves then sends it', (tester) async {
      final s = _server();
      await pumpWith(tester, s, const EmailScreen());
      await tester.tap(find.widgetWithText(InputChip, 'Drafts'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Draft subject'));
      await tester.pumpAndSettle();
      expect(find.text('half written'), findsOneWidget);
      await tester.tap(find.byTooltip('Send'));
      await tester.pumpAndSettle();
      expect(s.where('PUT', '$_gm/drafts/d1'), hasLength(1));
      expect(s.where('POST', '$_gm/drafts/d1/send'), hasLength(1));
    });

    testWidgets('a conversation shows every message and its attachments, and archives', (tester) async {
      final s = _server();
      await pumpWith(tester, s, const EmailScreen());
      await tester.tap(find.text('Plan'));
      await tester.pumpAndSettle();
      expect(find.text('First message'), findsOneWidget);
      expect(find.text('Second message'), findsOneWidget);
      expect(find.text('plan.pdf'), findsOneWidget);
      await tester.tap(find.byTooltip('Archive'));
      await tester.pumpAndSettle();
      expect(s.where('POST', '$_gm/messages/m2/actions/archive'), hasLength(1)); // acts on the newest message
      expect(find.text('Second message'), findsNothing); // went back to the list
    });

    testWidgets('reply goes through the reply endpoint, not as a new message', (tester) async {
      final s = _server();
      await pumpWith(tester, s, const EmailScreen());
      await tester.tap(find.text('Plan'));
      await tester.pumpAndSettle();
      await tester.tap(find.widgetWithText(FilledButton, 'Reply'));
      await tester.pumpAndSettle();
      await tester.enterText(find.widgetWithText(TextField, 'Message'), 'On it.');
      await tester.tap(find.byTooltip('Send'));
      await tester.pumpAndSettle();
      expect(s.bodyOf(s.where('POST', '$_gm/messages/m2/reply').single)['body'], 'On it.');
      expect(s.where('POST', '$_gm/messages'), isEmpty);
    });

    testWidgets('forward sends the note to the chosen address', (tester) async {
      final s = _server();
      await pumpWith(tester, s, const EmailScreen());
      await tester.tap(find.text('Plan'));
      await tester.pumpAndSettle();
      await tester.tap(find.widgetWithText(OutlinedButton, 'Forward'));
      await tester.pumpAndSettle();
      await tester.enterText(find.widgetWithText(TextField, 'To'), 'raj@x.co');
      await tester.enterText(find.widgetWithText(TextField, 'Message'), 'FYI');
      await tester.tap(find.byTooltip('Send'));
      await tester.pumpAndSettle();
      expect(s.bodyOf(s.where('POST', '$_gm/messages/m2/forward').single), {'to': 'raj@x.co', 'note': 'FYI'});
    });

    testWidgets('the summary and the suggested reply come from the server', (tester) async {
      _wide(tester);
      final s = _server();
      await pumpWith(tester, s, const EmailScreen());
      await tester.tap(find.text('Plan'));
      await tester.pumpAndSettle();
      await tester.tap(find.byType(PopupMenuButton<String>));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Summarise conversation'));
      await tester.pumpAndSettle();
      expect(find.text('Asha proposed a plan.'), findsOneWidget);
      await tester.tap(find.widgetWithText(OutlinedButton, 'Suggest a reply'));
      await tester.pumpAndSettle();
      expect(find.text('Thanks, sounds good.'), findsOneWidget);
    });
  });

  testWidgets('an attachment downloads and opens', (tester) async {
    _wide(tester);
    final s = _server();
    final opened = <String>[];
    tester.view.devicePixelRatio = 1;
    await tester.pumpWidget(ProviderScope(
      overrides: [apiProvider.overrideWithValue(s.api), fileOpenerProvider.overrideWithValue((n, b) async { opened.add('$n:${b.length}'); return null; })],
      child: const MaterialApp(home: Scaffold(body: EmailScreen())),
    ));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Plan'));
    await tester.pumpAndSettle();
    await tester.tap(find.byTooltip('Open attachment'));
    await tester.pumpAndSettle();
    expect(opened, ['plan.pdf:4']);
  });

  test('a sender cannot choose where a downloaded file is saved', () {
    expect(safeFileName('../../etc/passwd'), 'passwd');
    expect(safeFileName(r'C:\Windows\evil.exe'), 'evil.exe');
    expect(safeFileName('..'), 'file');
    expect(safeFileName(''), 'file');
  });
}
