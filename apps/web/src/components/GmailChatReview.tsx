"use client";
import { useEffect, useState } from "react";
import { readAttachment, MAX_ATTACHMENT_BYTES } from "@/lib/gmailAttachments";
import { api, type GmailReview } from "@/lib/api";
import { gmailControl, type GmailAccount } from "@/lib/gmailControl";
import { buttonClass, inputClass, secondaryButtonClass } from "./ui";

export function ChatMailbox({ value, onChange }: { value?: string; onChange: (id?: string) => void }) {
  const [accounts, setAccounts] = useState<GmailAccount[]>([]);
  useEffect(() => {
    let active = true;
    void gmailControl.accounts().then((all) => {
      if (active) setAccounts(all.filter((a) => a.enabled));
    }).catch(() => { /* Other chat features work without Gmail. */ });
    return () => { active = false; };
  }, []);
  if (!accounts.length) return null;
  return (
    <label className="flex min-w-0 items-center gap-2 text-xs text-muted">
      Gmail
      <select className="min-w-0 max-w-full truncate rounded-lg border border-line bg-surface px-2 py-1 text-text"
        value={value ?? ""} onChange={(e) => onChange(e.target.value || undefined)}>
        <option value="">{accounts.length === 1 ? accounts[0].email : "All inboxes · review writes"}</option>
        {accounts.length > 1 && accounts.map((a) => <option key={a.id} value={a.id}>{a.email}</option>)}
      </select>
    </label>
  );
}

export function GmailChatReview({ review, onDone }: { review: GmailReview; onDone: (text: string) => void }) {
  const [to, setTo] = useState(review.to ?? "");
  const [subject, setSubject] = useState(review.subject ?? "");
  const [body, setBody] = useState(review.body ?? "");
  const [files, setFiles] = useState<File[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const destructive = ["deleteDraft", "deleteLabel", "deleteFilter", "permanentDelete"].includes(review.action);
  const needsTo = ["send", "forward"].includes(review.action);
  const oversized = files.length > 10 || files.reduce((n, f) => n + f.size, 0) > MAX_ATTACHMENT_BYTES;
  const invalid = oversized || (review.needsFiles && !files.length) || (needsTo && !to.trim()) || (review.action === "send" && !subject.trim()) ||
    (review.editBody && review.action !== "forward" && !body.trim());

  async function decide(confirm: boolean) {
    if (busy) return;
    setBusy(true);
    try {
      const result = await api.decideGmail(review.id, confirm ? {
        confirm, attachments: files.length ? await Promise.all(files.map(readAttachment)) : undefined, to: review.editTo ? to : undefined, subject: review.editSubject ? subject : undefined, body: review.editBody ? body : undefined,
      } : { confirm });
      onDone(result.reply);
    } catch (e) {
      setError(e instanceof Error ? e.message : "Gmail didn't confirm the request. Check your mailbox before retrying.");
    } finally { setBusy(false); }
  }
  return (
    <section aria-label="Review Gmail action" className="mt-3 w-full space-y-3 rounded-xl border border-line bg-surface p-3 text-sm sm:min-w-80">
      <div>
        <p className="font-semibold">{review.label}</p>
        <p className="break-all text-xs text-muted">{review.account}</p>
      </div>
      {review.target && <p className="break-words">{review.target}</p>}
      {(review.editTo || review.to) && <label className="block">To
        <input className={inputClass + " mt-1 w-full"} value={to} readOnly={!review.editTo} onChange={(e) => setTo(e.target.value)} maxLength={1000} />
      </label>}
      {(review.editSubject || review.subject) && <label className="block">Subject
        <input className={inputClass + " mt-1 w-full"} value={subject} readOnly={!review.editSubject} onChange={(e) => setSubject(e.target.value)} maxLength={998} />
      </label>}
      {(review.editBody || review.body) && <label className="block">Email text
        <textarea rows={6} className={inputClass + " mt-1 w-full resize-y"} value={body} readOnly={!review.editBody} onChange={(e) => setBody(e.target.value)} maxLength={100000} />
      </label>}
      {["send", "reply", "replyAll", "forward", "createDraft", "updateDraft"].includes(review.action) && (
        <label className="block text-xs text-muted">
          {review.needsFiles ? "Attach the requested files" : "Add files (optional)"}
          <input type="file" multiple disabled={busy} className="mt-1 block max-w-full" onChange={(e) => setFiles(Array.from(e.target.files ?? []))} />
          {oversized && <span role="alert" className="text-danger">Choose up to 10 files totaling 14 MB or less.</span>}
        </label>
      )}
      {destructive && <p className="text-danger">This action cannot be undone.</p>}
      {error ? <p role="alert" className="text-danger">{error}</p> : <>
        <div className="flex flex-wrap gap-2">
          <button type="button" className={buttonClass} disabled={busy || invalid} onClick={() => void decide(true)}>{busy ? "Working…" : review.label}</button>
          <button type="button" className={secondaryButtonClass} disabled={busy} onClick={() => void decide(false)}>Cancel</button>
        </div>
        <p className="text-xs text-muted">Review available until {new Date(review.expiresAtUtc).toLocaleTimeString()} in this window.</p>
      </>}
    </section>
  );
}
