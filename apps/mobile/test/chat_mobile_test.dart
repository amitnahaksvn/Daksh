import 'dart:convert';

import 'package:daksh_mobile/core/api_client.dart';
import 'package:daksh_mobile/core/files.dart';
import 'package:daksh_mobile/features/chat_parts.dart';
import 'package:http/http.dart' as http;
import 'package:daksh_mobile/core/providers.dart';
import 'package:daksh_mobile/features/chat_window.dart';
import 'package:daksh_mobile/features/chats_screen.dart';
import 'package:daksh_mobile/features/whatsapp_assistant_screen.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';

import 'fake_server.dart';

final _png = base64Decode('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==');

const _wa = '/api/integrations/whatsapp/c1';
const _tg = '/api/integrations/telegram/c2';

Map<String, dynamic> _msg(String id, String text, {bool fromMe = false, Map<String, dynamic> extra = const {}}) => {
      'messageId': id, 'chatId': 'raj@s.whatsapp.net', 'fromMe': fromMe, 'text': text, 'timestamp': '2026-12-01T10:00:00Z', 'senderName': 'Raj', ...extra,
    };

FakeServer _server() => FakeServer({
      'GET /api/integrations/whatsapp/connections': (_) => [{'status': 'Connected', 'connectionId': 'c1', 'accountIdentifier': '919800000001:3@s.whatsapp.net'}],
      'GET /api/integrations/telegram/connections': (_) => [{'status': 'Connected', 'connectionId': 'c2', 'accountIdentifier': '@me'}],
      'GET $_wa/chats': (_) => [
            {'chatId': 'raj@s.whatsapp.net', 'chatName': 'Raj', 'isGroup': false, 'lastMessagePreview': 'hi', 'unreadCount': 2, 'pinned': false, 'archived': false},
            {'chatId': 'fam@g.us', 'chatName': 'Family', 'isGroup': true, 'lastMessagePreview': 'dinner?', 'unreadCount': 0, 'pinned': true, 'archived': false},
            {'chatId': 'old@s.whatsapp.net', 'chatName': 'Old chat', 'isGroup': false, 'lastMessagePreview': '', 'unreadCount': 0, 'archived': true},
          ],
      'GET $_tg/chats': (_) => [],
      'GET $_wa/chats/raj%40s.whatsapp.net/messages': (_) => [
            _msg('m1', 'Dinner at 8?', extra: {'reactions': [{'by': 'raj', 'emoji': '👍'}, {'by': 'me', 'emoji': '👍'}]}),
            _msg('m2', 'Sounds good', fromMe: true, extra: {'quotedText': 'Dinner at 8?', 'edited': true, 'status': 3, 'starred': true}),
            _msg('m3', '', extra: {'deleted': true}),
            _msg('m4', '', extra: {'hasMedia': true, 'mediaKind': 'image', 'fileName': 'menu.jpg'}),
            _msg('m5', '', extra: {'hasMedia': true, 'mediaKind': 'document', 'fileName': 'plan.pdf'}),
          ],
      'GET $_wa/media/m4': (_) => http.Response.bytes(_png, 200, headers: {'content-type': 'image/png'}),
      'GET $_wa/media/m5': (_) => http.Response.bytes([37, 80, 68, 70], 200, headers: {'content-type': 'application/pdf'}),
      'GET $_wa/chats/raj%40s.whatsapp.net/presence': (_) => {'state': 'composing'},
      'POST $_wa/chats/raj%40s.whatsapp.net/read': (_) => null,
      'POST $_wa/chats/raj%40s.whatsapp.net/messages': (_) => null,
      'POST $_wa/chats/raj%40s.whatsapp.net/presence': (_) => null,
      'POST $_wa/chats/raj%40s.whatsapp.net/media': (_) => null,
      'POST $_wa/messages/m1/react': (_) => null,
      'POST $_wa/messages/m2/delete': (_) => null,
      'POST $_wa/messages/m1/star': (_) => null,
      'PUT $_wa/chats/fam%40g.us/prefs': (_) => null,
      'GET $_wa/chats/fam%40g.us/group': (_) => {'subject': 'Family', 'description': 'Us', 'createdAt': null, 'members': [{'id': 'a', 'name': 'Asha', 'isAdmin': true, 'isMe': false}, {'id': 'me', 'name': 'Me', 'isAdmin': false, 'isMe': true}]},
      'POST $_wa/chats/fam%40g.us/group-action': (_) => {'link': 'https://chat.whatsapp.com/abc'},
      'GET $_wa/search': (_) => [{'messageId': 'm1', 'chatId': 'raj@s.whatsapp.net', 'chatName': 'Raj', 'fromMe': false, 'text': 'Dinner at 8?', 'timestamp': '2026-12-01T10:00:00Z'}],
    });

