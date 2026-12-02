import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core/api_client.dart';
import '../core/links.dart';
import '../core/providers.dart';
import 'mail_compose_screen.dart';
import 'provider_widgets.dart';

String _day(DateTime? d) => d == null ? '' : '${d.day}/${d.month}/${d.year}';

const _statusLabels = {
  'AwaitingMyResponse': 'Waiting for your reply',
  'AwaitingTheirResponse': 'Waiting for their reply',
  'FollowUpDue': 'Follow-up due',
  'FollowUpDrafted': 'Follow-up drafted',
  'FollowUpSent': 'Follow-up sent',
  'Completed': 'Done',
  'Ignored': 'Ignored',
};

/// Gmail's control centre on the phone. Settings that need long forms (AI behaviour, sync schedule) stay on the web.
class MailToolsScreen extends ConsumerWidget {
  const MailToolsScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) => DefaultTabController(
    length: 6,
    child: Scaffold(
      appBar: AppBar(
        title: const Text('Mail tools'),
        bottom: const TabBar(isScrollable: true, tabs: [Tab(text: 'To do'), Tab(text: 'Follow-ups'), Tab(text: 'Rules'), Tab(text: 'Alerts'), Tab(text: 'Labels & filters'), Tab(text: 'Accounts')]),
      ),
      body: const TabBarView(children: [_ActionItems(), _FollowUps(), _Rules(), _Alerts(), _LabelsAndFilters(), _Accounts()]),
    ),
  );
}

/// One tab that loads a list, shows it, and reloads after a change.
mixin _Loader<W extends ConsumerStatefulWidget, T> on ConsumerState<W> {
  late Future<T> future = load();
  Future<T> load();
  void reload() => setState(() {
    future = load();
  });

  Future<void> act(Future<void> Function() action, {String? done}) async {
    try {
      await action();
      if (!mounted) return;
      if (done != null) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(done)));
      reload();
    } catch (e) {
      if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(errorText(e))));
    }
  }

  Widget body(Widget Function(T data) builder) => FutureBuilder<T>(
    future: future,
    builder: (context, snap) {
      if (snap.connectionState != ConnectionState.done) return const Center(child: CircularProgressIndicator());
      if (snap.hasError) return Center(child: Padding(padding: const EdgeInsets.all(16), child: Text(errorText(snap.error!))));
      return RefreshIndicator(onRefresh: () async => reload(), child: builder(snap.data as T));
    },
  );

  Widget empty(String text) => ListView(children: [Padding(padding: const EdgeInsets.all(32), child: Center(child: Text(text)))]);
}

class _ActionItems extends ConsumerStatefulWidget {
  const _ActionItems();
  @override
  ConsumerState<_ActionItems> createState() => _ActionItemsState();
}

class _ActionItemsState extends ConsumerState<_ActionItems> with _Loader<_ActionItems, List<MailActionItem>> {
  @override
  Future<List<MailActionItem>> load() => ref.read(apiProvider).gmailActionItems();

  @override
  Widget build(BuildContext context) => body((items) => items.isEmpty
      ? empty('Nothing to do. Tasks and reminders from your mail rules appear here.')
      : ListView(children: [
          for (final i in items)
            ListTile(
              leading: Checkbox(value: false, onChanged: (_) => act(() => ref.read(apiProvider).gmailActionItemDone(i.key), done: 'Done.')),
              title: Text(i.title),
              subtitle: Text('${i.kind}${i.due == null ? '' : ' · due ${_day(i.due)}'}'),
            ),
        ]));
}

class _FollowUps extends ConsumerStatefulWidget {
  const _FollowUps();
  @override
  ConsumerState<_FollowUps> createState() => _FollowUpsState();
}

class _FollowUpsState extends ConsumerState<_FollowUps> with _Loader<_FollowUps, List<MailFollowUp>> {
  @override
  Future<List<MailFollowUp>> load() => ref.read(apiProvider).gmailFollowUps();

