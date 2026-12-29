import { StrictMode } from "react";
import { cleanup, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, expect, it, vi } from "vitest";
import { instamart, type BasketView } from "@/lib/instamart";
import { InstamartWorkspace } from "./InstamartWorkspace";

const milk = { name: "Amul Milk", skuId: "sku", spinId: "spin", price: 66, pack: "1 L", max: 3, available: true };
const empty: BasketView = { version: "empty", cart: { items: [], total: "₹0", addressId: null, blocked: false, warning: null } };
const full: BasketView = { version: "full", cart: { ...empty.cart, items: [{ item: milk, quantity: 1 }], total: "₹66", addressId: "home" } };

function mockShop() {
  vi.spyOn(instamart, "addresses").mockResolvedValue([
    { id: "home", label: "Home", address: "Garden Lane" },
    { id: "work", label: "Work", address: "Park Road" },
  ]);
  vi.spyOn(instamart, "cart").mockResolvedValue(empty);
}

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  window.history.replaceState(null, "", "/");
  sessionStorage.clear();
});

it("runs the demo, selects a specific pack and confirms a simulated order without connecting to Swiggy", async () => {
  const user = userEvent.setup();
  mockShop();
  vi.spyOn(instamart, "status").mockResolvedValue({ connected: false, demo: false, demoAvailable: true });
  const connect = vi.spyOn(instamart, "connect");
  vi.spyOn(instamart, "demo").mockResolvedValue({ connected: true, demo: true, demoAvailable: true });
  vi.spyOn(instamart, "search").mockResolvedValue({ items: [milk, { ...milk, skuId: "alt", available: false }], nextOffset: null });
  const edit = vi.spyOn(instamart, "change").mockResolvedValue(full);
  const simulate = vi.spyOn(instamart, "simulate").mockResolvedValue(empty);
  vi.spyOn(instamart, "orders").mockResolvedValue([{ id: "DEMO-1", status: "Simulated delivery", items: "1 × Milk", total: "₹66", active: false, addressId: "home" }]);
  vi.spyOn(window, "confirm").mockReturnValueOnce(false).mockReturnValueOnce(true);
  render(<InstamartWorkspace />);
  await user.click(await screen.findByText("Start offline demo"));
  await screen.findByText("Your cart is empty. Choose a pack to add it here.");
  expect(screen.getByText("Milk")).toBeDisabled();
  await user.selectOptions(screen.getByLabelText("Deliver to"), "home");
  await user.click(screen.getByText("Milk"));
  expect(await screen.findByText("Out of stock")).toBeDisabled();
  await user.click(screen.getByText("Add"));
  expect(edit).toHaveBeenCalledWith(expect.objectContaining({ addressId: "home", version: "empty", skuId: "sku", spinId: "spin", price: 66, quantity: 1 }));
  await screen.findByText("₹66");
  await user.click(screen.getByText("Simulate checkout"));
  expect(simulate).not.toHaveBeenCalled();
  await user.click(screen.getByText("Simulate checkout"));
  expect(simulate).toHaveBeenCalledWith("full");
  expect(await screen.findByText("DEMO-1")).toBeVisible();
  expect(connect).not.toHaveBeenCalled();
});

it("finishes sign-in once in the originating tab, blocks address mismatches and keeps live checkout external", async () => {
  mockShop();
  vi.mocked(instamart.cart).mockResolvedValue(full);
  window.history.replaceState(null, "", "/apps/swiggy-instamart#ticket=once");
  sessionStorage.setItem("daksh.instamart.state", "mine");
  const finish = vi.spyOn(instamart, "finish").mockResolvedValue({ connected: true, demo: false, demoAvailable: false });
  const user = userEvent.setup();
  render(<StrictMode><InstamartWorkspace /></StrictMode>);
  expect(await screen.findByText("₹66")).toBeVisible();
  expect(finish).toHaveBeenCalledExactlyOnceWith("once", "mine");
  expect(location.hash).toBe("");
  expect(sessionStorage.getItem("daksh.instamart.state")).toBeNull();
  expect(screen.queryByText("Simulate checkout")).toBeNull();
  expect(screen.getByText(/Open Swiggy Instamart/)).toHaveAttribute("href", "https://www.swiggy.com/instamart");
  await user.selectOptions(screen.getByLabelText("Deliver to"), "work");
  expect(screen.getByText(/another address/)).toBeVisible();
  expect(screen.getByLabelText("Increase Amul Milk")).toBeDisabled();
});

it("rejects unexpected sign-in destinations and gives a useful cancellation message", async () => {
  vi.spyOn(instamart, "status").mockResolvedValue({ connected: false, demo: false, demoAvailable: false });
  window.history.replaceState(null, "", "/apps/swiggy-instamart#cancelled");
  vi.spyOn(instamart, "connect").mockResolvedValue({ authorizationUrl: "https://example.org/auth/authorize?state=test" });
  render(<InstamartWorkspace />);
  expect(await screen.findByRole("alert")).toHaveTextContent("cancelled");
  await userEvent.click(await screen.findByText(/Continue with Swiggy/));
  expect(screen.queryByText("Start offline demo")).toBeNull();
  await waitFor(() => expect(screen.getByRole("alert")).toHaveTextContent("Invalid Swiggy"));
  expect(sessionStorage.length).toBe(0);
});
