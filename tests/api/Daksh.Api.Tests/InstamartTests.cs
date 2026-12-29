using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Daksh.Api.Auth;
using Daksh.Api.Modules;
using Daksh.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;

namespace Daksh.Api.Tests;

public class InstamartTests
{
    private const string Root = "/api/integrations/instamart";

    private sealed class Local : IDisposable
    {
        private readonly DakshApiFactory root = new();
        private readonly WebApplicationFactory<Program> app;
        internal readonly FakeSwiggy Provider = new();
        internal IMongoDatabase Db => app.Services.GetRequiredService<IMongoDatabase>();
        private readonly bool isHosted;
        internal Local(bool enabled = true, bool hosted = false)
        {
            isHosted = hosted;
            app = root.WithWebHostBuilder(b =>
            {
                b.UseSetting("Instamart:Test", enabled.ToString());
                if (hosted)
                {
                    b.UseSetting("Instamart:HostedEnabled", "true");
                    b.UseSetting("Instamart:ClientId", "public-client");
                    b.UseSetting("Security:Encryption:ActiveKeyId", "vmtest");
                    b.UseSetting("Security:Encryption:Keys:vmtest", Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
                    b.UseSetting("Instamart:OAuth:RedirectUri", "https://api.example.test" + Root + "/callback");
                    b.UseSetting("Instamart:OAuth:FrontendUrl", "https://web.example.test/apps/swiggy-instamart/");
                    b.UseSetting("Cors:AllowedOrigins:0", "https://web.example.test");
                }
                b.ConfigureServices(s => s.AddSingleton<IHttpClientFactory>(Provider));
            });
        }

        internal HttpClient Client(string? user = null)
        {
            var c = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            if (isHosted) c.DefaultRequestHeaders.Host = "api.example.test";
            if (user is not null)
            {
                var token = app.Services.GetRequiredService<UserTokenService>().CreateAccessToken(user, $"{user}@example.test");
                c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            }
            return c;
        }

        public void Dispose() { app.Dispose(); root.Dispose(); }
    }

