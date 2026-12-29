import { apiFetch } from "./api";

export type ShopStatus = { connected: boolean; demo: boolean; demoAvailable: boolean };
export type DeliveryAddress = { id: string; label: string; address: string };
export type Grocery = { skuId: string; spinId: string; name: string; pack: string; price: number; available: boolean; max: number };
export type GroceryPage = { items: Grocery[]; nextOffset: number | null };
export type BasketView = {
  version: string;
  cart: { addressId: string | null; items: { item: Grocery; quantity: number }[]; total: string; warning: string | null; blocked: boolean };
};
export type GroceryOrder = { id: string; status: string; items: string; total: string | null; active: boolean; addressId: string | null };
export type DeliveryStatus = { status: string; eta: string | null; finished: boolean; waitSeconds: number };
type Edit = Pick<Grocery, "skuId" | "spinId"> & { version: string; addressId: string; quantity: number; confirmClear?: boolean; query?: string; offset?: number; price?: number };

const path = "/api/integrations/instamart";
const post = <T>(action: string, body?: unknown) => apiFetch<T>(path + action, { method: "POST", body: JSON.stringify(body) });

export const instamart = {
  status: () => apiFetch<ShopStatus>(path + "/status"),
  demo: () => post<ShopStatus>("/demo"),
  connect: () => post<{ authorizationUrl: string }>("/connect"),
  finish: (ticket: string, state: string) => post<ShopStatus>("/finish", { ticket, state }),
  disconnect: () => apiFetch<{ revoked: boolean }>(path + "/connection", { method: "DELETE" }),
  addresses: () => apiFetch<DeliveryAddress[]>(path + "/addresses"),
  search: (addressId: string, query: string, offset: number) => post<GroceryPage>("/search", { addressId, query, offset }),
  cart: () => apiFetch<BasketView>(path + "/cart"),
  change: (body: Edit) => post<BasketView>("/cart", body),
  simulate: (version: string) => post<BasketView>("/demo/checkout", { version }),
  orders: () => apiFetch<GroceryOrder[]>(path + "/orders"),
  track: (id: string) => apiFetch<DeliveryStatus>(path + "/orders/" + encodeURIComponent(id) + "/status"),
};