  Future<void> _draft(MailFollowUp f) async {
    try {
      final text = await ref.read(apiProvider).gmailFollowUpDraft(f.threadId);
      if (!mounted) return;
      await Navigator.of(context).push(MaterialPageRoute<void>(
        builder: (_) => MailComposeScreen(
          title: 'Follow-up',
          to: f.counterparty,
          subject: f.subject.toLowerCase().startsWith('re:') ? f.subject : 'Re: ${f.subject}',
          body: text,
          onSend: (to, subject, body, files, _) => ref.read(apiProvider).gmailSend(to, subject, body, attachments: files),
        ),
      ));
      reload();
    } catch (e) {
      if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(errorText(e))));
    }
  }

  @override
  Widget build(BuildContext context) => body((items) => items.isEmpty
      ? empty('No follow-ups. Daksha tracks messages that are waiting for a reply.')
      : ListView(children: [
          for (final f in items)
            ListTile(
              title: Text(f.subject, maxLines: 1, overflow: TextOverflow.ellipsis),
              subtitle: Text('${f.counterparty}\n${_statusLabels[f.status] ?? f.status}${f.due == null ? '' : ' · due ${_day(f.due)}'}'),
              isThreeLine: true,
              trailing: PopupMenuButton<String>(
                onSelected: (v) => v == 'draft' ? _draft(f) : act(() => ref.read(apiProvider).gmailFollowUpStatus(f.threadId, v)),
                itemBuilder: (_) => const [
                  PopupMenuItem(value: 'draft', child: Text('Write a follow-up')),
                  PopupMenuItem(value: 'Completed', child: Text('Mark done')),
                  PopupMenuItem(value: 'Ignored', child: Text('Ignore')),
                  PopupMenuItem(value: 'AwaitingTheirResponse', child: Text('Waiting for them')),
                  PopupMenuItem(value: 'AwaitingMyResponse', child: Text('Waiting for me')),
                ],
              ),
            ),
        ]));
}

class _Rules extends ConsumerStatefulWidget {
  const _Rules();
  @override
  ConsumerState<_Rules> createState() => _RulesState();
}

class _RulesState extends ConsumerState<_Rules> with _Loader<_Rules, List<MailRule>> {
  @override
  Future<List<MailRule>> load() => ref.read(apiProvider).gmailRules();

  Future<void> _delete(MailRule r) async {
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: Text('Delete "${r.name}"?'),
        actions: [TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Cancel')), FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('Delete'))],
      ),
    );
    if (ok == true) await act(() => ref.read(apiProvider).gmailRuleDelete(r.id), done: 'Rule deleted.');
  }

  @override
  Widget build(BuildContext context) => body((rules) => ListView(children: [
        if (rules.isEmpty) const Padding(padding: EdgeInsets.all(32), child: Center(child: Text('No rules yet.'))),
        for (final r in rules)
          SwitchListTile(
            title: Text(r.name),
            subtitle: r.description.isEmpty ? null : Text(r.description),
            value: r.enabled,
            secondary: IconButton(tooltip: 'Delete rule', icon: const Icon(Icons.delete_outline), onPressed: () => _delete(r)),
            onChanged: (v) => act(() => ref.read(apiProvider).gmailRuleEnabled(r.id, v)),
          ),
        Padding(padding: const EdgeInsets.all(16), child: OutlinedButton(onPressed: () => ref.read(linkOpenerProvider)('$webUrl/apps/gmail'), child: const Text('Create or edit rules on the web'))),
      ]));
}

class _Alerts extends ConsumerStatefulWidget {
  const _Alerts();
  @override
  ConsumerState<_Alerts> createState() => _AlertsState();
}

class _AlertsState extends ConsumerState<_Alerts> with _Loader<_Alerts, (List<MailAlert>, int)> {
  @override
  Future<(List<MailAlert>, int)> load() => ref.read(apiProvider).gmailAlerts();

  @override
  Widget build(BuildContext context) => body((data) {
        final (items, unread) = data;
        if (items.isEmpty) return empty('No mail alerts.');
        return ListView(children: [
          if (unread > 0) Align(alignment: Alignment.centerRight, child: TextButton(onPressed: () => act(() => ref.read(apiProvider).gmailAlertsRead()), child: Text('Mark all $unread as read'))),
          for (final a in items) ListTile(title: Text(a.title, style: TextStyle(fontWeight: a.read ? FontWeight.w400 : FontWeight.w800)), subtitle: Text(a.body)),
        ]);
      });
}

class _LabelsAndFilters extends ConsumerStatefulWidget {
  const _LabelsAndFilters();
  @override
  ConsumerState<_LabelsAndFilters> createState() => _LabelsAndFiltersState();
}

