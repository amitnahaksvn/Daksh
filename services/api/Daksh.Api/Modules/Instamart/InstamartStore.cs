using System.Security.Cryptography;
using System.Text.Json;
using static Daksh.Api.Modules.AppConnections;
using static Daksh.Api.Modules.SwiggyClient;

namespace Daksh.Api.Modules;

internal sealed record DeliveryAddress(string Id, string Label, string Address);
internal sealed record Grocery(string SkuId, string SpinId, string Name, string Pack, decimal Price, bool Available = true, int Max = 20);
internal sealed record GroceryPage(Grocery[] Items, int? NextOffset = null);
internal sealed record GroceryLine(Grocery Item, int Quantity);
internal sealed record Basket(string? AddressId, GroceryLine[] Items, string Total, string? Warning = null, bool Blocked = false);
internal sealed record BasketView(Basket Cart, string Version);
internal sealed record BasketChange(string AddressId, string Version, string SkuId, string SpinId, int Quantity,
    string? Query = null, int Offset = 0, decimal? Price = null, bool ConfirmClear = false);
internal sealed record GroceryOrder(string Id, string Status, string Items, string? Total, string? AddressId, bool Active);
internal sealed record DeliveryStatus(string Status, string? Eta, bool Finished, int WaitSeconds);
internal sealed record InstamartSession(string Id, SwiggyTokens? Tokens, Basket? DemoCart = null, GroceryOrder[]? DemoOrders = null)
{
    public bool Demo => Tokens is null;
}

/// <summary>One serialized operation on one authenticated connection. The same validation applies
/// to local fixtures and Swiggy. Each new connection gets a distinct cart revision namespace.</summary>
internal sealed class InstamartStore(InstamartSession session, SwiggyClient swiggy, Func<InstamartSession, Task> save, CancellationToken ct)
{
    internal InstamartSession Session { get; private set; } = session;
    private static readonly Grocery[] Products =
    [
        new("milk1", "m1", "Amul Taaza Milk", "1 L", 66, Max: 6),
        new("milk2", "m2", "Amul Gold Milk", "500 ml", 36),
        new("eggs", "e1", "Farm Fresh Eggs", "6 pcs", 60),
        new("bread", "b1", "Whole Wheat Bread", "400 g", 49),
        new("banana", "b2", "Bananas", "6 pcs", 45),
        new("rice", "r1", "Basmati Rice", "1 kg", 139),
        new("paneer", "p1", "Amul Paneer", "200 g", 92),
        new("apple", "a1", "Shimla Apples", "500 g", 99),
        new("tomato", "t1", "Tomatoes", "500 g", 32),
        new("coffee", "c1", "Filter Coffee", "250 g", 220, false)
    ];

    private async Task RefreshAsync()
    {
        var fresh = await swiggy.RefreshAsync(Session.Tokens!, ct);
        Session = Session with { Tokens = fresh };
        await save(Session); // Swiggy rotates the refresh token on every exchange.
    }

    private async Task<JsonElement> Call(string tool, object args)
    {
        if (Session.Tokens!.Expires <= DateTimeOffset.UtcNow.AddMinutes(1)) await RefreshAsync();
        try { return await swiggy.CallAsync(Session.Tokens.Access, tool, args, ct); }
        catch (AppException e) when (e.Code == "refresh")
        {
            await RefreshAsync();
            // Never replay a cart mutation. The caller will check get_cart instead.
            if (tool is "update_cart" or "clear_cart") throw;
            try { return await swiggy.CallAsync(Session.Tokens.Access, tool, args, ct); }
            catch (AppException again) when (again.Code == "refresh") { throw Reconnect(); }
        }
    }

    internal async Task<DeliveryAddress[]> Addresses()
    {
        if (Session.Demo) return [new("home", "Home", "12 Garden Lane, Bengaluru"), new("work", "Work", "8 Park Road, Bengaluru")];
        var addresses = new List<DeliveryAddress>();
        for (var page = 1; page <= 10; page++)
        {
            var data = await Call("get_addresses", new { page });
            if (Obj(data, "addresses").ValueKind != JsonValueKind.Array) throw Invalid();
            addresses.AddRange(J.Arr(data, "addresses").Select(a => new DeliveryAddress(Required(a, "id"),
                J.First(a, "addressTag", "addressCategory") ?? "Saved address", Required(a, "addressLine"))));
            if (!Flag(Obj(data, "pagination"), "hasMore")) break;
        }
        return addresses.ToArray();
    }

