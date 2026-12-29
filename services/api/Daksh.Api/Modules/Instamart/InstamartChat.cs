using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;

namespace Daksh.Api.Modules;

internal sealed partial class InstamartService
{
    private sealed record Selection(string[] Queries, string[] AddressIds, string? Address = null, Grocery[]? Options = null, string? Version = null);
    private const string Guide = "Try “Instamart search milk”, “Instamart cart” or “Instamart orders”. Checkout stays in Swiggy.";

    internal static bool IsCommand(string text) => Regex.IsMatch(SelfAssistant.StripAddress(text.Trim()),
        @"^(?:(?:swiggy\s+)?instamart\b|(?:add|put|find|search|show|check|buy|get|order|view|what(?:'s| is))\b.{0,200}\binstamart(?:\s+(?:cart|basket|orders))?[.?!]*$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Only explicit commands from the authenticated Ask box or the owner's self-chat reach this path.
    // Never treat model output, a bare number, or an unqualified "yes" as permission to edit a real cart.
    internal async Task<string> Chat(string user, string channel, string text, CancellationToken ct)
    {
        try
        {
            return await Use(user, async shop =>
            {
                var key = (Key, user, channel, shop.Session.Id);
                var command = SelfAssistant.StripAddress(text.Trim()).TrimEnd('?', '.', '!');
                command = Regex.Replace(command, @"^swiggy\s+instamart\b", "Instamart", RegexOptions.IgnoreCase);
                var prefix = shop.Session.Demo ? "Instamart demo · " : "Swiggy Instamart · ";
                var pick = Regex.Match(command, @"^instamart\s+(address|add)\s+(\d{1,2})(?:\s+x(\d{1,2}))?$", RegexOptions.IgnoreCase);
                var selection = cache.Get<Selection>(key);
                cache.Remove(key);

                if (Regex.IsMatch(command, @"^(?:show |view |check )?(?:my )?(?:swiggy )?instamart (?:cart|basket)$", RegexOptions.IgnoreCase))
                {
                    var cart = (await shop.Cart()).Cart;
                    return prefix + (cart.Items.Length == 0 ? "Your cart is empty." :
                        string.Join("\n", cart.Items.Select(l => $"{l.Quantity} × {l.Item.Name} {l.Item.Pack}")) + $"\nTotal {cart.Total}") + " " + cart.Warning;
                }
                if (Regex.IsMatch(command, @"^(?:show |view |check )?(?:my )?(?:swiggy )?instamart orders$", RegexOptions.IgnoreCase))
                {
                    var orders = await shop.Orders();
                    return prefix + (orders.Length == 0 ? "No recent orders." :
                        string.Join("\n", orders.Take(3).Select(o => $"{o.Status} · {o.Items} · {o.Total}")));
                }

                string[] queries;
                string? address = null;
                var intro = prefix;
                if (pick.Success)
                {
                    var index = int.Parse(pick.Groups[2].Value) - 1;
                    if (selection is null || index < 0) return prefix + "Selection expired. " + Guide;
                    queries = selection.Queries;
                    if (pick.Groups[1].Value.Equals("address", StringComparison.OrdinalIgnoreCase))
                    {
                        if (selection.Address is not null || index >= selection.AddressIds.Length) return prefix + Guide;
                        address = selection.AddressIds[index];
                    }
                    else
                    {
                        if (selection.Options is null || index >= selection.Options.Length || selection.Address is null) return prefix + Guide;
                        address = selection.Address;
                        var item = selection.Options[index];
                        var quantity = pick.Groups[3].Success ? int.Parse(pick.Groups[3].Value) : 1;
                        var updated = await shop.Change(new(address, selection.Version!, item.SkuId, item.SpinId, quantity, queries[0], Price: item.Price));
                        intro += $"Added {quantity} × {item.Name} {item.Pack}. Total {updated.Cart.Total}. ";
                        queries = queries.Skip(1).ToArray();
                        if (queries.Length == 0) return intro + (shop.Session.Demo ? "No order placed." : "Review and pay in Swiggy.");
                    }
                }
                else
                {
                    var search = Regex.Match(command,
                        @"^(?:instamart\s+(?:search|find|add)\s+(?<q>.+)|(?:add|put|find|search(?: for)?|buy|get|order)\s+(?<q>.+?)\s+(?:to|into|in|on|from)\s+(?:my\s+|the\s+)?(?:swiggy\s+)?instamart(?:\s+(?:cart|basket))?)$", RegexOptions.IgnoreCase);
                    if (!search.Success) return prefix + Guide;
                    queries = Regex.Split(search.Groups["q"].Value, @"\s+and\s+|[,;]", RegexOptions.IgnoreCase)
                        .Select(q => q.Trim()).Where(q => q.Length > 0).ToArray();
                    if (queries.Length is 0 or > 5 || queries.Any(q => q.Length > 120)) return prefix + "Search for one to five products at a time.";
                }
                var addresses = await shop.Addresses();
                if (addresses.Length == 0) return intro + "Save an address in Swiggy first.";
                if (address is null && addresses.Length > 1)
                {
                    cache.Set(key, new Selection(queries, addresses.Select(a => a.Id).ToArray()), TimeSpan.FromMinutes(5));
                    return intro + "Choose delivery with “Instamart address 1” or another number.\n" +
                        string.Join("\n", addresses.Select((a, i) => $"{i + 1}. {a.Label}"));
                }
                address ??= addresses[0].Id;
                var destination = addresses.FirstOrDefault(a => a.Id == address);
                if (destination is null) return intro + "Your address changed. Search again.";
                var options = (await shop.Search(address, queries[0])).Items.Where(g => g.Available && g.Max > 0).Take(5).ToArray();
                if (options.Length == 0) return intro + $"No available matches for {queries[0]}. Try another search.";
                var before = await shop.Cart();
                if (before.Cart.Blocked || (before.Cart.Items.Length > 0 && before.Cart.AddressId != address))
                    return intro + "Review your existing cart and address in Apps → Swiggy Instamart.";
                cache.Set(key, new Selection(queries, [], address, options, before.Version), TimeSpan.FromMinutes(5));
                return intro + destination.Label + "\n" + string.Join("\n", options.Select((g, i) => $"{i + 1}. {g.Name} · {g.Pack} · ₹{g.Price}")) +
                    "\nReply “Instamart add 1” to add the first pack or “Instamart add 1 x2” for two.";
            }, ct);
        }
        catch (AppException e) { return e.Message; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or CryptographicException or JsonException)
        { return "Instamart was unavailable. Check your cart in Apps before retrying."; }
    }
}
