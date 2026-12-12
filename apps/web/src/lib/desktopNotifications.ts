/**
 * Desktop (operating system) notifications. One switch per browser, because the permission is granted per browser:
 * on as soon as it is allowed, until the person turns it off here.
 */
export type DesktopState = "unsupported" | "blocked" | "ask" | "off" | "on";

const KEY = "daksh:desktop-notifications";
const listeners = new Set<() => void>();
const changed = () => listeners.forEach((l) => l());

function stored(): string | null {
  try { return window.localStorage.getItem(KEY); } catch { return null; }
}
function store(value: "on" | "off") {
  try { window.localStorage.setItem(KEY, value); } catch { /* private window: the choice lasts until reload */ }
}

export function desktopState(): DesktopState {
  if (typeof Notification === "undefined") return "unsupported";
  if (Notification.permission === "denied") return "blocked";
  if (Notification.permission !== "granted") return "ask";
  return stored() === "off" ? "off" : "on";
}

export function subscribeDesktop(onChange: () => void): () => void {
  listeners.add(onChange);
  return () => listeners.delete(onChange);
}

/** Turning on asks the browser for permission the first time, so it must be called from a click. */
export async function setDesktopNotifications(on: boolean): Promise<void> {
  if (on && typeof Notification !== "undefined" && Notification.permission === "default") await Notification.requestPermission();
  store(on ? "on" : "off");
  changed();
}

/** Raises a system notification when Daksh is not the window in front (in front, the on-screen pop-up is enough).
 *  Clicking it brings Daksh forward and runs <paramref name="onOpen" />. */
export function showDesktop(title: string, body: string, tag: string, onOpen?: () => void): void {
  if (desktopState() !== "on" || document.hasFocus()) return;
  try {
    const n = new Notification(title, { body, tag, icon: "/daksha-lotus.svg" });
    n.onclick = () => { window.focus(); onOpen?.(); n.close(); };
  } catch {
    /* some mobile browsers only allow notifications from a service worker */
  }
}
