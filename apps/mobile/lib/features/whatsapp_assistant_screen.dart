import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core/api_client.dart';
import '../core/links.dart';
import '../core/providers.dart';
import 'provider_widgets.dart';

/// The WhatsApp assistant on the phone: approve or drop the replies it drafted, what it noticed in your chats, your automation rules, and the main switches.
class WhatsAppAssistantScreen extends ConsumerStatefulWidget {
  const WhatsAppAssistantScreen({super.key, required this.connectionId});
  final String connectionId;
  @override
  ConsumerState<WhatsAppAssistantScreen> createState() => _WhatsAppAssistantScreenState();
}

class _WhatsAppAssistantScreenState extends ConsumerState<WhatsAppAssistantScreen> {
  late Future<(WaAssistantSettings, List<PendingReply>, List<WaInsight>, List<WaRule>)> _data = _fetch();

  Future<(WaAssistantSettings, List<PendingReply>, List<WaInsight>, List<WaRule>)> _fetch() async {
    final api = ref.read(apiProvider), id = widget.connectionId;
    final r = await Future.wait<Object>([api.waSettings(id), api.waPendingReplies(id), api.waInsights(id), api.waRules(id)]);
    return (r[0] as WaAssistantSettings, r[1] as List<PendingReply>, r[2] as List<WaInsight>, r[3] as List<WaRule>);
  }

  void _reload() => setState(() {
        _data = _fetch();
      });

  Future<void> _do(Future<void> Function() action, {String? done}) async {
    try {
      await action();
      if (!mounted) return;
      if (done != null) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(done)));
      _reload();
    } catch (e) {
      if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(errorText(e))));
    }
  }

  @override
  Widget build(BuildContext context) {
    final api = ref.read(apiProvider), id = widget.connectionId;
    return Scaffold(
      appBar: AppBar(title: const Text('WhatsApp assistant')),
      body: FutureBuilder(
        future: _data,
        builder: (context, snap) {
          if (snap.connectionState != ConnectionState.done) return const Center(child: CircularProgressIndicator());
          if (snap.hasError) return Center(child: Padding(padding: const EdgeInsets.all(16), child: Text(errorText(snap.error!))));
          final (s, pending, insights, rules) = snap.data!;
          return RefreshIndicator(
            onRefresh: () async => _reload(),
            child: ListView(children: [
              SwitchListTile(title: const Text('Pause the assistant'), subtitle: const Text('Stops monitoring and replying everywhere.'), value: s.paused, onChanged: (v) => _do(() => api.waSaveSettings(id, paused: v))),
              SwitchListTile(title: const Text('Reply automatically'), value: s.autoReply, onChanged: (v) => _do(() => api.waSaveSettings(id, autoReply: v))),
              SwitchListTile(title: const Text('Ask me before sending'), subtitle: const Text('Drafted replies wait below until you approve them.'), value: s.requireApproval, onChanged: (v) => _do(() => api.waSaveSettings(id, requireApproval: v))),
              SwitchListTile(title: const Text('Also reply in groups'), value: s.inGroups, onChanged: (v) => _do(() => api.waSaveSettings(id, inGroups: v))),
              _heading(context, 'Waiting for your approval (${pending.length})'),
              if (pending.isEmpty) const ListTile(dense: true, title: Text('Nothing is waiting.')),
              for (final p in pending)
                ListTile(
                  title: Text(p.chatName ?? p.chatId),
                  subtitle: Text(p.text),
                  isThreeLine: true,
                  trailing: Row(mainAxisSize: MainAxisSize.min, children: [
                    IconButton(tooltip: 'Discard', icon: const Icon(Icons.close), onPressed: () => _do(() => api.waDiscardReply(id, p.id), done: 'Discarded.')),
                    IconButton(tooltip: 'Send', icon: const Icon(Icons.send), onPressed: () => _do(() => api.waApproveReply(id, p.id), done: 'Sent.')),
                  ]),
                ),
              _heading(context, 'Noticed in your chats'),
              if (insights.isEmpty) const ListTile(dense: true, title: Text('Nothing yet.')),
              for (final i in insights)
                ListTile(
                  leading: Checkbox(value: i.done, onChanged: (_) => _do(() => api.waToggleInsight(id, i.id))),
                  title: Text(i.text, style: TextStyle(decoration: i.done ? TextDecoration.lineThrough : null)),
                  subtitle: Text([i.kind, if (i.chatName != null) i.chatName!, if (i.value != null) i.value!, if (i.dueAt != null) 'due ${i.dueAt!.day}/${i.dueAt!.month}'].join(' · ')),
                  trailing: IconButton(tooltip: 'Remove', icon: const Icon(Icons.delete_outline), onPressed: () => _do(() => api.waDeleteInsight(id, i.id))),
                ),
              _heading(context, 'Automation rules'),
              if (rules.isEmpty) const ListTile(dense: true, title: Text('No rules. Create them on the web.')),
              for (final r in rules)
                SwitchListTile(
                  title: Text(r.name),
                  subtitle: Text('${r.trigger}${r.keyword == null ? '' : ' · "${r.keyword}"'}'),
                  value: r.enabled,
                  secondary: IconButton(tooltip: 'Delete rule', icon: const Icon(Icons.delete_outline), onPressed: () => _do(() => api.waDeleteRule(id, r.id), done: 'Rule deleted.')),
                  onChanged: (v) => _do(() => api.waSetRuleEnabled(id, r.id, v)),
                ),
              Padding(
                padding: const EdgeInsets.all(16),
                child: OutlinedButton(onPressed: () => ref.read(linkOpenerProvider)('$webUrl/apps/whatsapp'), child: const Text('More settings on the web')),
              ),
            ]),
          );
        },
      ),
    );
  }

  Widget _heading(BuildContext context, String t) => Padding(padding: const EdgeInsets.fromLTRB(16, 20, 16, 4), child: Text(t, style: Theme.of(context).textTheme.titleSmall));
}
