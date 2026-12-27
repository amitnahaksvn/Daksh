import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { api, ApiError } from "@/lib/api";
import { GmailConnectCard } from "./GmailConnectCard";

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

describe("Gmail consent", () => {
  it("asks for full access only when selected and accepts only its own popup on the local origin", async () => {
    const popup = { location: { href: "" }, closed: false, close: vi.fn() } as unknown as Window;
    vi.spyOn(window, "open").mockReturnValue(popup);
    const start = vi.spyOn(api, "connectGmail").mockResolvedValue({ authorizationUrl: "https://example.invalid/authorize" });
    const connected = vi.fn();
    render(<GmailConnectCard onConnected={connected} />);
    const full = screen.getByRole("checkbox", { name: /Full Gmail access/i });
    expect(full).not.toBeChecked();
    await userEvent.click(full);
    await userEvent.click(screen.getByRole("button", { name: /Continue with Google/ }));
    expect(start).toHaveBeenCalledWith("gmail_full");
    await waitFor(() => expect(popup.location.href).toContain("example.invalid"));
    const data = { type: "daksh-gmail-oauth", result: "connected" };
    const origin = window.location.origin;
    fireEvent(window, new MessageEvent("message", { data, origin: "https://example.invalid", source: popup }));
    fireEvent(window, new MessageEvent("message", { data, origin, source: window }));
    expect(connected).not.toHaveBeenCalled();
    fireEvent(window, new MessageEvent("message", { data, origin, source: popup }));
    expect(connected).toHaveBeenCalledTimes(1);
  });

  it.each([false, true])("keeps Calendar separate and explains missing server configuration (calendar=%s)", async (calendar) => {
    const popup = { close: vi.fn() };
    vi.spyOn(window, "open").mockReturnValue(popup as unknown as Window);
    const start = vi.spyOn(api, "connectGmail").mockRejectedValue(new ApiError(503, "Unavailable"));
    render(<GmailConnectCard calendar={calendar} onConnected={vi.fn()} />);
    if (calendar) expect(screen.queryByRole("checkbox")).toBeNull();
    await userEvent.click(screen.getByRole("button", { name: /Continue with Google/ }));
    expect(start).toHaveBeenCalledWith(calendar ? "calendar" : undefined);
    expect(await screen.findByRole("alert")).toHaveTextContent("contact your Daksha administrator");
    expect(popup.close).toHaveBeenCalled();
    expect(screen.queryByRole("textbox")).toBeNull();
  });
});
