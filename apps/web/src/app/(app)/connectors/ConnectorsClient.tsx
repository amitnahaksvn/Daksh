"use client";
import Link from "next/link";
import { useMemo, useState } from "react";
import type { FormEvent } from "react";
import { InputField } from "@/components/ProviderApp";
import { BrandIcon } from "@/components/integrations";
import { buttonClass, Chip, Dropdown, EmptyState, ErrorState, inputClass, listClass, Loading, PageHeader, secondaryButtonClass, tileClass } from "@/components/ui";
import { api, ApiError, type Connector, type ConnectorAutomation, type ProviderAppKey } from "@/lib/api";
import { useApi } from "@/lib/useApi";

const DAYS = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
const errorText = (err: unknown, fallback: string) => (err instanceof ApiError ? err.message : fallback);
const when = (iso: string | null) => (iso ? new Date(iso).toLocaleString([], { dateStyle: "medium", timeStyle: "short" }) : "never");
const pad = (n: number) => String(n).padStart(2, "0");

export function scheduleText(a: Pick<ConnectorAutomation, "frequency" | "hour" | "minute" | "weekday">) {
  if (a.frequency === "hourly") return `Every hour at :${pad(a.minute)}`;
  const time = `${pad(a.hour)}:${pad(a.minute)}`;
  return a.frequency === "daily" ? `Every day at ${time}` : `Every ${DAYS[a.weekday]} at ${time}`;
}

export function ConnectorsClient() {
  const connectors = useApi(api.connectors);
  const automations = useApi(api.connectorAutomations);
  const [creating, setCreating] = useState(false);
  const [filter, setFilter] = useState<"connected" | "all">("connected");
  const [query, setQuery] = useState("");
  const [notice, setNotice] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  const all = useMemo(() => (connectors.state.status === "ready" ? connectors.state.data : []), [connectors.state]);
  const shown = all.filter((c) => (filter === "all" || c.connected) && c.name.toLowerCase().includes(query.trim().toLowerCase()));
  const automatable = all.filter((c) => c.connected && c.write && c.actions.length > 0);

  function refresh() { automations.reload(); connectors.reload(); }

  async function act(run: () => Promise<unknown>, done?: string) {
    setError(null); setNotice(null);
    try { await run(); if (done) setNotice(done); refresh(); } catch (e) { setError(errorText(e, "That did not work. Please try again.")); }
  }

  return (
    <>
      <PageHeader title="Connectors">Every app Daksha can reach, what it can do there, and automations that run an action for you on a schedule.</PageHeader>
      {notice && <p role="status" className="mb-3 text-sm text-muted">{notice}</p>}
      {error && <p role="alert" className="mb-3 text-sm text-danger">{error}</p>}

      <section aria-labelledby="auto-h" className="mb-8">
        <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
          <h2 id="auto-h" className="text-lg font-semibold">Automations</h2>
          {!creating && <button type="button" className={buttonClass} onClick={() => setCreating(true)} disabled={automatable.length === 0}>New automation</button>}
        </div>
        {automatable.length === 0 && <p className="mb-3 text-sm text-muted">Connect an app and turn on full access for it to automate its actions.</p>}
        {creating && <NewAutomation connectors={automatable} onCancel={() => setCreating(false)} onSaved={() => { setCreating(false); setNotice("Automation created."); refresh(); }} />}
        {automations.state.status === "loading" && <Loading />}
        {automations.state.status === "error" && <ErrorState error={automations.state.error} onRetry={automations.reload} />}
        {automations.state.status === "ready" && (automations.state.data.length === 0 ? <EmptyState>No automations yet.</EmptyState> : (
          <ul className={listClass}>
            {automations.state.data.map((a) => (
              <li key={a.id} className="flex flex-wrap items-center gap-3 px-5 py-3.5">
                <div className="min-w-0 flex-1">
                  <p className="flex flex-wrap items-center gap-2 font-semibold">{a.name} {!a.enabled && <Chip tone="plain">Paused</Chip>} {a.lastStatus === "failed" && <Chip tone="pink">Last run failed</Chip>} {a.lastStatus === "ok" && <Chip tone="lime">Last run worked</Chip>}</p>
                  <p className="mt-0.5 text-sm text-muted">{a.appName} · {a.actionLabel} · {scheduleText(a)}</p>
                  <p className="text-xs text-muted">{a.enabled ? `Next: ${when(a.nextRunUtc)}` : "Not scheduled"} · Last: {when(a.lastRunUtc)}{a.lastMessage ? ` — ${a.lastMessage}` : ""}</p>
                </div>
                <button type="button" className={secondaryButtonClass} onClick={() => act(async () => { const r = await api.runConnectorAutomation(a.id); setNotice(r.ok ? `Ran: ${r.message}` : ""); if (!r.ok) setError(r.message); }, undefined)}>Run now</button>
                <button type="button" className={secondaryButtonClass} onClick={() => act(() => api.setConnectorAutomation(a.id, !a.enabled))}>{a.enabled ? "Pause" : "Resume"}</button>
                <button type="button" className={secondaryButtonClass} aria-label={`Delete ${a.name}`} onClick={() => { if (window.confirm(`Delete "${a.name}"?`)) void act(() => api.deleteConnectorAutomation(a.id), "Automation deleted."); }}>Delete</button>
              </li>
            ))}
          </ul>
        ))}
      </section>

      <section aria-labelledby="conn-h">
        <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
          <h2 id="conn-h" className="text-lg font-semibold">Connectors</h2>
          <div className="flex flex-wrap items-center gap-2">
            <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder="Search connectors" aria-label="Search connectors" className={`${inputClass} !w-56`} />
            <button type="button" className={filter === "connected" ? buttonClass : secondaryButtonClass} onClick={() => setFilter("connected")}>Connected</button>
            <button type="button" className={filter === "all" ? buttonClass : secondaryButtonClass} onClick={() => setFilter("all")}>All</button>
          </div>
        </div>
        {connectors.state.status === "loading" && <Loading />}
        {connectors.state.status === "error" && <ErrorState error={connectors.state.error} onRetry={connectors.reload} />}
        {connectors.state.status === "ready" && (shown.length === 0 ? <EmptyState>{filter === "connected" ? <>Nothing is connected yet. <Link href="/apps" className="underline">Connect an app</Link>.</> : "No connector matches."}</EmptyState> : (
          <ul className="grid gap-3 md:grid-cols-2">{shown.map((c) => <ConnectorCard key={c.key} c={c} />)}</ul>
        ))}
      </section>
    </>
  );
}

