"use client";
import { useCallback, useEffect, useRef, useState } from "react";
import { ErrorState, Loading } from "@/components/ui";
import { api, ApiError, type AppDetail, type ConnectionStatusDto } from "@/lib/api";

export type ChatApp = "whatsapp" | "telegram";

/** What to call one linked account: the phone number for WhatsApp, the username or name for Telegram. */
export function accountName(app: ChatApp, identifier: string | null | undefined): string {
  if (!identifier) return "New account";
  return app === "whatsapp" ? identifier.split(/[:@]/)[0] : identifier;
}

const REFRESH_MS = 3000;

/** The account switcher above a messaging app's connect panel: pick a linked account, or add another one. */
export function ChatAccounts({ app, panel: Panel }: { app: ChatApp; panel: React.ComponentType<{ detail: AppDetail; onChanged: () => void }> }) {
  const [catalog, setCatalog] = useState<AppDetail["catalog"] | null>(null);
  const [accounts, setAccounts] = useState<ConnectionStatusDto[] | null>(null);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [loadError, setLoadError] = useState<Error | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  /** The account on screen, and the one the person just removed themselves (whose disappearance needs no explaining). */
  const shownId = useRef<string | null>(null);
  const removedId = useRef<string | null>(null);

  const reload = useCallback(async () => {
    try {
      const [detail, list] = await Promise.all([api.appDetail(app), api.appConnections(app)]);
      setCatalog(detail.catalog);
      setAccounts(list);
      setLoadError(null);
      const gone = shownId.current;
      if (gone && !list.some((a) => a.connectionId === gone)) {
        shownId.current = null;
        setSelectedId(null);
        // An account that vanished on its own was turned down (for example, it was already linked): say why.
        if (gone !== removedId.current) {
          const why = await api.getConnectionStatus(gone).catch(() => null);
          if (why?.lastError) setNotice(why.lastError);
        }
      }
    } catch (err) {
      setLoadError(err as Error);
    }
  }, [app]);

  useEffect(() => {
    const first = setTimeout(() => void reload(), 0);
    const interval = setInterval(() => void reload(), REFRESH_MS);
    return () => { clearTimeout(first); clearInterval(interval); };
  }, [reload]);

  const selected = accounts?.find((a) => a.connectionId === selectedId) ?? accounts?.[0] ?? null;
  useEffect(() => { shownId.current = selected?.connectionId ?? null; }, [selected?.connectionId]);

  async function run(work: () => Promise<void>, failure: string) {
    setBusy(true);
    setNotice(null);
    try {
      await work();
      await reload();
    } catch (err) {
      setNotice(err instanceof ApiError ? err.message : failure);
    } finally {
      setBusy(false);
    }
  }

  const add = () => run(async () => {
    const result = await (app === "whatsapp" ? api.connectWhatsApp({ add: true }) : api.connectTelegram({ add: true }));
    shownId.current = null;
    setSelectedId(result.connectionId);
  }, "Could not add an account. Please try again.");

  const remove = (connectionId: string) => run(async () => {
    removedId.current = connectionId;
    await api.disconnectApp(connectionId);
  }, "Could not remove the account. Please try again.");

  const onChanged = useCallback(() => {
    removedId.current = shownId.current;
    void reload();
  }, [reload]);

  if (!catalog || !accounts) return loadError ? <ErrorState error={loadError} onRetry={() => void reload()} /> : <Loading />;

  return (
    <div>
      {accounts.length > 0 && (
        <div className="mb-5 flex flex-wrap items-center gap-2" role="group" aria-label={`${catalog.name} accounts`}>
          {accounts.map((a) => (
            <button
              key={a.connectionId}
              type="button"
              aria-pressed={a.connectionId === selected?.connectionId}
              onClick={() => setSelectedId(a.connectionId)}
              className={`rounded-full px-3 py-1 text-sm font-semibold ${a.connectionId === selected?.connectionId ? "bg-accent text-accent-contrast" : "border border-line bg-surface-2 text-text"}`}
            >
              {accountName(app, a.accountIdentifier)}
              {a.status !== "Connected" && <span className="ml-1 opacity-70">({a.status === "Connecting" ? "connecting" : "offline"})</span>}
            </button>
          ))}
          {accounts.some((a) => a.status === "Connected") && (
            <button type="button" onClick={add} disabled={busy} className="rounded-full border border-dashed border-line px-3 py-1 text-sm font-semibold disabled:opacity-50">
              + Add account
            </button>
          )}
          {selected && selected.status !== "Connected" && (
            <button type="button" onClick={() => void remove(selected.connectionId)} disabled={busy} className="ml-auto rounded-full bg-danger-bg px-3 py-1 text-sm font-semibold text-danger disabled:opacity-50">
              Remove this account
            </button>
          )}
        </div>
      )}
      {notice && <p role="alert" className="mb-4 rounded-[1.25rem] bg-danger-bg p-4 text-sm text-danger">{notice}</p>}
      <Panel key={selected?.connectionId ?? "none"} detail={{ catalog, connection: selected }} onChanged={onChanged} />
    </div>
  );
}
