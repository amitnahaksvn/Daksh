import { cleanup, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ConnectorsClient, scheduleText } from "./ConnectorsClient";
import { api, type Connector, type ConnectorAutomation } from "@/lib/api";

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

const readwise: Connector = {
  key: "readwise", name: "Readwise", icon: "mono:RW", color: "#F5C400", account: "Your highlights", auth: "credentials", hasWrite: true, connected: true, accountName: "Readwise", write: true, updatedAtUtc: "2026-12-01T10:00:00Z", views: 3,
  actions: [{ id: "save", label: "Save an article to Reader", hint: null, inputs: [{ key: "url", label: "Address", kind: "url", placeholder: null, required: true, options: null, optionsView: null, default: null, hint: null }] }], automations: 1,
};
const weather: Connector = { ...readwise, key: "weather", name: "Weather", connected: false, write: false, hasWrite: false, actions: [], automations: 0, accountName: null, updatedAtUtc: null };
const auto: ConnectorAutomation = { id: "a1", appKey: "readwise", appName: "Readwise", actionId: "save", actionLabel: "Save an article to Reader", name: "Morning read", inputs: {}, frequency: "daily", hour: 9, minute: 0, weekday: 0, enabled: true, nextRunUtc: "2026-12-03T03:30:00Z", lastRunUtc: null, lastStatus: "failed", lastMessage: "Connect Readwise to continue." };

describe("scheduleText", () => {
  it("describes each frequency", () => {
    expect(scheduleText({ frequency: "hourly", hour: 0, minute: 5, weekday: 0 })).toBe("Every hour at :05");
    expect(scheduleText({ frequency: "daily", hour: 9, minute: 0, weekday: 0 })).toBe("Every day at 09:00");
    expect(scheduleText({ frequency: "weekly", hour: 18, minute: 30, weekday: 1 })).toBe("Every Monday at 18:30");
  });
});

describe("ConnectorsClient", () => {
  it("lists connected connectors with details and hides the rest until All is chosen", async () => {
    vi.spyOn(api, "connectors").mockResolvedValue([readwise, weather]);
    vi.spyOn(api, "connectorAutomations").mockResolvedValue([auto]);
    render(<ConnectorsClient />);
    expect(await screen.findByText("Full access")).toBeInTheDocument();
    expect(screen.queryByText("Weather")).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Details" }));
    expect(screen.getByText("3 lists")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "All" }));
    expect(screen.getByText("Weather")).toBeInTheDocument();
    expect(screen.getByText("Not connected")).toBeInTheDocument();
  });

  it("shows automations with their last result and runs, pauses and deletes them", async () => {
    vi.spyOn(api, "connectors").mockResolvedValue([readwise]);
    vi.spyOn(api, "connectorAutomations").mockResolvedValue([auto]);
    const run = vi.spyOn(api, "runConnectorAutomation").mockResolvedValue({ ok: true, message: "Saved." });
    const pause = vi.spyOn(api, "setConnectorAutomation").mockResolvedValue(undefined);
    const del = vi.spyOn(api, "deleteConnectorAutomation").mockResolvedValue(undefined);
    vi.spyOn(window, "confirm").mockReturnValue(true);
    render(<ConnectorsClient />);
    expect(await screen.findByText("Morning read")).toBeInTheDocument();
    expect(screen.getByText("Last run failed")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Run now" }));
    await waitFor(() => expect(run).toHaveBeenCalledWith("a1"));
    await userEvent.click(screen.getByRole("button", { name: "Pause" }));
    expect(pause).toHaveBeenCalledWith("a1", false);
    await userEvent.click(screen.getByRole("button", { name: "Delete Morning read" }));
    expect(del).toHaveBeenCalledWith("a1");
  });

  it("creates an automation from a connected, full-access connector", async () => {
    vi.spyOn(api, "connectors").mockResolvedValue([readwise, weather]);
    vi.spyOn(api, "connectorAutomations").mockResolvedValue([]);
    const create = vi.spyOn(api, "createConnectorAutomation").mockResolvedValue(auto);
    render(<ConnectorsClient />);
    await userEvent.click(await screen.findByRole("button", { name: "New automation" }));
    await userEvent.type(screen.getByLabelText("Address"), "https://example.com/a");
    await userEvent.click(screen.getByRole("button", { name: "Save automation" }));
    await waitFor(() => expect(create).toHaveBeenCalled());
    expect(create.mock.calls[0][0]).toMatchObject({ appKey: "readwise", actionId: "save", frequency: "daily", hour: 9, minute: 0, inputs: { url: "https://example.com/a" } });
  });
});
