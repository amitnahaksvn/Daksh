import { act, cleanup, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ChatAccounts } from "./ChatAccounts";
import { api, type AppDetail } from "@/lib/api";

beforeEach(() => { vi.useFakeTimers(); });
afterEach(() => { cleanup(); vi.useRealTimers(); vi.restoreAllMocks(); });

const Panel = ({ detail }: { detail: AppDetail }) => <p>panel:{detail.connection?.connectionId ?? "none"}</p>;
const account = (connectionId: string, status: string, accountIdentifier: string | null) => ({ connectionId, status, accountIdentifier, lastError: null }) as never;
const tick = async (ms: number) => { await act(async () => { await vi.advanceTimersByTimeAsync(ms); }); };
const click = async (name: string) => { await act(async () => { screen.getByRole("button", { name }).click(); }); await tick(10); };

describe("Account switcher", () => {
  it("adds an account, shows its panel, and switches back", async () => {
    vi.spyOn(api, "appDetail").mockResolvedValue({ catalog: { name: "WhatsApp" }, connection: null } as never);
    const first = account("c1", "Connected", "919800000001:2@s.whatsapp.net");
    const list = vi.spyOn(api, "appConnections").mockResolvedValue([first]);
    const connect = vi.spyOn(api, "connectWhatsApp").mockImplementation(async () => {
      list.mockResolvedValue([first, account("c2", "Connecting", null)]);
      return { connectionId: "c2", status: "Connecting" };
    });
    render(<ChatAccounts app="whatsapp" panel={Panel} />);
    await tick(10);
    expect(screen.getByText("panel:c1")).toBeTruthy();

    await click("+ Add account");
    expect(connect).toHaveBeenCalledWith({ add: true });
    expect(screen.getByText("panel:c2")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Remove this account" })).toBeTruthy();

    await click("919800000001");
    expect(screen.getByText("panel:c1")).toBeTruthy();
  });

  it("says why when a new account is turned down", async () => {
    vi.spyOn(api, "appDetail").mockResolvedValue({ catalog: { name: "WhatsApp" }, connection: null } as never);
    const list = vi.spyOn(api, "appConnections").mockResolvedValue([account("c2", "Connecting", null)]);
    vi.spyOn(api, "getConnectionStatus").mockResolvedValue({ lastError: "That account is already connected." } as never);
    render(<ChatAccounts app="whatsapp" panel={Panel} />);
    await tick(10);

    list.mockResolvedValue([]);
    await tick(3100);
    expect(screen.getByRole("alert").textContent).toBe("That account is already connected.");
    expect(screen.getByText("panel:none")).toBeTruthy();
  });
});
