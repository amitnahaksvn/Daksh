"use client";
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import type { TouchEvent } from "react";
import { createPortal } from "react-dom";

// The pieces both the WhatsApp and the Telegram thread share, so the two behave the same.

function useEscape(onEscape: () => void) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onEscape();
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [onEscape]);
}

/** A menu next to its button that is always fully on screen: it is drawn over the whole page (so a scrolling thread or a small
 *  chat window cannot cut it off), opens below the button when it fits there and above it when it does not. */
export function Popup({ anchor, onClose, width = 176, children }: { anchor: HTMLElement; onClose: () => void; width?: number; children: React.ReactNode }) {
  useEscape(onClose);
  // Measured on every render: the menu changes size as it moves between its pages (actions, reactions, delete).
  const place = (el: HTMLDivElement | null) => {
    if (!el) return;
    const gap = 4, edge = 8;
    const at = anchor.getBoundingClientRect();
    const height = el.scrollHeight;
    const below = window.innerHeight - at.bottom - gap - edge;
    const above = at.top - gap - edge;
    const down = height <= below || below >= above;
    const shown = Math.min(height, Math.max(down ? below : above, 120));
    el.style.maxHeight = `${shown}px`;
    el.style.top = `${Math.max(edge, down ? at.bottom + gap : at.top - gap - shown)}px`;
    el.style.left = `${Math.min(Math.max(edge, at.right - width), Math.max(edge, window.innerWidth - width - edge))}px`;
  };
  return createPortal(
    <>
      <button type="button" aria-label="Close menu" onClick={onClose} className="fixed inset-0 z-[1000] cursor-default" />
      <div ref={place} role="menu" style={{ width }} className="fixed z-[1001] overflow-y-auto rounded-xl border border-line bg-surface p-1 text-text shadow-[var(--shadow)]">{children}</div>
    </>, document.body);
}

/** A photo in a message. Clicking it opens it full screen over the chat, the way messengers do, never in another tab. */
export function ChatPhoto({ src, alt, sticker = false, onLoad }: { src: string; alt: string; sticker?: boolean; onLoad?: () => void }) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <button type="button" onClick={() => setOpen(true)} aria-label={`View ${alt}`} className="mb-1 block max-w-full cursor-zoom-in">
        {/* eslint-disable-next-line @next/next/no-img-element */}
        <img src={src} onLoad={onLoad} alt={alt} className={`rounded-md ${sticker ? "max-h-32 object-contain" : "max-h-72 min-w-40 max-w-full object-cover"}`} />
      </button>
      {open && <PhotoViewer src={src} alt={alt} onClose={() => setOpen(false)} />}
    </>
  );
}

function PhotoViewer({ src, alt, onClose }: { src: string; alt: string; onClose: () => void }) {
  useEscape(onClose);
  const button = "flex h-10 w-10 items-center justify-center rounded-full text-xl text-white hover:bg-white/15";
  return createPortal(
    <div role="dialog" aria-modal="true" aria-label={alt} className="fixed inset-0 z-[1100] flex flex-col bg-black/95">
      <div className="flex shrink-0 justify-end gap-1 p-3">
        <a href={src} download="photo" aria-label="Download" title="Download" className={button}>⤓</a>
        <button type="button" onClick={onClose} aria-label="Close photo" title="Close" className={button} autoFocus>✕</button>
      </div>
      <div className="flex min-h-0 flex-1 items-center justify-center p-4" onClick={(e) => { if (e.target === e.currentTarget) onClose(); }}>
        {/* eslint-disable-next-line @next/next/no-img-element */}
        <img src={src} alt={alt} className="max-h-full max-w-full object-contain" />
      </div>
    </div>, document.body);
}

/** A shared place: a small map in the bubble, which opens in Maps when clicked. The map is drawn by OpenStreetMap. */
export function LocationCard({ latitude, longitude, name }: { latitude: number; longitude: number; name?: string | null }) {
  if (!(Math.abs(latitude) <= 90 && Math.abs(longitude) <= 180)) return null;
  const box = [longitude - 0.005, latitude - 0.003, longitude + 0.005, latitude + 0.003].map((n) => n.toFixed(6)).join(",");
  const point = `${latitude.toFixed(6)},${longitude.toFixed(6)}`;
  return (
    <a href={`https://www.google.com/maps/search/?api=1&query=${point}`} target="_blank" rel="noopener noreferrer" aria-label={`Open ${name || "location"} in Maps`} className="mb-1 block w-64 max-w-full overflow-hidden rounded-md bg-black/10">
      <iframe src={`https://www.openstreetmap.org/export/embed.html?bbox=${box}&layer=mapnik&marker=${point}`} title="Map" loading="lazy" referrerPolicy="no-referrer" tabIndex={-1} className="pointer-events-none block h-36 w-full border-0" />
      <span className="block truncate px-2 py-1 text-xs font-semibold">📍 {name || "Open in Maps"}</span>
    </a>
  );
}

