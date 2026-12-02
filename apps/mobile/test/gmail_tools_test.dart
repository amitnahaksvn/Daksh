import 'package:daksh_mobile/core/api_client.dart';
import 'package:daksh_mobile/features/mail_tools_screen.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

import 'apps_screens_test.dart' show pumpWith;
import 'fake_server.dart';

const _gm = '/api/integrations/gmail';

FakeServer _server() => FakeServer({
      'GET $_gm/action-items': (_) => {'items': [{'key': 'k 1', 'kind': 'task', 'title': 'Send the invoice', 'dueUtc': null}]},
      'POST $_gm/action-items/k%201/done': (_) => {'ok': true},
      'GET $_gm/follow-ups': (_) => {'items': [{'threadId': 't9', 'subject': 'Quote', 'counterparty': 'raj@x.co', 'status': 'AwaitingTheirResponse', 'dueAtUtc': null}]},
      'PATCH $_gm/follow-ups/t9': (_) => {'ok': true},
      'GET $_gm/rules': (_) => {'rules': [{'id': 'r1', 'name': 'Newsletters', 'description': 'Archive', 'enabled': true}]},
      'POST $_gm/rules/r1/enabled': (_) => {'ok': true},
      'GET $_gm/notifications': (_) => {'items': [{'key': 'n1', 'title': 'Invoice due', 'body': 'Tomorrow', 'read': false}], 'unreadCount': 1},
      'GET $_gm/labels': (_) => {'labels': [{'id': 'Label_1', 'name': 'Bills', 'type': 'user'}]},
      'GET $_gm/filters': (_) => {'filters': []},
      'GET $_gm/accounts': (_) => [{'id': 'a1', 'email': 'me@x.co', 'nickname': '', 'isDefault': true, 'enabled': true, 'status': 'Connected', 'syncStatus': 'Idle'}],
    });

void main() {
  test('tools calls hit the right endpoints', () async {
    final s = _server();
    final api = s.api;
    expect((await api.gmailActionItems()).single.title, 'Send the invoice');
    await api.gmailActionItemDone('k 1');
    await api.gmailFollowUpStatus('t9', 'Completed');
    await api.gmailRuleEnabled('r1', false);
    expect(s.where('POST', '$_gm/action-items/k%201/done'), hasLength(1));
    expect(s.bodyOf(s.where('PATCH', '$_gm/follow-ups/t9').single), {'status': 'Completed'});
    expect(s.where('POST', '$_gm/rules/r1/enabled').single.url.queryParameters['on'], 'false');
  });

  testWidgets('the tabs show each list and a rule can be switched off', (tester) async {
    tester.view.physicalSize = const Size(1400, 1800);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.reset);
    final s = _server();
    await pumpWith(tester, s, const MailToolsScreen());
    expect(find.text('Send the invoice'), findsOneWidget);
    await tester.tap(find.text('Follow-ups'));
    await tester.pumpAndSettle();
    expect(find.text('Quote'), findsOneWidget);
    await tester.tap(find.text('Rules'));
    await tester.pumpAndSettle();
    await tester.tap(find.byType(Switch));
    await tester.pumpAndSettle();
    expect(s.where('POST', '$_gm/rules/r1/enabled').single.url.queryParameters['on'], 'false');
    await tester.tap(find.text('Alerts'));
    await tester.pumpAndSettle();
    expect(find.text('Invoice due'), findsOneWidget);
    await tester.tap(find.text('Accounts'));
    await tester.pumpAndSettle();
    expect(find.text('me@x.co'), findsOneWidget);
  });
}