function ConnectorCard({ c }: { c: Connector }) {
  const [open, setOpen] = useState(false);
  return (
    <li className={`${tileClass} p-4`}>
      <div className="flex items-start gap-3">
        <BrandIcon icon={c.icon} color={c.color} />
        <div className="min-w-0 flex-1">
          <p className="flex flex-wrap items-center gap-2 font-semibold">{c.name} {c.connected ? <Chip tone="lime">{c.write ? "Full access" : "Read-only"}</Chip> : <Chip tone="plain">Not connected</Chip>}</p>
          <p className="text-sm text-muted">{c.account}</p>
        </div>
        <button type="button" className="text-sm font-semibold underline" aria-expanded={open} onClick={() => setOpen(!open)}>{open ? "Hide details" : "Details"}</button>
      </div>
      {open && (
        <dl className="mt-3 grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 text-sm">
          <dt className="text-muted">Account</dt><dd>{c.connected ? c.accountName || "Connected" : "Not connected"}</dd>
          {c.updatedAtUtc && <><dt className="text-muted">Updated</dt><dd>{when(c.updatedAtUtc)}</dd></>}
          <dt className="text-muted">Sign-in</dt><dd>{c.auth === "oauth" ? "Sign in with the provider" : c.auth === "credentials" ? "Your own keys" : c.auth}</dd>
          <dt className="text-muted">Can read</dt><dd>{c.views} {c.views === 1 ? "list" : "lists"}</dd>
          <dt className="text-muted">Can do</dt><dd>{c.hasWrite && c.actions.length > 0 ? c.actions.map((a) => a.label).join(", ") : "Nothing. Read-only."}</dd>
          <dt className="text-muted">Automations</dt><dd>{c.automations}</dd>
        </dl>
      )}
      <p className="mt-3 text-sm"><Link href={`/apps/${c.key}`} className="font-semibold underline">{c.connected ? `Open ${c.name}` : `Connect ${c.name}`}</Link></p>
    </li>
  );
}

