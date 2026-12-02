import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import { ConnectorsClient, scheduleText } from "./ConnectorsClient";
import { api, ApiError, type Connector, type ConnectorAutomation } from "@/lib/api";

beforeAll(() => { Element.prototype.scrollIntoView = vi.fn(); }); // jsdom has no scrollIntoView, which the dropdown uses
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

  it("shows an empty state, a hint when nothing can be automated, and links to connect apps", async () => {
    vi.spyOn(api, "connectors").mockResolvedValue([weather]);
    vi.spyOn(api, "connectorAutomations").mockResolvedValue([]);
    render(<ConnectorsClient />);
    expect(await screen.findByText("No automations yet.")).toBeInTheDocument();
    expect(screen.getByText(/turn on full access for it to automate/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "New automation" })).toBeDisabled();
    expect(screen.getByRole("link", { name: "Connect an app" })).toHaveAttribute("href", "/apps");
    await userEvent.click(screen.getByRole("button", { name: "All" }));
    await userEvent.type(screen.getByLabelText("Search connectors"), "zzz");
    expect(screen.getByText("No connector matches.")).toBeInTheDocument();
    await userEvent.clear(screen.getByLabelText("Search connectors"));
    await userEvent.click(screen.getByRole("button", { name: "Details" }));
    expect(screen.getByText("Nothing. Read-only.")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Connect Weather" })).toHaveAttribute("href", "/apps/weather");
    await userEvent.click(screen.getByRole("button", { name: "Connected" }));
    expect(screen.getByText(/Nothing is connected yet/)).toBeInTheDocument();
  });

  it("describes sign-in for each kind of connector and singular list counts", async () => {
    const oauth = { ...readwise, key: "strava", name: "Strava", auth: "oauth", views: 1, write: false, accountName: null, updatedAtUtc: null };
    const other = { ...readwise, key: "plex", name: "Plex", auth: "open", views: 2, write: true };
    vi.spyOn(api, "connectors").mockResolvedValue([readwise, oauth, other]);
    vi.spyOn(api, "connectorAutomations").mockResolvedValue([]);
    render(<ConnectorsClient />);
    await screen.findByText("Strava");
    for (const b of screen.getAllByRole("button", { name: "Details" })) await userEvent.click(b);
    expect(screen.getByText("Your own keys")).toBeInTheDocument();
    expect(screen.getByText("Sign in with the provider")).toBeInTheDocument();
    expect(screen.getByText("open")).toBeInTheDocument();
    expect(screen.getByText("1 list")).toBeInTheDocument();
    expect(screen.getByText("Read-only")).toBeInTheDocument();
    expect(screen.getAllByText("Connected").length).toBeGreaterThan(0);
    await userEvent.click(screen.getAllByRole("button", { name: "Hide details" })[0]);
  });

  it("reports load errors with a retry for both lists", async () => {
    const c = vi.spyOn(api, "connectors").mockRejectedValue(new Error("boom"));
    const a = vi.spyOn(api, "connectorAutomations").mockRejectedValue(new Error("boom"));
    render(<ConnectorsClient />);
    const retries = await screen.findAllByRole("button", { name: /retry|try again/i });
    expect(retries).toHaveLength(2);
    c.mockResolvedValue([readwise]); a.mockResolvedValue([]);
    await userEvent.click(retries[0]);
    await waitFor(() => expect(screen.queryAllByRole("button", { name: /retry|try again/i }).length).toBeLessThan(2));
  });

  it("shows the server's message when running, pausing or deleting fails, and a failed run's reason", async () => {
    vi.spyOn(api, "connectors").mockResolvedValue([readwise]);
    vi.spyOn(api, "connectorAutomations").mockResolvedValue([{ ...auto, enabled: false, lastStatus: null, lastMessage: null }]);
    vi.spyOn(api, "runConnectorAutomation").mockResolvedValue({ ok: false, message: "Readwise said no." });
    vi.spyOn(api, "setConnectorAutomation").mockRejectedValue(new ApiError(409, "Could not change it."));
    vi.spyOn(api, "deleteConnectorAutomation").mockRejectedValue(new Error("network"));
    vi.spyOn(window, "confirm").mockReturnValueOnce(false).mockReturnValue(true);
    render(<ConnectorsClient />);
    expect(await screen.findByText("Paused")).toBeInTheDocument();
    expect(screen.getByText(/Not scheduled/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Run now" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Readwise said no.");
    await userEvent.click(screen.getByRole("button", { name: "Resume" }));
    expect(await screen.findByText("Could not change it.")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Delete Morning read" })); // declined: nothing happens
    expect(api.deleteConnectorAutomation).not.toHaveBeenCalled();
    await userEvent.click(screen.getByRole("button", { name: "Delete Morning read" }));
    expect(await screen.findByText("That did not work. Please try again.")).toBeInTheDocument();
  });

  it("the new-automation form handles weekly and hourly schedules, a custom name, switching connector, cancel and save errors", async () => {
    const strava: Connector = { ...readwise, key: "strava", name: "Strava", actions: [{ id: "update", label: "Rename an activity", hint: "Only filled fields change.", inputs: [] }] };
    vi.spyOn(api, "connectors").mockResolvedValue([readwise, strava]);
    vi.spyOn(api, "connectorAutomations").mockResolvedValue([]);
    const create = vi.spyOn(api, "createConnectorAutomation").mockRejectedValueOnce(new ApiError(400, "Enter address.")).mockResolvedValue(auto);
    render(<ConnectorsClient />);
    await userEvent.click(await screen.findByRole("button", { name: "New automation" }));
    await userEvent.type(screen.getByLabelText("Address"), "https://example.com");
    await userEvent.click(screen.getByRole("button", { name: "Save automation" }));
    expect(await screen.findByText("Enter address.")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Cancel" }));
    expect(screen.queryByRole("form", { name: "New automation" })).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "New automation" }));
    await userEvent.click(screen.getAllByRole("button")[screen.getAllByRole("button").findIndex((b) => b.textContent === "Readwise")]);
    await userEvent.click(await screen.findByRole("option", { name: "Strava" }));
    expect(await screen.findByText("Only filled fields change.")).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText(/^Name/), "Rename daily");
    await userEvent.click(screen.getByRole("button", { name: "Every day" }));
    await userEvent.click(await screen.findByRole("option", { name: "Every week" }));
    expect(screen.getByText("On")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Every week" }));
    await userEvent.click(await screen.findByRole("option", { name: "Every hour" }));
    expect(screen.getByText(/At minute/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Save automation" }));
    await waitFor(() => expect(create).toHaveBeenCalledTimes(2));
    expect(create.mock.calls[1][0]).toMatchObject({ appKey: "strava", actionId: "update", name: "Rename daily", frequency: "hourly" });
  });

  it("changing the action or the time updates what is saved, and a worked run is labelled", async () => {
    const two: Connector = { ...readwise, actions: [...readwise.actions, { id: "highlight", label: "Add a highlight", hint: null, inputs: [] }] };
    vi.spyOn(api, "connectors").mockResolvedValue([two]);
    vi.spyOn(api, "connectorAutomations").mockResolvedValue([{ ...auto, lastStatus: "ok", lastMessage: null, lastRunUtc: "2026-12-02T03:30:00Z" }]);
    const create = vi.spyOn(api, "createConnectorAutomation").mockResolvedValue(auto);
    render(<ConnectorsClient />);
    expect(await screen.findByText("Last run worked")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "New automation" }));
    await userEvent.click(screen.getByRole("button", { name: "Save an article to Reader" }));
    await userEvent.click(await screen.findByRole("option", { name: "Add a highlight" }));
    fireEvent.change(screen.getByLabelText("At"), { target: { value: "18:45" } });
    await userEvent.click(screen.getByRole("button", { name: "Every day" }));
    await userEvent.click(await screen.findByRole("option", { name: "Every week" }));
    await userEvent.click(screen.getByRole("button", { name: "Monday" }));
    await userEvent.click(await screen.findByRole("option", { name: "Friday" }));
    await userEvent.click(screen.getByRole("button", { name: "Save automation" }));
    await waitFor(() => expect(create).toHaveBeenCalled());
    expect(create.mock.calls[0][0]).toMatchObject({ actionId: "highlight", frequency: "weekly", hour: 18, minute: 45, weekday: 5 });
  });
});