    private static decimal Price(JsonElement item, string field)
    {
        var p = J.At(item, field);
        return p.ValueKind == JsonValueKind.Number && p.TryGetDecimal(out var value) && value >= 0 ? value : throw Invalid();
    }

    internal async Task<GroceryPage> Search(string addressId, string query, int offset = 0)
    {
        if (string.IsNullOrWhiteSpace(addressId) || string.IsNullOrWhiteSpace(query) || query.Length > 120 || offset < 0)
            throw new AppException(400, "Choose a saved address and enter a product name.");
        if (Session.Demo)
        {
            // Natural chat requests can include a desired count or size. Always let the person pick a pack.
            var terms = query.ToLowerInvariant().Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Where(t => !int.TryParse(t, out _) && t is not ("of" or "litres" or "liters" or "litre" or "liter" or "l" or "ml" or "g" or "kg")).ToArray();
            if (terms.Length == 0) return new([]);
            return new(Products.Where(p => terms.All(t => (p.Name + " " + p.Pack).Contains(t, StringComparison.OrdinalIgnoreCase))).ToArray());
        }
        var data = await Call("search_products", new { addressId, query, offset });
        if (Obj(data, "products").ValueKind != JsonValueKind.Array) throw Invalid();
        var items = J.Arr(data, "products").SelectMany(p => J.Arr(p, "variations").Select(v =>
            new Grocery(Required(v, "skuId"), Required(v, "spinId"), J.First(v, "displayName") ?? Required(p, "displayName"),
                Required(v, "quantityDescription"), Price(v, "price.offerPrice"),
                Flag(v, "isInStockAndAvailable") && Obj(p, "inStock").ValueKind != JsonValueKind.False && Obj(p, "isAvail").ValueKind != JsonValueKind.False,
                Obj(v, "maxQuantity").ValueKind == JsonValueKind.Number ? Math.Clamp(Num(v, "maxQuantity"), 0, 99) : 99))).ToArray();
        return new(items, int.TryParse(J.S(data, "nextOffset"), out var next) && next > offset ? next : null);
    }

    internal static Basket ParseCart(JsonElement data)
    {
        if (Obj(data, "items").ValueKind != JsonValueKind.Array && !Flag(data, "cartAbsent")) throw Invalid();
        var lines = J.Arr(data, "items").Select(i => new GroceryLine(new Grocery(Required(i, "skuId"), Required(i, "spinId"),
            Required(i, "itemName"), Str(i, "itemVariant") ?? "", Price(i, "discountedFinalPrice"), Flag(i, "isInStockAndAvailable"), 99), Num(i, "quantity"))).ToArray();
        if (lines.Any(l => l.Quantity is <= 0 or > 9999) || lines.DistinctBy(l => (l.Item.SkuId, l.Item.SpinId)).Count() != lines.Length) throw Invalid();
        var address = J.First(data, "selectedAddressDetails.id", "selectedAddressId", "selectedAddress");
        var blocked = J.Arr(data, "unserviceableItems").Any() || Str(data, "addressWarning") is { Length: > 0 } ||
            (lines.Length > 0 && (address is null || Flag(data, "cartAbsent")));
        var warning = J.First(data, "addressWarning", "cartWarning.message", "cartAbsentReason");
        return new(address, lines, J.First(data, "billBreakdown.toPay.value", "cartTotalAmount") ?? (lines.Length == 0 ? "₹0" : "Unavailable"),
            blocked ? "Check your delivery address and unavailable items in Swiggy before editing." : warning, blocked);
    }