function NewAutomation({ connectors, onCancel, onSaved }: { connectors: Connector[]; onCancel: () => void; onSaved: () => void }) {
  const [appKey, setAppKey] = useState(connectors[0]?.key ?? "");
  const connector = connectors.find((c) => c.key === appKey) ?? connectors[0];
  const [actionId, setActionId] = useState("");
  const action = connector?.actions.find((a) => a.id === actionId) ?? connector?.actions[0];
  const [inputs, setInputs] = useState<Record<string, string>>({});
  const [name, setName] = useState("");
  const [frequency, setFrequency] = useState<"hourly" | "daily" | "weekly">("daily");
  const [time, setTime] = useState("09:00");
  const [weekday, setWeekday] = useState("1");
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function save(e: FormEvent) {
    e.preventDefault();
    if (!connector || !action) return;
    const [h, m] = time.split(":").map(Number);
    setSaving(true); setError(null);
    try {
      await api.createConnectorAutomation({ appKey: connector.key, actionId: action.id, name, frequency, hour: h || 0, minute: m || 0, weekday: Number(weekday), tzOffsetMinutes: -new Date().getTimezoneOffset(), inputs });
      onSaved();
    } catch (err) { setError(errorText(err, "Could not save the automation.")); } finally { setSaving(false); }
  }

  if (!connector || !action) return null;
  return (
    <form onSubmit={save} className={`${tileClass} mb-4 grid gap-4 p-5`} aria-label="New automation">
      <div className="grid gap-4 md:grid-cols-2">
        <div><span className="mb-1 block text-sm font-semibold">Connector</span>
          <Dropdown value={connector.key} options={connectors.map((c) => ({ value: c.key, label: c.name }))} onChange={(v) => { setAppKey(v); setActionId(""); setInputs({}); }} searchable /></div>
        <div><span className="mb-1 block text-sm font-semibold">What to do</span>
          <Dropdown value={action.id} options={connector.actions.map((a) => ({ value: a.id, label: a.label }))} onChange={(v) => { setActionId(v); setInputs({}); }} /></div>
      </div>
      {action.hint && <p className="text-xs text-muted">{action.hint}</p>}
      {action.inputs.map((i) => <InputField key={`${connector.key}-${action.id}-${i.key}`} appKey={connector.key as ProviderAppKey} input={i} value={inputs[i.key] ?? i.default ?? ""} onChange={(v) => setInputs({ ...inputs, [i.key]: v })} idPrefix="auto" />)}
      <div className="grid gap-4 md:grid-cols-3">
        <div><span className="mb-1 block text-sm font-semibold">How often</span>
          <Dropdown value={frequency} options={[{ value: "hourly", label: "Every hour" }, { value: "daily", label: "Every day" }, { value: "weekly", label: "Every week" }]} onChange={(v) => setFrequency(v as typeof frequency)} /></div>
        {frequency === "weekly" && <div><span className="mb-1 block text-sm font-semibold">On</span><Dropdown value={weekday} options={DAYS.map((d, i) => ({ value: String(i), label: d }))} onChange={setWeekday} /></div>}
        <div><label htmlFor="auto-time" className="mb-1 block text-sm font-semibold">{frequency === "hourly" ? "At minute (the time's minutes are used)" : "At"}</label>
          <input id="auto-time" type="time" value={time} onChange={(e) => setTime(e.target.value)} required className={inputClass} /></div>
      </div>
      <div><label htmlFor="auto-name" className="mb-1 block text-sm font-semibold">Name <span className="font-normal text-muted">(optional)</span></label>
        <input id="auto-name" value={name} onChange={(e) => setName(e.target.value)} maxLength={80} placeholder={`${connector.name}: ${action.label}`} className={inputClass} /></div>
      <p className="text-xs text-muted">This runs without asking each time, using the full access you gave {connector.name}. It is paused after 5 failed runs in a row. Times use this device&apos;s time zone.</p>
      {error && <p role="alert" className="text-sm text-danger">{error}</p>}
      <div className="flex gap-2"><button type="submit" disabled={saving} className={buttonClass}>{saving ? "Saving…" : "Save automation"}</button><button type="button" className={secondaryButtonClass} onClick={onCancel}>Cancel</button></div>
    </form>
  );
}
