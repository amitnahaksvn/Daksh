using System.Net;
using System.Text;
using System.Text.Json;
using Daksh.Api.Modules;
using Microsoft.Extensions.Configuration;

namespace Daksh.Api.Tests;

public class WhatsAppBusinessTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Seen { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
            return respond(request);
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory { public HttpClient CreateClient(string name) => new(handler, false); }

    private static ProviderCtx Ctx(Handler h) => new()
    {
        App = ProviderApps.Get("whatsapp-business"), Db = null!, Config = new ConfigurationBuilder().Build(), Clients = new Factory(h), Cred = new() { ["accessToken"] = "TOK", ["phoneNumberId"] = "1090000000000", ["wabaId"] = "1020000000000" }, Settings = [],
        Account = new AppAccountDoc { ConnectionId = "c", UserId = "u", AppKey = "whatsapp-business", AccountId = "a", Extra = [] },
    };

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    private static Task<ActionResult> Run(ProviderCtx c, string id, params (string, string)[] input) => c.App.Actions.Single(a => a.Id == id).Run(c, input.ToDictionary(i => i.Item1, i => i.Item2));
    private static Task<IReadOnlyList<AppItem>> Load(ProviderCtx c, string id) => c.App.Views.Single(v => v.Id == id).Load(c, new Dictionary<string, string>());

    [Fact]
    public void The_phone_number_is_reduced_to_digits_and_short_ones_are_refused()
    {
        Assert.Equal("919876543210", ProviderApps.WabaPhone("+91 98765-43210"));
        Assert.Throws<AppException>(() => ProviderApps.WabaPhone("12345"));
    }

    [Fact]
    public async Task Probe_names_the_number_and_the_token_is_sent_as_a_bearer()
    {
        var h = new Handler(_ => Json("""{"display_phone_number":"+91 98765 43210","verified_name":"Asha Stores"}"""));
        var p = await ProviderApps.Get("whatsapp-business").Credentials!.Probe(Ctx(h));
        Assert.Equal("Asha Stores (+91 98765 43210)", p.Name);
        Assert.Equal("Bearer TOK", h.Seen[0].Request.Headers.Authorization!.ToString());
        Assert.Contains("/1090000000000?", h.Seen[0].Request.RequestUri!.ToString());
    }

    [Fact]
    public async Task Templates_list_with_status_and_the_approved_view_gives_name_and_language_ids()
    {
        var h = new Handler(r => Json(r.RequestUri!.Query.Contains("APPROVED") ? """{"data":[{"name":"order_update","language":"en_US"}]}""" : """{"data":[{"name":"order_update","language":"en_US","status":"APPROVED","category":"UTILITY"}]}"""));
        var t = await Load(Ctx(h), "templates");
        Assert.Equal(("order_update/en_US", "approved"), (t[0].Id, t[0].Badge));
        Assert.Equal("order_update/en_US", (await Load(Ctx(h), "approved"))[0].Id);
    }

    [Fact]
    public async Task Sending_a_template_posts_the_name_language_and_body_variables()
    {
        var h = new Handler(_ => Json("""{"messages":[{"id":"wamid.1"}]}"""));
        await Run(Ctx(h), "template", ("to", "+91 98765 43210"), ("template", "order_update/en_US"), ("variables", "Asha | Order 1042"));
        var body = JsonDocument.Parse(h.Seen[0].Body).RootElement;
        Assert.Equal("919876543210", body.GetProperty("to").GetString());
        Assert.Equal("order_update", body.GetProperty("template").GetProperty("name").GetString());
        Assert.Equal("en_US", body.GetProperty("template").GetProperty("language").GetProperty("code").GetString());
        Assert.Equal("Order 1042", body.GetProperty("template").GetProperty("components")[0].GetProperty("parameters")[1].GetProperty("text").GetString());
        await Assert.ThrowsAsync<AppException>(() => Run(Ctx(h), "template", ("to", "+919876543210"), ("template", "../evil"), ("variables", "")));
    }

    [Fact]
    public async Task Sending_text_and_updating_the_profile_validate_their_input()
    {
        var h = new Handler(_ => Json("{}"));
        await Run(Ctx(h), "text", ("to", "919876543210"), ("body", "Hello"));
        Assert.Equal("Hello", JsonDocument.Parse(h.Seen[0].Body).RootElement.GetProperty("text").GetProperty("body").GetString());
        await Assert.ThrowsAsync<AppException>(() => Run(Ctx(h), "text", ("to", "919876543210"), ("body", new string('x', 4097))));
        await Assert.ThrowsAsync<AppException>(() => Run(Ctx(h), "profile", ("about", ""), ("description", ""), ("email", ""), ("website", "")));
        await Assert.ThrowsAsync<AppException>(() => Run(Ctx(h), "profile", ("about", ""), ("description", ""), ("email", ""), ("website", "http://insecure.example")));
        await Run(Ctx(h), "profile", ("about", "Open 9 to 6"), ("description", ""), ("email", ""), ("website", "https://example.com"));
        var last = JsonDocument.Parse(h.Seen[^1].Body).RootElement;
        Assert.Equal("Open 9 to 6", last.GetProperty("about").GetString());
        Assert.Equal("https://example.com/", last.GetProperty("websites")[0].GetString());
    }
}
