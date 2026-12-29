"use client";

import Link from "next/link";
import { useEffect, useRef, useState } from "react";
import { SiSwiggy } from "react-icons/si";
import { ApiError } from "@/lib/api";
import { instamart, type BasketView, type DeliveryAddress, type DeliveryStatus, type Grocery, type GroceryOrder, type GroceryPage, type ShopStatus } from "@/lib/instamart";
import { buttonClass, Chip, inputClass, Loading, secondaryButtonClass, tileClass } from "./ui";

const stateKey = "daksh.instamart.state";
const panel = tileClass + " p-5";
const small = secondaryButtonClass + " px-3 py-1.5 disabled:opacity-50";
const swiggy = "https://www.swiggy.com/instamart";
const errorMessage = (e: unknown) => e instanceof Error ? e.message : "Unable to complete this request.";

async function initialStatus() {
  const hash = new URLSearchParams(location.hash.slice(1));
  const ticket = hash.get("ticket");
  if (!ticket && !hash.has("cancelled")) return instamart.status();
  window.history.replaceState(null, "", location.pathname);
  const state = sessionStorage.getItem(stateKey);
  sessionStorage.removeItem(stateKey);
  if (!ticket) throw new Error("Swiggy sign-in was cancelled.");
  if (!state) throw new Error("Sign in again from the original tab.");
  return instamart.finish(ticket, state);
}

export function InstamartWorkspace() {
  const [status, setStatus] = useState<ShopStatus>();
  const [unavailable, setUnavailable] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const started = useRef(false);

  async function run(action: () => Promise<void>) {
    setBusy(true);
    setError("");
    setNotice("");
    try { await action(); } catch (e) { setError(errorMessage(e)); }
    finally { setBusy(false); }
  }

  useEffect(() => {
    if (started.current) return;
    started.current = true;
    initialStatus().then(setStatus, e => {
      if (e instanceof ApiError && e.status === 404) { setUnavailable(true); return; }
      setError(errorMessage(e));
      instamart.status().then(setStatus, () => setUnavailable(true));
    });
  }, []);

  async function connect() {
    const { authorizationUrl } = await instamart.connect();
    const target = new URL(authorizationUrl);
    const state = target.searchParams.get("state");
    if (target.origin !== "https://mcp.swiggy.com" || target.pathname !== "/auth/authorize" || !state)
      throw new Error("Invalid Swiggy sign-in address.");
    sessionStorage.setItem(stateKey, state);
    window.location.assign(target.href);
  }

  async function disconnect() {
    if (!window.confirm(status?.demo ? "End this demo and delete its basket and simulated orders?" : "Disconnect Swiggy from Daksh? Your Swiggy cart stays with Swiggy.")) return;
    const { revoked } = await instamart.disconnect();
    setStatus({ connected: false, demo: false, demoAvailable: status?.demoAvailable ?? false });
    setNotice(revoked ? "Disconnected." : "Daksh removed its credentials. Swiggy did not confirm sign-out. Review your Swiggy sessions.");
  }

  if (unavailable) return <section className={panel}>
    <h1 className="text-xl font-bold">Swiggy Instamart</h1>
    <p className="my-3 text-sm text-muted">Instamart is unavailable on this server. To try the offline demo, open Daksh on a local development server.</p>
    <Link href="/apps" className={small}>All apps</Link>
  </section>;

  return <div className="space-y-4">
    <Link href="/apps" className="text-sm font-semibold text-muted hover:underline">← All apps</Link>
    <header className={panel + " flex flex-wrap items-center gap-4"}>
      <span className="rounded-2xl bg-[#fc8019] p-3 text-white"><SiSwiggy size={28} aria-hidden /></span>
      <div className="min-w-0 flex-1">
        <h1 className="text-2xl font-extrabold">Swiggy Instamart</h1>
        <p className="text-sm text-muted">{status?.demo ? "Sample prices and addresses. Nothing is ordered or charged." : "Choose groceries in Daksh. Review and pay in Swiggy."}</p>
      </div>
      {status?.connected && <><Chip tone={status.demo ? "pink" : "lime"}>{status.demo ? "Offline demo" : "Swiggy account"}</Chip>
        <button className={small} disabled={busy} onClick={() => run(disconnect)}>{status.demo ? "End demo" : "Disconnect"}</button></>}
    </header>
    {error && <p role="alert" className="rounded-2xl bg-danger-bg p-4 text-sm text-danger">{error}</p>}
    {notice && <p role="status" className="text-sm font-semibold">{notice}</p>}
    {!status ? <Loading /> : !status.connected ? <div className={status.demoAvailable ? "grid gap-4 md:grid-cols-2" : "max-w-xl"}>
      {status.demoAvailable && <section className={panel}>
        <Chip>Free · Offline</Chip>
        <h2 className="mt-4 text-xl font-bold">Try a sample shop</h2>
        <p className="mb-5 mt-2 text-sm text-muted">Explore two saved addresses, search the sample catalogue and simulate checkout. Your demo basket is private to your Daksh account.</p>
        <button disabled={busy} className={buttonClass} onClick={() => run(async () => setStatus(await instamart.demo()))}>Start offline demo</button>
      </section>}
      <section className={panel}>
        <Chip tone="plain">{status.demoAvailable ? "Local development" : "Swiggy sign-in"}</Chip>
        <h2 className="mt-4 text-xl font-bold">Use your Swiggy account</h2>
        <p className="mb-5 mt-2 text-sm text-muted">Swiggy handles phone verification and may require approval. Daksh can read addresses and recent orders, search products and edit your real cart. You control checkout.</p>
        <button className={secondaryButtonClass} disabled={busy} onClick={() => run(connect)}>Continue with Swiggy ↗</button>
      </section>
    </div> : <Shop demo={status.demo} busy={busy} run={run} notify={setNotice} />}
  </div>;
}

