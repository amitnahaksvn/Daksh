import { afterEach, describe, expect, it, vi } from "vitest";
import { desktopState, setDesktopNotifications, showDesktop } from "./desktopNotifications";

const raised: string[] = [];
function fakeNotification(permission: NotificationPermission) {
  class Fake {
    static permission = permission;
    static requestPermission = vi.fn(async () => { Fake.permission = "granted"; return "granted" as const; });
    constructor(title: string) { raised.push(title); }
  }
  vi.stubGlobal("Notification", Fake);
  return Fake;
}
const data = new Map<string, string>();
Object.defineProperty(window, "localStorage", { value: { getItem: (k: string) => data.get(k) ?? null, setItem: (k: string, v: string) => void data.set(k, v) }, configurable: true });

afterEach(() => { raised.length = 0; data.clear(); vi.unstubAllGlobals(); vi.restoreAllMocks(); });

describe("desktop notifications", () => {
  it("asks for permission when turned on, then notifies only while Daksh is in the background", async () => {
    const fake = fakeNotification("default");
    expect(desktopState()).toBe("ask");
    await setDesktopNotifications(true);
    expect(fake.requestPermission).toHaveBeenCalled();
    expect(desktopState()).toBe("on");

    const focus = vi.spyOn(document, "hasFocus").mockReturnValue(true);
    showDesktop("Seen on screen", "hi", "a");
    focus.mockReturnValue(false);
    showDesktop("From the background", "hi", "b");
    expect(raised).toEqual(["From the background"]);
  });

  it("stays quiet once turned off", async () => {
    fakeNotification("granted");
    vi.spyOn(document, "hasFocus").mockReturnValue(false);
    await setDesktopNotifications(false);
    showDesktop("No", "hi", "a");
    expect(raised).toEqual([]);
  });
});