    [Fact]
    public async Task Unavailable_outside_local_profile_and_loopback()
    {
        using var off = new Local(false);
        using var client = off.Client("off");
        Assert.DoesNotContain("swiggy-instamart", await client.GetStringAsync("/api/integrations"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(Root + "/demo", null)).StatusCode);
        using var local = new Local();
        using var anon = local.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(Root + "/cart")).StatusCode);
        using var user = local.Client("local");
        Assert.Contains("swiggy-instamart", await user.GetStringAsync("/api/integrations"));
        user.DefaultRequestHeaders.Host = "public.example";
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync(Root + "/status")).StatusCode);
    }

    [Fact]
    public async Task Hosted_settings_enable_only_the_configured_host_and_preserve_the_approved_return_urls()
    {
        using var app = new Local(enabled: false, hosted: true);
        using var c = app.Client(Guid.NewGuid().ToString());
        c.DefaultRequestHeaders.Host = "other.example.test";
        Assert.DoesNotContain("swiggy-instamart", await c.GetStringAsync("/api/integrations"));
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync(Root + "/connect", null)).StatusCode);
        c.DefaultRequestHeaders.Host = "api.example.test";
        Assert.Contains("swiggy-instamart", await c.GetStringAsync("/api/integrations"));
        Assert.False((await c.GetFromJsonAsync<JsonElement>(Root + "/status")).GetProperty("demoAvailable").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync(Root + "/demo", null)).StatusCode);
        c.DefaultRequestHeaders.Add("Origin", "https://other.example.test");
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsync(Root + "/connect", null)).StatusCode);
        c.DefaultRequestHeaders.Remove("Origin");
        c.DefaultRequestHeaders.Add("Origin", "https://web.example.test");
        var auth = await Post<AppAuthorizationResponse>(c, "/connect", new { });
        var parameters = QueryHelpers.ParseQuery(new Uri(auth.AuthorizationUrl).Query);
        Assert.Equal("public-client", parameters["client_id"]);
        Assert.Equal("https://api.example.test" + Root + "/callback", parameters["redirect_uri"]);
        Assert.Equal(0, app.Provider.Requests);
        var response = await c.GetAsync(Root + "/callback?error=access_denied&state=" + parameters["state"]);
        Assert.Equal("https://web.example.test/apps/swiggy-instamart/#cancelled", response.Headers.Location?.AbsoluteUri);
    }

    private static async Task<T> Post<T>(HttpClient client, string path, object body)
    {
        var res = await client.PostAsJsonAsync(Root + path, body);
        return (await res.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<T>())!;
    }

    [Fact]
    public async Task Demo_is_per_user_and_rejects_stale_wrong_address_and_unconfirmed_clear()
    {
        using var app = new Local();
        using var a = app.Client(Guid.NewGuid().ToString());
        using var b = app.Client(Guid.NewGuid().ToString());
        await Post<JsonElement>(a, "/demo", new { });
        await Post<JsonElement>(b, "/demo", new { });
        var addresses = await a.GetFromJsonAsync<DeliveryAddress[]>(Root + "/addresses");
        Assert.Equal(2, addresses!.Length);
        var page = await Post<GroceryPage>(a, "/search", new GrocerySearch("home", "milk"));
        Assert.Equal(2, page.Items.Length);
        var item = page.Items[0];
        var initial = await a.GetFromJsonAsync<BasketView>(Root + "/cart");
        var add = new BasketChange("home", initial!.Version, item.SkuId, item.SpinId, 2, "milk", Price: item.Price);
        Assert.Equal(HttpStatusCode.Conflict, (await b.PostAsJsonAsync(Root + "/cart", add)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsJsonAsync(Root + "/cart", add with { Price = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsJsonAsync(Root + "/cart", add with { Quantity = 7 })).StatusCode);
        var attempts = await Task.WhenAll(a.PostAsJsonAsync(Root + "/cart", add), a.PostAsJsonAsync(Root + "/cart", add));
        Assert.Single(attempts, x => x.StatusCode == HttpStatusCode.OK);
        Assert.Single(attempts, x => x.StatusCode == HttpStatusCode.Conflict);
        var full = (await a.GetFromJsonAsync<BasketView>(Root + "/cart"))!;
        Assert.Equal(2, Assert.Single(full.Cart.Items).Quantity);
        Assert.Equal("₹132", full.Cart.Total);
        Assert.Empty((await b.GetFromJsonAsync<BasketView>(Root + "/cart"))!.Cart.Items);
        var remove = new BasketChange("home", full.Version, item.SkuId, item.SpinId, 0);
        Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsJsonAsync(Root + "/cart", remove)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsJsonAsync(Root + "/cart", remove with { AddressId = "work", ConfirmClear = true })).StatusCode);
        var empty = await Post<BasketView>(a, "/demo/checkout", new DemoCheckout(full.Version));
        Assert.Empty(empty.Cart.Items);
        Assert.Single((await a.GetFromJsonAsync<GroceryOrder[]>(Root + "/orders"))!);
        (await a.DeleteAsync(Root + "/connection")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await a.GetAsync(Root + "/cart")).StatusCode);
        await Post<JsonElement>(a, "/demo", new { });
        Assert.Empty((await a.GetFromJsonAsync<GroceryOrder[]>(Root + "/orders"))!);
        Assert.Equal(0, app.Provider.Requests);
    }

    [Fact]
    public async Task Explicit_chat_selection_is_scoped_to_conversation_and_cannot_be_replayed()
    {
        using var app = new Local();
        using var a = app.Client(Guid.NewGuid().ToString());
        await Post<JsonElement>(a, "/demo", new { });
        async Task<AssistantReply> Ask(string message, Guid? conversationId = null) =>
            (await (await a.PostAsJsonAsync("/api/v1/assistant/messages", new { message, conversationId }))
                .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<AssistantReply>())!;
        var first = await Ask("Daksha, add 2 litres of Amul milk and 6 eggs to my Instamart cart");
        Assert.Contains("Instamart address 1", first.Reply);
        var id = first.ConversationId;
        Assert.Contains("Amul", (await Ask("Instamart address 1", id)).Reply);
        Assert.Contains("expired", (await Ask("Instamart add 1")).Reply);
        Assert.Contains("Eggs", (await Ask("Instamart add 1 x2", id)).Reply);
        Assert.Contains("₹192", (await Ask("Instamart add 1", id)).Reply);
        Assert.Contains("expired", (await Ask("Instamart add 1", id)).Reply);
        Assert.True((await Ask("Instamart cart", id)).IsSimulated);
        Assert.False(InstamartService.IsCommand("Add milk to my shopping list"));
        Assert.False(InstamartService.IsCommand("Buy milk"));
        Assert.False(InstamartService.IsCommand("add milk to my Instamart list"));
        Assert.Equal(0, app.Provider.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Swiggy_flow_binds_oauth_to_user_rotates_tokens_and_preserves_existing_cart(bool hosted)
    {
        using var app = new Local(enabled: !hosted, hosted: hosted);
        var id = Guid.NewGuid().ToString();
        using var a = app.Client(id);
        using var b = app.Client(Guid.NewGuid().ToString());
        async Task<string> Begin()
        {
            var uri = new Uri((await Post<AppAuthorizationResponse>(a, "/connect", new { })).AuthorizationUrl);
            Assert.Equal("mcp.swiggy.com", uri.Host);
            var q = QueryHelpers.ParseQuery(uri.Query);
            Assert.Equal("S256", q["code_challenge_method"]);
            Assert.Equal((hosted ? "https://api.example.test" : "http://localhost:5080") + Root + "/callback", q["redirect_uri"]);
            app.Provider.Challenge = q["code_challenge"].ToString();
            return q["state"].ToString();
        }
        var denied = await Begin();
        var cancel = await a.GetAsync(Root + "/callback?error=access_denied&state=" + denied);
        Assert.Equal("#cancelled", cancel.Headers.Location!.Fragment);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.GetAsync(Root + "/callback?code=x&state=" + denied)).StatusCode);
        var state = await Begin();
        using var browser = app.Client();
        var redirect = await browser.GetAsync(Root + "/callback?code=fake-authorization&state=" + state);
        Assert.DoesNotContain("fake-authorization", redirect.Headers.Location!.AbsoluteUri);
        var finish = new FinishSwiggy(redirect.Headers.Location.Fragment.Split('=')[1], state);
        Assert.Equal(HttpStatusCode.BadRequest, (await b.PostAsJsonAsync(Root + "/finish", finish)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsJsonAsync(Root + "/finish", finish with { State = "wrong" })).StatusCode);
        await Post<JsonElement>(a, "/finish", finish);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsJsonAsync(Root + "/finish", finish)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await b.GetAsync(Root + "/cart")).StatusCode);
        var saved = await a.GetStringAsync(Root + "/addresses");
        Assert.DoesNotContain("private-phone", saved);
        Assert.Equal(1, app.Provider.Refreshes);
        var account = await AppConnections.LoadAccountAsync(app.Db, id, "swiggy-instamart", default);
        var credentials = app.Db.GetCollection<IntegrationCredential>("integrationCredentials");
        var stored = await credentials.Find(c => c.ConnectionId == account!.ConnectionId).SingleAsync();
        Assert.StartsWith(hosted ? "v1.vmtest." : "v1.test.", stored.EncryptedValue);
        Assert.DoesNotContain("fresh-", stored.EncryptedValue);
        var page = await Post<GroceryPage>(a, "/search", new GrocerySearch("addr", "milk"));
        var milk = Assert.Single(page.Items);
        var cart = (await a.GetFromJsonAsync<BasketView>(Root + "/cart"))!;
        Assert.Equal("bread", Assert.Single(cart.Cart.Items).Item.SkuId);
        var change = new BasketChange("addr", cart.Version, milk.SkuId, milk.SpinId, 1, "milk", Price: 66);
        var result = await Post<BasketView>(a, "/cart", change);
        Assert.Equal(2, result.Cart.Items.Length);
        Assert.Equal(1, app.Provider.Updates);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.PostAsJsonAsync(Root + "/demo/checkout", new DemoCheckout(result.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync(Root + "/orders/other/status")).StatusCode);
        Assert.Contains("Arriving", await a.GetStringAsync(Root + "/orders/o1/status"));
        var calls = app.Provider.Requests;
        Assert.Contains("Arriving", await a.GetStringAsync(Root + "/orders/o1/status"));
        Assert.Equal(calls, app.Provider.Requests);
        (await a.DeleteAsync(Root + "/connection")).EnsureSuccessStatusCode();
        Assert.False(await credentials.Find(c => c.ConnectionId == account!.ConnectionId).AnyAsync());
        Assert.True(app.Provider.Logout);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"items":[{"quantity":2}]}""")]
    public void Incomplete_carts_are_never_treated_as_empty(string json)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Throws<AppException>(() => InstamartStore.ParseCart(doc.RootElement));
    }

    private sealed class FakeSwiggy : HttpMessageHandler, IHttpClientFactory
    {
        public int Requests, Refreshes, Updates;
        public bool Logout;
        public string Challenge = "";
        public HttpClient CreateClient(string name) => new(this, false);
        private static HttpResponseMessage Ok(object data) => new(HttpStatusCode.OK) { Content = JsonContent.Create(data) };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Requests++;
            Assert.Equal("mcp.swiggy.com", req.RequestUri!.Host);
            var body = req.Content is null ? default : await req.Content.ReadFromJsonAsync<JsonElement>(ct);
            switch (req.RequestUri.AbsolutePath)
            {
                case "/auth/register": return Ok(new { client_id = "test-daksh" });
                case "/auth/token":
                    if (body.GetProperty("grant_type").GetString() == "refresh_token")
                    {
                        Assert.Equal("first-refresh", body.GetProperty("refresh_token").GetString());
                        Refreshes++;
                        return Ok(new { access_token = "fresh-access", refresh_token = "fresh-refresh", expires_in = 5000 });
                    }
                    Assert.Equal(Challenge, AppConnections.Challenge(body.GetProperty("code_verifier").GetString()!));
                    return Ok(new { access_token = "first-access", refresh_token = "first-refresh", expires_in = 5000 });
                case "/auth/logout":
                    Assert.Equal("fresh-access", req.Headers.Authorization?.Parameter);
                    Logout = true;
                    return Ok(new { });
                default: Assert.Equal("/im", req.RequestUri.AbsolutePath); break;
            }
            if (req.Headers.Authorization?.Parameter == "first-access") return new(HttpStatusCode.Unauthorized);
            Assert.Equal("fresh-access", req.Headers.Authorization?.Parameter);
            var method = body.GetProperty("method").GetString();
            if (method == "initialize") return Ok(new { id = 1, result = new { protocolVersion = "2025-03-26" } });
            if (method == "notifications/initialized") return new(HttpStatusCode.Accepted);
            Assert.Equal("tools/call", method);
            var args = body.GetProperty("params").GetProperty("arguments");
            var bread = new { skuId = "bread", spinId = "s1", itemName = "Bread", quantity = 1, discountedFinalPrice = 40, isInStockAndAvailable = true };
            var milk = new { skuId = "milk", spinId = "s2", itemName = "Milk", quantity = 1, discountedFinalPrice = 66, isInStockAndAvailable = true };
            object data;
            switch (body.GetProperty("params").GetProperty("name").GetString())
            {
                case "get_addresses":
                    data = new { addresses = new[] { new { id = "addr", addressLine = "Demo Road", phoneNumber = "private-phone" } } };
                    return Ok(new { id = 2, result = new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(new { success = true, data }) } } } });
                case "search_products":
                    Assert.Equal("addr", args.GetProperty("addressId").GetString());
                    data = new { products = new[] { new { displayName = "Milk", variations = new[] { new { milk.skuId, milk.spinId, quantityDescription = "1 L", price = new { offerPrice = 66 }, isInStockAndAvailable = true } } } } };
                    break;
                case "get_cart":
                    data = new { selectedAddressDetails = new { id = "addr" }, cartTotalAmount = "₹40", items = Updates == 0 ? new[] { bread } : [bread, milk] };
                    break;
                case "update_cart":
                    Assert.Equal("addr", args.GetProperty("selectedAddressId").GetString());
                    Assert.Equal("bread", args.GetProperty("items")[0].GetProperty("skuId").GetString());
                    Assert.Equal("milk", args.GetProperty("items")[1].GetProperty("skuId").GetString());
                    Updates++;
                    throw new HttpRequestException("Lost response after update");
                case "get_orders":
                    data = new { orders = new[] { new { orderId = "o1", status = "Active", deliveryAddress = new { id = "addr" }, isActive = true } } };
                    break;
                case "get_delivery_status":
                    data = new { statusText = "Arriving", pollIntervalSec = 20 };
                    break;
                default: throw new InvalidOperationException("Unexpected tool");
            }
            return Ok(new { id = 2, result = new { structuredContent = data } });
        }
    }
}