type ShopProps = { demo: boolean; busy: boolean; run: (action: () => Promise<void>) => Promise<void>; notify: (s: string) => void };

function Shop({ demo, busy, run, notify }: ShopProps) {
  const [addresses, setAddresses] = useState<DeliveryAddress[]>([]);
  const [address, setAddress] = useState("");
  const [basket, setBasket] = useState<BasketView>();
  const [query, setQuery] = useState("");
  const [results, setResults] = useState<(GroceryPage & { query: string; offset: number })>();
  const [orders, setOrders] = useState<GroceryOrder[]>();
  const [tracking, setTracking] = useState<Record<string, DeliveryStatus>>({});
  const started = useRef(false);
  const cart = basket?.cart;
  const mismatch = !!cart?.items.length && cart.addressId !== address;
  const blocked = !address || !cart || cart.blocked || mismatch;

  async function load() {
    const saved = await instamart.addresses();
    setAddresses(saved);
    const fresh = await instamart.cart();
    setBasket(fresh);
    setResults(undefined);
    const current = saved.find(a => a.id === fresh.cart.addressId);
    setAddress(current?.id ?? (saved.length === 1 ? saved[0].id : ""));
  }

  useEffect(() => {
    if (started.current) return;
    started.current = true;
    void run(load);
    // Only initialize a newly connected shop. Further loads are explicit.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  async function search(term: string, offset = 0) {
    const q = term.trim();
    if (!q || !address) return;
    setQuery(q);
    setResults(undefined);
    const page = await instamart.search(address, q, offset);
    setResults({ ...page, query: q, offset });
  }

  async function change(item: Grocery, quantity: number, add = false) {
    if (blocked || !basket) return;
    const confirmClear = quantity === 0 && cart.items.length === 1;
    if (confirmClear && !window.confirm("Remove the last item and empty the cart?")) return;
    try {
      const fresh = await instamart.change({
        version: basket.version, addressId: address, skuId: item.skuId, spinId: item.spinId, quantity, confirmClear,
        ...(add && results ? { query: results.query, offset: results.offset, price: item.price } : {}),
      });
      setBasket(fresh);
      notify(add ? item.name + " added to the cart." : "Cart updated.");
    } catch (e) {
      setBasket(undefined);
      setResults(undefined);
      try { setBasket(await instamart.cart()); } catch { /* Refresh remains available. */ }
      throw e;
    }
  }

  async function simulate() {
    if (!basket || !demo || !window.confirm("Simulate this order for " + basket.cart.total + "? No payment or delivery will occur.")) return;
    setBasket(await instamart.simulate(basket.version));
    setOrders(await instamart.orders());
    notify("Simulated order saved. No real order was placed.");
  }

  return <fieldset disabled={busy} aria-busy={busy} className="grid min-w-0 items-start gap-4 lg:grid-cols-[minmax(0,1.4fr)_minmax(19rem,1fr)]">
    <div className="min-w-0 space-y-4">
      <section className={panel + " space-y-4"}>
        <div className="flex items-center justify-between gap-3"><label htmlFor="im-address" className="font-bold">Deliver to</label>
          <button className={small} onClick={() => run(load)}>Refresh shop</button></div>
        <select id="im-address" className={inputClass} value={address} onChange={e => { setAddress(e.target.value); setResults(undefined); }}>
          <option value="">Choose a saved address</option>
          {addresses.map(a => <option key={a.id} value={a.id}>{a.label} · {a.address}</option>)}
        </select>
        {!busy && basket && !addresses.length && <p className="text-sm text-muted">Add a delivery address in Swiggy, then refresh.</p>}
        <form className="flex gap-2" onSubmit={e => { e.preventDefault(); void run(() => search(query)); }}>
          <input aria-label="Search groceries" className={inputClass + " min-w-0"} disabled={!address} maxLength={120} value={query} placeholder="Search milk, eggs, rice…" onChange={e => setQuery(e.target.value)} />
          <button className={buttonClass} disabled={!address || !query.trim()}>Search</button>
        </form>
        {demo && <div className="flex flex-wrap gap-2">{["Milk", "Eggs", "Bread", "Bananas", "Rice", "Paneer", "Apples", "Tomatoes", "Coffee"].map(term =>
          <button key={term} className={small} disabled={!address} onClick={() => run(() => search(term))}>{term}</button>)}</div>}
      </section>
      {busy && <Loading label="Updating shop" />}
      {!results && <section className={panel}>
        <h2 className="font-bold">Shop from chat</h2>
        <p className="mt-2 text-sm text-muted">Try “Add milk and eggs to my Instamart cart”. Choose an address and pack in the conversation before anything is added.</p>
        <Link href="/assistant" className={small + " mt-3"}>Open Assistant →</Link>
      </section>}
      {results && <section className={panel}>
        <h2 className="mb-3 text-lg font-bold">Results for “{results.query}”</h2>
        {!results.items.length && <p className="text-sm text-muted">No matches at this address. Try another product.</p>}
        <div className="divide-y divide-line">{results.items.map(item =>
          <div className="flex items-center gap-3 py-4" key={item.skuId + item.spinId}>
            <div className="min-w-0 flex-1"><p className="font-semibold">{item.name}</p><p className="text-sm text-muted">{item.pack} · ₹{item.price}</p></div>
            <button className={small} disabled={blocked || !item.available || !item.max} onClick={() => run(() => change(item, 1, true))}>{item.available && item.max ? "Add" : "Out of stock"}</button>
          </div>)}</div>
        {results.nextOffset != null && <button className={small} onClick={() => run(() => search(results.query, results.nextOffset!))}>Next results →</button>}
      </section>}
    </div>
    <div className="min-w-0 space-y-4">
      <section className={panel + " space-y-4"}>
        <h2 className="text-lg font-bold">{demo ? "Demo cart" : "Your cart"}</h2>
        {mismatch && <p role="alert" className="text-sm text-danger">Your cart belongs to another address. Switch back to edit it.</p>}
        {cart?.warning && <p className="text-sm text-muted">{cart.warning}</p>}
        {!cart && !busy && <p className="text-sm">Refresh the shop to load your cart.</p>}
        {cart && !cart.items.length && <p className="text-sm text-muted">Your cart is empty. Choose a pack to add it here.</p>}
        {cart?.items.map(({ item, quantity }) => <div key={item.skuId + item.spinId} className="flex flex-wrap items-center justify-between gap-2">
          <div><p className="font-semibold">{item.name}</p><p className="text-sm text-muted">{item.pack} · ₹{item.price}{!item.available && " · Unavailable"}</p></div>
          <div className="flex items-center gap-3">
            <button className={small} aria-label={"Decrease " + item.name} disabled={blocked} onClick={() => run(() => change(item, quantity - 1))}>−</button>
            <span>{quantity}</span>
            <button className={small} aria-label={"Increase " + item.name} disabled={blocked || !item.available || quantity >= item.max} onClick={() => run(() => change(item, quantity + 1))}>+</button>
          </div>
        </div>)}
        {cart && <div className="flex justify-between border-t border-line pt-4 font-bold"><span>Total</span><span>{cart.total}</span></div>}
        {demo ? <button className={buttonClass + " w-full"} disabled={blocked || !cart.items.length} onClick={() => run(simulate)}>Simulate checkout</button>
          : <a className={buttonClass + " w-full"} href={swiggy} target="_blank" rel="noreferrer">Open Swiggy Instamart ↗</a>}
      </section>
      <section className={panel + " space-y-3"}>
        <div className="flex flex-wrap items-center justify-between gap-2"><h2 className="font-bold">Recent orders</h2>
          <button className={small} onClick={() => run(async () => { setOrders(await instamart.orders()); setTracking({}); })}>{orders ? "Refresh orders" : "View orders"}</button></div>
        {orders?.length === 0 && <p className="text-sm text-muted">No recent orders.</p>}
        {orders?.map(order => <div className="space-y-1 border-t border-line pt-3 text-sm" key={order.id}>
          <p className="font-semibold">{order.status}{order.total && " · " + order.total}</p><p>{order.items}</p>
          <p className="text-xs text-muted">{order.id}</p>
          {tracking[order.id] ? <p>{tracking[order.id].status} {tracking[order.id].eta}</p>
            : order.active && order.addressId && <button className={small} onClick={() => run(async () => setTracking({ ...tracking, [order.id]: await instamart.track(order.id) }))}>Check delivery</button>}
        </div>)}
      </section>
    </div>
  </fieldset>;
}