class _LabelsAndFiltersState extends ConsumerState<_LabelsAndFilters> with _Loader<_LabelsAndFilters, (List<GmailLabel>, List<MailFilter>)> {
  @override
  Future<(List<GmailLabel>, List<MailFilter>)> load() async {
    final api = ref.read(apiProvider);
    final r = await Future.wait<Object>([api.gmailLabels(), api.gmailFilters()]);
    return (r[0] as List<GmailLabel>, r[1] as List<MailFilter>);
  }

  Future<void> _newLabel() async {
    final name = TextEditingController();
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: const Text('New label'),
        content: TextField(controller: name, decoration: const InputDecoration(labelText: 'Name')),
        actions: [TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Cancel')), FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('Create'))],
      ),
    );
    if (ok == true && name.text.trim().isNotEmpty) {
      await act(() => ref.read(apiProvider).gmailCreateLabel(name.text.trim()), done: 'Label created.');
      ref.invalidate(gmailLabelsProvider);
    }
  }

  @override
  Widget build(BuildContext context) => body((data) {
        final (labels, filters) = data;
        final mine = labels.where((l) => !l.system).toList();
        return ListView(children: [
          ListTile(title: Text('Labels', style: Theme.of(context).textTheme.titleSmall), trailing: TextButton.icon(onPressed: _newLabel, icon: const Icon(Icons.add), label: const Text('New'))),
          if (mine.isEmpty) const ListTile(dense: true, title: Text('No labels of your own yet.')),
          for (final l in mine)
            ListTile(
              leading: const Icon(Icons.label_outline),
              title: Text(l.name),
              trailing: IconButton(
                tooltip: 'Delete label',
                icon: const Icon(Icons.delete_outline),
                onPressed: () async {
                  await act(() => ref.read(apiProvider).gmailDeleteLabel(l.id), done: 'Label deleted.');
                  ref.invalidate(gmailLabelsProvider);
                },
              ),
            ),
          const Divider(),
          Padding(padding: const EdgeInsets.fromLTRB(16, 8, 16, 0), child: Text('Filters', style: Theme.of(context).textTheme.titleSmall)),
          if (filters.isEmpty) const ListTile(dense: true, title: Text('No filters.')),
          for (final f in filters)
            ListTile(title: Text(f.summary), trailing: IconButton(tooltip: 'Delete filter', icon: const Icon(Icons.delete_outline), onPressed: () => act(() => ref.read(apiProvider).gmailFilterDelete(f.id), done: 'Filter deleted.'))),
        ]);
      });
}

class _Accounts extends ConsumerStatefulWidget {
  const _Accounts();
  @override
  ConsumerState<_Accounts> createState() => _AccountsState();
}

class _AccountsState extends ConsumerState<_Accounts> with _Loader<_Accounts, List<MailAccount>> {
  @override
  Future<List<MailAccount>> load() => ref.read(apiProvider).gmailAccounts();

  @override
  Widget build(BuildContext context) => body((accounts) => ListView(children: [
        if (accounts.isEmpty) const Padding(padding: EdgeInsets.all(32), child: Center(child: Text('No Gmail account is connected.'))),
        for (final a in accounts)
          ListTile(
            leading: Icon(a.isDefault ? Icons.star : Icons.mail_outline),
            title: Text(a.nickname.isEmpty ? a.email : '${a.nickname} (${a.email})'),
            subtitle: Text('${a.status}${a.syncStatus.isEmpty ? '' : ' · sync ${a.syncStatus}'}${a.lastSuccess == null ? '' : ' · last ${_day(a.lastSuccess)}'}'),
            trailing: PopupMenuButton<String>(
              onSelected: (v) => v == 'sync' ? act(() => ref.read(apiProvider).gmailSyncNow(a.id), done: 'Sync started.') : act(() => ref.read(apiProvider).gmailAccountDefault(a.id), done: 'Default account changed.'),
              itemBuilder: (_) => [const PopupMenuItem(value: 'sync', child: Text('Sync now')), if (!a.isDefault) const PopupMenuItem(value: 'default', child: Text('Make default'))],
            ),
          ),
        Padding(padding: const EdgeInsets.all(16), child: OutlinedButton(onPressed: () => ref.read(linkOpenerProvider)('$webUrl/apps/gmail'), child: const Text('Add an account or change permissions on the web'))),
      ]));
}
