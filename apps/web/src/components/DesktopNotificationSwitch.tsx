"use client";
import { useSyncExternalStore } from "react";
import { desktopState, setDesktopNotifications, subscribeDesktop, type DesktopState } from "@/lib/desktopNotifications";

/** Turns this browser's desktop notifications on or off, and says what to do when the browser has them blocked. */
export function DesktopNotificationSwitch() {
  const state = useSyncExternalStore<DesktopState>(subscribeDesktop, desktopState, () => "unsupported");
  if (state === "unsupported") return <p className="text-xs text-muted">This browser cannot show desktop notifications.</p>;
  if (state === "blocked") return <p className="text-xs text-danger">Notifications are blocked. Allow them for this site in your browser&rsquo;s settings.</p>;
  const on = state === "on";
  return (
    <button type="button" role="switch" aria-checked={on} onClick={() => void setDesktopNotifications(!on)}
      className={`whitespace-nowrap rounded-full px-3 py-1 text-xs font-semibold ${on ? "bg-accent text-accent-contrast" : "border border-line bg-surface text-text"}`}>
      {on ? "Desktop notifications on ✓" : "Turn on desktop notifications"}
    </button>
  );
}