/** Image types a browser can draw, so a photo sent "as a file" still shows as a photo. */
export const isViewableImage = (mimeType?: string | null) => /^image\/(jpeg|png|gif|webp)$/.test(mimeType ?? "");

/** The reply arrow beside a bubble: on hover with a mouse, always there on touch screens. */
export function ReplyButton({ fromMe, onReply }: { fromMe: boolean; onReply: () => void }) {
  return (
    <button type="button" onClick={onReply} aria-label="Reply to message" title="Reply"
      className={`absolute top-1/2 flex h-7 w-7 -translate-y-1/2 items-center justify-center rounded-full bg-surface-2 text-sm text-muted opacity-0 shadow-sm transition-opacity hover:text-text focus:opacity-100 group-hover:opacity-100 [@media(hover:none)]:opacity-70 ${fromMe ? "right-full mr-1.5" : "left-full ml-1.5"}`}>↩</button>
  );
}

/** Replying the quick ways messengers allow: double-click a message, or swipe it to the right on a touch screen. */
export function useReplyGestures(onReply: () => void) {
  const from = useRef<{ x: number; y: number } | null>(null);
  return {
    onDoubleClick: onReply,
    onTouchStart: (e: TouchEvent) => { from.current = { x: e.touches[0].clientX, y: e.touches[0].clientY }; },
    onTouchEnd: (e: TouchEvent) => {
      const start = from.current;
      from.current = null;
      if (!start) return;
      const dx = e.changedTouches[0].clientX - start.x;
      if (dx > 60 && Math.abs(e.changedTouches[0].clientY - start.y) < 40) onReply();
    },
  };
}

const NEAR_BOTTOM_PX = 80;

/** Scrolls a thread the way WhatsApp does: it opens at the newest message and follows new ones while you are at the bottom
 *  (or sent them yourself). While you are reading further up it stays put and offers a button with the number waiting. */
export function useChatScroll(messages: { messageId: string; fromMe: boolean }[] | null) {
  const scrollRef = useRef<HTMLDivElement>(null);
  const atBottom = useRef(true);
  const lastId = useRef<string | null>(null);
  const [away, setAway] = useState(false);
  const [unseen, setUnseen] = useState(0);

  const toBottom = useCallback(() => {
    const el = scrollRef.current;
    if (el) el.scrollTop = el.scrollHeight;
    atBottom.current = true;
    setAway(false);
    setUnseen(0);
  }, []);

  useLayoutEffect(() => {
    const last = messages?.[messages.length - 1];
    if (!last || last.messageId === lastId.current) return;
    const previous = messages.findIndex((m) => m.messageId === lastId.current);
    lastId.current = last.messageId;
    const fresh = previous < 0 ? [last] : messages.slice(previous + 1);
    if (atBottom.current || fresh.some((m) => m.fromMe)) toBottom();
    else setUnseen((n) => n + fresh.length);
  }, [messages, toBottom]);

  const onScroll = useCallback(() => {
    const el = scrollRef.current;
    if (!el) return;
    atBottom.current = el.scrollHeight - el.scrollTop - el.clientHeight < NEAR_BOTTOM_PX;
    setAway(!atBottom.current);
    if (atBottom.current) setUnseen(0);
  }, []);

  /** A photo or video that finishes loading grows the thread; a reader at the bottom stays there. */
  const keepAtBottom = useCallback(() => { if (atBottom.current) toBottom(); }, [toBottom]);

  return { scrollRef, onScroll, keepAtBottom, toBottom, away, unseen };
}

export function JumpToLatest({ unseen, onClick }: { unseen: number; onClick: () => void }) {
  return (
    <button type="button" onClick={onClick} aria-label={unseen > 0 ? `${unseen} new, jump to latest` : "Jump to latest"}
      className="absolute bottom-3 right-3 z-[5] flex h-9 min-w-9 items-center justify-center gap-1 rounded-full border border-line bg-surface px-2 text-text shadow-[var(--shadow)]">
      {unseen > 0 && <span className="flex h-5 min-w-5 items-center justify-center rounded-full bg-accent px-1 text-[10px] font-bold text-accent-contrast">{unseen}</span>}
      <span aria-hidden>↓</span>
    </button>
  );
}

/** Brings the original of a quoted message into view and flashes it. */
export function showMessage(thread: HTMLElement | null, messageId: string) {
  const el = Array.from(thread?.querySelectorAll<HTMLElement>("[data-message-id]") ?? []).find((x) => x.dataset.messageId === messageId);
  if (!el) return;
  el.scrollIntoView?.({ block: "center", behavior: "smooth" });
  el.animate?.([{ filter: "brightness(1.45)" }, { filter: "none" }], { duration: 1200 });
}