Future<void> _pump(WidgetTester tester, FakeServer s, Widget home, {FilePick? picker, FileOpener? opener}) async {
  tester.view.physicalSize = const Size(1200, 2400);
  tester.view.devicePixelRatio = 1;
  addTearDown(tester.view.reset);
  await tester.pumpWidget(ProviderScope(
    overrides: [apiProvider.overrideWithValue(s.api), if (picker != null) filePickerProvider.overrideWithValue(picker), if (opener != null) fileOpenerProvider.overrideWithValue(opener)],
    child: MaterialApp(home: home),
  ));
  await tester.pumpAndSettle();
}

Future<void> _close(WidgetTester tester) async {
  await tester.pumpWidget(const SizedBox());
}

final _raj = ChatSummary('raj@s.whatsapp.net', 'Raj', false, 'hi', 2);

void main() {
  group('Chat API calls', () {
    test('WhatsApp and Telegram use their own paths and field names for replies, edits, deletes and reactions', () async {
      final s = FakeServer({
        'POST $_wa/chats/x%40s.whatsapp.net/messages': (_) => null,
        'POST $_tg/chats/9/messages': (_) => null,
        'POST $_wa/messages/m1/edit': (_) => null,
        'POST $_tg/chats/9/messages/m1/edit': (_) => null,
        'POST $_wa/messages/m1/delete': (_) => null,
        'POST $_tg/chats/9/messages/m1/react': (_) => null,
        'PUT $_tg/chats/9/prefs': (_) => null,
        'POST $_tg/chats/9/typing': (_) => null,
        'POST $_wa/chats/x%40s.whatsapp.net/presence': (_) => null,
      });
      final api = s.api;
      await api.sendChatMessage('whatsapp', 'c1', 'x@s.whatsapp.net', 'hi', replyToId: 'q1');
      await api.sendChatMessage('telegram', 'c2', '9', 'hi', replyToId: 'q2');
      await api.chatEdit('whatsapp', 'c1', 'x@s.whatsapp.net', 'm1', 'new');
      await api.chatEdit('telegram', 'c2', '9', 'm1', 'new');
      await api.chatDelete('whatsapp', 'c1', 'x@s.whatsapp.net', 'm1', forEveryone: true);
      await api.chatReact('telegram', 'c2', '9', 'm1', '❤️');
      await api.chatPrefs('telegram', 'c2', '9', pinned: true, muteHours: 8);
      await api.chatTyping('telegram', 'c2', '9', true);
      await api.chatTyping('whatsapp', 'c1', 'x@s.whatsapp.net', true);
      expect(s.bodyOf(s.where('POST', '$_wa/chats/x%40s.whatsapp.net/messages').single), {'text': 'hi', 'quotedMessageId': 'q1'});
      expect(s.bodyOf(s.where('POST', '$_tg/chats/9/messages').single), {'text': 'hi', 'replyToId': 'q2'});
      expect(s.bodyOf(s.where('POST', '$_wa/messages/m1/delete').single), {'forEveryone': true});
      expect(s.bodyOf(s.where('POST', '$_tg/chats/9/messages/m1/react').single), {'emoji': '❤️'});
      expect(s.bodyOf(s.where('PUT', '$_tg/chats/9/prefs').single), {'pinned': true, 'muteHours': 8});
      expect(s.bodyOf(s.where('POST', '$_tg/chats/9/typing').single), {'typing': true});
      expect(s.bodyOf(s.where('POST', '$_wa/chats/x%40s.whatsapp.net/presence').single), {'state': 'composing'});
    });

    test('messages carry quotes, folded reactions, media, edits, deletes and stars', () async {
      final s = _server();
      final m = await s.api.chatMessages('whatsapp', 'c1', 'raj@s.whatsapp.net');
      expect(m[0].reactions.single.count, 2);
      expect(m[0].reactions.single.mine, isTrue);
      expect([m[1].quotedText, m[1].edited, m[1].starred, m[1].status], ['Dinner at 8?', true, true, 3]);
      expect(m[2].deleted, isTrue);
      expect([m[3].hasMedia, m[3].fileName], [true, 'menu.jpg']);
    });

    test('a file goes up as a form with its caption and the quoted message', () async {
      final s = _server();
      await s.api.chatSendFile('whatsapp', 'c1', 'raj@s.whatsapp.net', bytes: [1, 2, 3], fileName: 'menu.jpg', caption: 'Look', replyToId: 'q9');
      final call = s.where('POST', '$_wa/chats/raj%40s.whatsapp.net/media').single;
      expect(call.headers['content-type'], startsWith('multipart/form-data'));
      expect(call.body, allOf(contains('filename="menu.jpg"'), contains('Look'), contains('quotedMessageId'), contains('q9')));
    });
  });

  group('Chat list', () {
    testWidgets('pinned chats come first, archived ones hide behind a switch, muted and pinned show icons', (tester) async {
      final s = _server();
      await _pump(tester, s, const Scaffold(body: ChatsScreen()));
      await tester.tap(find.text('WhatsApp'));
      await tester.pumpAndSettle();
      expect(tester.getTopLeft(find.text('Family')).dy, lessThan(tester.getTopLeft(find.text('Raj')).dy));
      expect(find.byIcon(Icons.push_pin), findsOneWidget);
      expect(find.text('Old chat'), findsNothing);
      await tester.tap(find.byType(Switch));
      await tester.pumpAndSettle();
      expect(find.text('Old chat'), findsOneWidget);
      expect(find.text('Raj'), findsNothing);
    });

    testWidgets('long-press pins a chat through the prefs endpoint', (tester) async {
      final s = _server();
      await _pump(tester, s, const Scaffold(body: ChatsScreen()));
      await tester.tap(find.text('WhatsApp'));
      await tester.pumpAndSettle();
      await tester.longPress(find.text('Family'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Unpin'));
      await tester.pumpAndSettle();
      expect(s.bodyOf(s.where('PUT', '$_wa/chats/fam%40g.us/prefs').single), {'pinned': false});
    });

    testWidgets('searching lists matches and opens the chat', (tester) async {
      final s = _server();
      await _pump(tester, s, const Scaffold(body: ChatsScreen()));
      await tester.tap(find.text('WhatsApp'));
      await tester.pumpAndSettle();
      await tester.enterText(find.byType(TextField), 'dinner');
      await tester.testTextInput.receiveAction(TextInputAction.search);
      await tester.pumpAndSettle();
      expect(s.where('GET', '$_wa/search').single.url.queryParameters['q'], 'dinner');
      await tester.tap(find.text('Dinner at 8?'));
      await tester.pumpAndSettle();
      expect(find.text('Sounds good'), findsOneWidget); // the chat opened
      await _close(tester);
    });
  });

  group('Chat window', () {
    testWidgets('shows quotes, reactions, edits, deleted messages, media, ticks and who is typing', (tester) async {
      await _pump(tester, _server(), ChatWindow(app: 'whatsapp', connectionId: 'c1', chat: _raj));
      expect(find.text('typing…'), findsOneWidget);
      expect(find.text('Dinner at 8?'), findsNWidgets(2)); // the message and the quote inside the reply
      expect(find.textContaining('👍 2'), findsOneWidget);
      expect(find.textContaining('edited'), findsOneWidget);
      expect(find.text('This message was deleted'), findsOneWidget);
      expect(find.byType(Image), findsOneWidget); // the photo is shown in place
      expect(find.text('plan.pdf'), findsOneWidget); // a document is a tappable file
      expect(find.byWidgetPredicate((w) => w is Icon && w.semanticLabel == 'Delivered'), findsOneWidget);
      await _close(tester);
    });

    testWidgets('a photo opens full screen over the chat and closes again', (tester) async {
      await _pump(tester, _server(), ChatWindow(app: 'whatsapp', connectionId: 'c1', chat: _raj));
      // The picture has no size until it is decoded, which needs real time in a test.
      await tester.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 100)));
      await tester.pumpAndSettle();
      await tester.tap(find.byType(Image));
      await tester.pumpAndSettle();
      expect(find.byType(PhotoViewer), findsOneWidget);
      await tester.tap(find.byTooltip('Close photo'));
      await tester.pumpAndSettle();
      expect(find.byType(PhotoViewer), findsNothing);
      await _close(tester);
    });

    testWidgets('swiping a message right replies to it', (tester) async {
      await _pump(tester, _server(), ChatWindow(app: 'whatsapp', connectionId: 'c1', chat: _raj));
      await tester.drag(find.text('Sounds good'), const Offset(120, 0));
      await tester.pumpAndSettle();
      expect(find.textContaining('Replying: Sounds good'), findsOneWidget);
      await _close(tester);
    });

    testWidgets('a shared location shows a map card that opens Maps, instead of the label', (tester) async {
      final opened = <String>[];
      final s = FakeServer({
        'GET $_wa/chats/raj%40s.whatsapp.net/messages': (_) => [_msg('l1', '📍 Location', extra: {'location': {'latitude': 12.9716, 'longitude': 77.5946}})],
        'GET $_wa/chats/raj%40s.whatsapp.net/presence': (_) => {'state': 'unknown'},
        'POST $_wa/chats/raj%40s.whatsapp.net/read': (_) => null,
      });
      tester.view.physicalSize = const Size(1200, 2400);
      tester.view.devicePixelRatio = 1;
      addTearDown(tester.view.reset);
      await tester.pumpWidget(ProviderScope(
        overrides: [apiProvider.overrideWithValue(s.api), linkOpenerProvider.overrideWithValue((url) async {
          opened.add(url);
          return true;
        })],
        child: MaterialApp(home: ChatWindow(app: 'whatsapp', connectionId: 'c1', chat: _raj)),
      ));
      await tester.pumpAndSettle();
      expect(find.text('📍 Location'), findsNothing);
      await tester.tap(find.text('Open in Maps'));
      expect(opened, ['https://www.google.com/maps/search/?api=1&query=12.971600,77.594600']);
      await _close(tester);
    });

    testWidgets('a channel is read-only: no composer and no reply', (tester) async {
      await _pump(tester, _server(), ChatWindow(app: 'whatsapp', connectionId: 'c1', chat: ChatSummary('raj@s.whatsapp.net', 'News', false, '', 0, isChannel: true)));
      expect(find.byTooltip('Send'), findsNothing);
      expect(find.textContaining('This is a channel'), findsOneWidget);
      await tester.longPress(find.text('Sounds good'));
      await tester.pumpAndSettle();
      expect(find.text('Reply'), findsNothing);
      expect(find.text('Edit'), findsNothing);
      await _close(tester);
    });

    testWidgets('tapping a quote jumps to the original message', (tester) async {
      final many = [for (var i = 0; i < 40; i++) _msg('n$i', 'Message number $i')];
      final s = FakeServer({
        'GET $_wa/chats/raj%40s.whatsapp.net/messages': (_) => [
              _msg('first', 'The original'),
              ...many,
              _msg('last', 'My answer', fromMe: true, extra: {'quotedText': 'The original', 'quotedMessageId': 'first'}),
            ],
        'GET $_wa/chats/raj%40s.whatsapp.net/presence': (_) => {'state': 'unknown'},
        'POST $_wa/chats/raj%40s.whatsapp.net/read': (_) => null,
      });
      await tester.pumpWidget(ProviderScope(overrides: [apiProvider.overrideWithValue(s.api)], child: MaterialApp(home: ChatWindow(app: 'whatsapp', connectionId: 'c1', chat: _raj))));
      await tester.pumpAndSettle();
      expect(find.text('The original'), findsOneWidget); // only the quote: the original is far above
      await tester.tap(find.text('The original'));
      await tester.pumpAndSettle();
      expect(find.text('My answer'), findsNothing);
      expect(find.text('The original'), findsOneWidget);
      await tester.pump(const Duration(seconds: 2));
      await _close(tester);
    });

    testWidgets('tapping a document downloads it with the sign-in and hands it to the phone to open', (tester) async {
      final s = _server();
      final opened = <String>[];
      await _pump(tester, s, ChatWindow(app: 'whatsapp', connectionId: 'c1', chat: _raj), opener: (name, bytes) async {
        opened.add('$name:${bytes.length}');
        return null;
      });
      await tester.tap(find.text('plan.pdf'));
      await tester.pumpAndSettle();
      expect(opened, ['plan.pdf:4']);
      expect(s.where('GET', '$_wa/media/m5').single.headers['Authorization'], 'Bearer t');
      await _close(tester);
    });

    testWidgets('opening a chat marks it read', (tester) async {
      final s = _server();
      await _pump(tester, s, ChatWindow(app: 'whatsapp', connectionId: 'c1', chat: _raj));
      expect(s.where('POST', '$_wa/chats/raj%40s.whatsapp.net/read'), hasLength(1));
      await _close(tester);
    });

    testWidgets('reply quotes the chosen message', (tester) async {
      final s = _server();
      await _pump(tester, s, ChatWindow(app: 'whatsapp', connectionId: 'c1', chat: _raj));
      await tester.longPress(find.text('Sounds good'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Reply'));
      await tester.pumpAndSettle();
      expect(find.textContaining('Replying: Sounds good'), findsOneWidget);
      await tester.enterText(find.byType(TextField), 'See you');
      await tester.tap(find.byTooltip('Send'));
      await tester.pumpAndSettle();
      expect(s.bodyOf(s.where('POST', '$_wa/chats/raj%40s.whatsapp.net/messages').single), {'text': 'See you', 'quotedMessageId': 'm2'});
      await _close(tester);
    });

    testWidgets('a reaction, a star and a delete for everyone reach the server', (tester) async {
      final s = _server();
      await _pump(tester, s, ChatWindow(app: 'whatsapp', connectionId: 'c1', chat: _raj));
      await tester.longPress(find.text('Dinner at 8?').last);
      await tester.pumpAndSettle();
      await tester.tap(find.text('❤️'));
      await tester.pumpAndSettle();
      expect(s.where('POST', '$_wa/messages/m1/react'), hasLength(1));
      await tester.longPress(find.text('Dinner at 8?').last);
      await tester.pumpAndSettle();
      await tester.tap(find.text('Star'));
      await tester.pumpAndSettle();
      expect(s.bodyOf(s.where('POST', '$_wa/messages/m1/star').single), {'starred': true});
      await tester.longPress(find.text('Sounds good'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Delete…'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Delete for everyone'));
      await tester.pumpAndSettle();
      expect(s.bodyOf(s.where('POST', '$_wa/messages/m2/delete').single), {'forEveryone': true});
      await _close(tester);
    });

    testWidgets('only your own messages can be edited', (tester) async {
      await _pump(tester, _server(), ChatWindow(app: 'whatsapp', connectionId: 'c1', chat: _raj));
      await tester.longPress(find.text('Dinner at 8?').last);
      await tester.pumpAndSettle();
      expect(find.text('Edit'), findsNothing);
      await tester.tapAt(const Offset(5, 5));
      await tester.pumpAndSettle();
      await tester.longPress(find.text('Sounds good'));
      await tester.pumpAndSettle();
      expect(find.text('Edit'), findsOneWidget);
      await _close(tester);
    });

    testWidgets('attaching a file sends it with the typed caption', (tester) async {
      final s = _server();
      await _pump(tester, s, ChatWindow(app: 'whatsapp', connectionId: 'c1', chat: _raj), picker: () async => (bytes: <int>[1, 2, 3], name: 'menu.jpg'));
      await tester.enterText(find.byType(TextField), 'Look');
      await tester.tap(find.byTooltip('Attach a file'));
      await tester.pumpAndSettle();
      final call = s.where('POST', '$_wa/chats/raj%40s.whatsapp.net/media').single;
      expect(call.body, allOf(contains('menu.jpg'), contains('Look')));
      await _close(tester);
    });

    testWidgets('group info lists members and an admin can read the invite link', (tester) async {
      final s = _server();
      await _pump(tester, s, GroupInfoScreen(app: 'whatsapp', connectionId: 'c1', chat: ChatSummary('fam@g.us', 'Family', true, '', 0)));
      expect(find.text('Asha'), findsOneWidget);
      expect(find.text('Me (you)'), findsOneWidget);
      expect(find.text('Admin'), findsOneWidget);
      await tester.tap(find.text('Invite link'));
      await tester.pumpAndSettle();
      expect(find.text('https://chat.whatsapp.com/abc'), findsOneWidget);
      expect(s.bodyOf(s.where('POST', '$_wa/chats/fam%40g.us/group-action').single)['action'], 'invite');
    });
  });

  group('WhatsApp assistant', () {
    FakeServer assistant() => FakeServer({
          'GET $_wa/full-settings': (_) => {'general': {'paused': false}, 'autoReply': {'enabled': true, 'requireApproval': true, 'inGroups': false}},
          'GET $_wa/pending-replies': (_) => [{'id': 'p1', 'chatId': 'raj@s.whatsapp.net', 'chatName': 'Raj', 'text': 'Yes, 8 works', 'createdAt': '2026-12-01T10:00:00Z'}],
          'GET $_wa/insights': (_) => [{'id': 'i1', 'chatId': 'x', 'chatName': 'Raj', 'kind': 'task', 'text': 'Send the invoice', 'value': null, 'dueAt': null, 'done': false, 'createdAt': '2026-12-01T10:00:00Z'}],
          'GET $_wa/automation-rules': (_) => [{'id': 'r1', 'name': 'Out of office', 'enabled': true, 'trigger': 'keyword', 'chatIds': [], 'keyword': 'urgent', 'category': null, 'priority': 'normal', 'actions': []}],
          'POST $_wa/pending-replies/p1/approve': (_) => null,
          'POST $_wa/insights/i1/toggle-done': (_) => null,
          'PUT $_wa/automation-rules/r1': (_) => {},
          'PATCH $_wa/full-settings': (_) => {},
        });

    testWidgets('shows what waits for approval, what it noticed, and the rules, and each control reaches the server', (tester) async {
      final s = assistant();
      await _pump(tester, s, const WhatsAppAssistantScreen(connectionId: 'c1'));
      expect(find.text('Yes, 8 works'), findsOneWidget);
      expect(find.text('Send the invoice'), findsOneWidget);
      expect(find.text('Out of office'), findsOneWidget);
      await tester.tap(find.byTooltip('Send'));
      await tester.pumpAndSettle();
      expect(s.where('POST', '$_wa/pending-replies/p1/approve'), hasLength(1));
      await tester.tap(find.byType(Checkbox));
      await tester.pumpAndSettle();
      expect(s.where('POST', '$_wa/insights/i1/toggle-done'), hasLength(1));
      await tester.tap(find.widgetWithText(SwitchListTile, 'Out of office'));
      await tester.pumpAndSettle();
      expect(s.bodyOf(s.where('PUT', '$_wa/automation-rules/r1').single), {'enabled': false});
      await tester.tap(find.widgetWithText(SwitchListTile, 'Pause the assistant'));
      await tester.pumpAndSettle();
      expect(s.bodyOf(s.where('PATCH', '$_wa/full-settings').single), {'general': {'paused': true}});
    });
  });
}