    internal async Task<BasketView> Cart()
    {
        var cart = Session.Demo ? Session.DemoCart ?? new Basket(null, [], "₹0") : ParseCart(await Call("get_cart", new { }));
        var revision = Base64Url(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Session.Id, cart })));
        return new(cart, revision);
    }

    internal async Task<BasketView> Change(BasketChange change)
    {
        if (change.Quantity is < 0 or > 99 || string.IsNullOrWhiteSpace(change.SkuId) || string.IsNullOrWhiteSpace(change.SpinId))
            throw new AppException(400, "Choose a product and quantity.");
        if (!(await Addresses()).Any(a => a.Id == change.AddressId)) throw new AppException(400, "Choose one of your saved addresses.");
        bool Matches(Grocery g) => g.SkuId == change.SkuId && g.SpinId == change.SpinId;
        Grocery? selected = null;
        if (change.Query is not null)
        {
            selected = (await Search(change.AddressId, change.Query, change.Offset)).Items.FirstOrDefault(Matches);
            if (selected is null || selected.Price != change.Price || change.Quantity == 0)
                throw new AppException(409, "The product or price changed. Search again before adding it.");
        }
        // update_cart replaces the whole basket. Read immediately before writing and fail closed on stale data.
        var before = await Cart();
        if (before.Version != change.Version || before.Cart.Blocked ||
            (before.Cart.Items.Length > 0 && before.Cart.AddressId != change.AddressId))
            throw new AppException(409, "Your cart or delivery address changed. Refresh the cart before editing.", "cart_changed");
        var lines = before.Cart.Items.ToList();
        var existing = lines.Find(l => Matches(l.Item));
        var item = selected ?? existing?.Item ?? throw new AppException(400, "Search for the product first.");
        var quantity = selected is null ? change.Quantity : change.Quantity + (existing?.Quantity ?? 0);
        if (quantity > item.Max || (quantity > 0 && !item.Available && quantity >= (existing?.Quantity ?? 0))) throw new AppException(409, "This quantity is unavailable. Select a different pack or quantity.");
        if (existing is not null) lines.Remove(existing);
        if (quantity > 0) lines.Add(new(item, quantity));
        if (lines.Count == 0 && !change.ConfirmClear) throw new AppException(409, "Confirm removal of the last cart item.");
        if (Session.Demo)
        {
            Session = Session with { DemoCart = new(lines.Count == 0 ? null : change.AddressId, lines.ToArray(), $"₹{lines.Sum(l => l.Item.Price * l.Quantity):0.##}") };
            await save(Session);
            return await Cart();
        }
        try
        {
            if (lines.Count == 0) await Call("clear_cart", new { });
            else await Call("update_cart", new { selectedAddressId = change.AddressId, items = lines.Select(l => new { l.Item.SkuId, l.Item.SpinId, l.Quantity }) });
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or TaskCanceledException or JsonException or AppException { StatusCode: 502 } or AppException { Code: "refresh" })
        {
            // A lost reply is ambiguous. Reconcile once with a read below, never send the write twice.
        }
        var after = await Cart();
        if ((lines.Count > 0 && after.Cart.AddressId != change.AddressId) || after.Cart.Items.Length != lines.Count ||
            lines.Any(l => !after.Cart.Items.Any(a => a.Item.SkuId == l.Item.SkuId && a.Item.SpinId == l.Item.SpinId && a.Quantity == l.Quantity)))
            throw new AppException(409, "Swiggy did not confirm those quantities. Refresh the cart to see stock and price changes.", "cart_changed");
        return after;
    }

    internal async Task<GroceryOrder[]> Orders()
    {
        if (Session.Demo) return Session.DemoOrders ?? [];
        var data = await Call("get_orders", new { count = 10 });
        if (Obj(data, "orders").ValueKind != JsonValueKind.Array) throw Invalid();
        return J.Arr(data, "orders").Select(o => new GroceryOrder(Required(o, "orderId"), J.First(o, "statusMessage", "currentStatus", "status") ?? "Unknown",
            string.Join(", ", J.Arr(o, "items").Select(i => $"{Num(i, "quantity")} × {Str(i, "name")}")), J.S(o, "totalAmount") is { } total ? "₹" + total : null,
            J.S(o, "deliveryAddress.id"), Flag(o, "isActive"))).ToArray();
    }

    internal async Task<DeliveryStatus> Track(string id)
    {
        var order = (await Orders()).FirstOrDefault(o => o.Id == id && o.Active && o.AddressId is not null)
            ?? throw new AppException(404, "No active order to track.");
        var data = await Call("get_delivery_status", new { orderId = id, order.AddressId });
        return new(Str(data, "statusText") ?? order.Status, Str(data, "etaText"), Flag(data, "delivered") || Flag(data, "cancelled") || Flag(data, "disabled"),
            Math.Max(1, Num(data, "pollIntervalSec")));
    }

    internal async Task<BasketView> DemoCheckout(string version)
    {
        if (!Session.Demo) throw new AppException(403, "Complete checkout in Swiggy.");
        var before = await Cart();
        if (before.Version != version || before.Cart.Items.Length == 0) throw new AppException(409, "Refresh your demo cart first.");
        var order = new GroceryOrder("DEMO-" + Guid.NewGuid().ToString("N")[..8], "Simulated delivery",
            string.Join(", ", before.Cart.Items.Select(l => $"{l.Quantity} × {l.Item.Name}")), before.Cart.Total, before.Cart.AddressId, false);
        Session = Session with { DemoCart = null, DemoOrders = (Session.DemoOrders ?? []).Prepend(order).Take(10).ToArray() };
        await save(Session);
        return await Cart();
    }
}
