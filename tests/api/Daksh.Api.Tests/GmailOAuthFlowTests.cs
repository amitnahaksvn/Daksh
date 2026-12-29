using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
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

public class GmailOAuthFlowTests
{
    private const string Root = "/api/integrations/gmail";
    private const string Callback = "https://api.example.test" + Root + "/callback";
    private const string Landing = "https://app.example.test/apps/gmail";

    [Fact]
    public async Task Connect_refresh_enforce_permissions_and_revoke_with_fake_Google()
    {
        var google = new FakeGoogle();
        using var root = new DakshApiFactory();
        using var factory = root.WithWebHostBuilder(b =>
        {
            b.UseSetting("Gmail:OAuth:ClientId", "test-client");
            b.UseSetting("Gmail:OAuth:ClientSecret", google.TestSecret);
            b.UseSetting("Gmail:OAuth:RedirectUri", Callback);
            b.UseSetting("Gmail:OAuth:FrontendUrl", Landing);
            b.ConfigureServices(s => s.AddSingleton<IHttpClientFactory>(google));
        });
        HttpClient NewUser()
        {
            var user = $"gmail-{Guid.NewGuid():N}";
            var c = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            var token = factory.Services.GetRequiredService<UserTokenService>().CreateAccessToken(user, $"{user}@example.test");
            c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            return c;
        }
        using var client = NewUser();
        var db = factory.Services.GetRequiredService<IMongoDatabase>();

        async Task<string> Start()
        {
            var res = await client.PostAsync(Root + "/connect?features=gmail_full", null);
            var url = (await res.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<GmailAuthorizationResponse>())!.AuthorizationUrl;
            Assert.DoesNotContain(google.TestSecret, url);
            var query = QueryHelpers.ParseQuery(new Uri(url).Query);
            Assert.Equal(Callback, query["redirect_uri"]);
            Assert.Equal(GmailScopes.ForFeatures("gmail_full"), query["scope"]);
            google.Challenge = query["code_challenge"].ToString();
            return Callback + "?state=" + query["state"];
        }

        var denied = await Start();
        Assert.Equal(Landing + "?error=consent_denied", (await client.GetAsync(denied + "&error=access_denied")).Headers.Location?.AbsoluteUri);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(denied + "&code=test")).StatusCode);
        var callback = await Start() + "&code=test";
        Assert.Equal(Landing + "?status=connected", (await client.GetAsync(callback)).Headers.Location?.AbsoluteUri);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(callback)).StatusCode);
        var accounts = await client.GetFromJsonAsync<JsonElement[]>(Root + "/accounts");
        var id = Assert.Single(accounts!).GetProperty("id").GetString();
        using var other = NewUser();
        Assert.Empty((await other.GetFromJsonAsync<JsonElement[]>(Root + "/accounts"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{Root}/accounts/{id}/permissions")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsync($"{Root}/accounts/{id}/test", null)).StatusCode);
        Assert.False(google.Refreshed);

        var credentials = db.GetCollection<IntegrationCredential>("integrationCredentials");
        var saved = await credentials.Find(c => c.ConnectionId == id).SingleAsync();
        Assert.DoesNotContain(google.Refresh, saved.EncryptedValue);
        google.Partial = true;
        var partial = await client.GetAsync(await Start() + "&code=test");
        Assert.Equal(Landing + "?error=insufficient_scope", partial.Headers.Location?.AbsoluteUri);
        Assert.True(saved.EncryptedValue == (await credentials.Find(c => c.ConnectionId == id).SingleAsync()).EncryptedValue);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Root + "/messages")).StatusCode);
        Assert.True(google.Refreshed);
        var message = new { to = "recipient@example.test", subject = "Offline", body = "Fictional test message" };
        (await client.PostAsJsonAsync(Root + "/drafts", message)).EnsureSuccessStatusCode();
        Assert.Equal(0, google.Sends);
        (await client.PostAsJsonAsync(Root + "/messages", message)).EnsureSuccessStatusCode();
        var original = await client.GetFromJsonAsync<GmailMessage>(Root + "/messages/demo");
        Assert.Equal("Offline", original!.Subject);
        (await client.PostAsJsonAsync(Root + "/messages/demo/reply", new { body = "Reply", send = true })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync(Root + "/messages/demo/forward", new { message.to, note = "Forward" })).EnsureSuccessStatusCode();
        Assert.Equal(3, google.Sends);
        (await client.PostAsJsonAsync(Root + "/labels", new { name = "Offline" })).EnsureSuccessStatusCode();
        (await client.PostAsync(Root + "/messages/demo/actions/star", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync(Root + "/messages/demo?confirm=false")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync(Root + "/messages/demo?confirm=true")).StatusCode);
        var settings = (await client.GetFromJsonAsync<GmailAccountConfig>(Root + "/config"))!;
        settings.Sync.Enabled = false;
        settings.Permissions.Overrides[GmailPermission.Search] = false;
        settings.Permissions.Overrides[GmailPermission.CreateFilters] = true;
        settings.Permissions.Overrides[GmailPermission.ReadAttachments] = false;
        settings.Permissions.Overrides[GmailPermission.PermanentDelete] = true;
        (await client.PutAsJsonAsync(Root + "/config", settings)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync(Root + "/filters", new { subject = "Offline", star = true })).EnsureSuccessStatusCode();
        var blocked = await client.PostAsJsonAsync(Root + "/messages/demo/forward", new { message.to, includeAttachments = true });
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Equal(3, google.Sends);
        (await client.DeleteAsync(Root + "/messages/demo?confirm=true")).EnsureSuccessStatusCode();
        Assert.True(google.Deleted);
        var run = await client.PostAsync(Root + "/sync/run", null);
        Assert.Equal("skipped", (await run.Content.ReadFromJsonAsync<GmailSyncRun>())!.Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Root + "/messages?q=custom")).StatusCode);
        settings = (await client.GetFromJsonAsync<GmailAccountConfig>(Root + "/config"))!;
        settings.Permissions.Overrides[GmailPermission.Read] = false;
        settings.Permissions.Overrides[GmailPermission.Search] = true;
        (await client.PutAsJsonAsync(Root + "/config", settings)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Root + "/messages")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Root + "/messages/demo")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(Root + "/messages/demo/forward", new { message.to })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Root + "/messages?q=custom")).StatusCode);
        (await client.PostAsync(Root + "/disconnect", null)).EnsureSuccessStatusCode();
        Assert.True(google.Revoked);
        Assert.False(await credentials.Find(c => c.ConnectionId == id).AnyAsync());
    }

    // All outgoing HTTP is handled in memory. Fail on any unplanned provider call.
    internal sealed class FakeGoogle : HttpMessageHandler, IHttpClientFactory
    {
        public string TestSecret { get; } = Guid.NewGuid().ToString("N");
        public string Refresh { get; } = Guid.NewGuid().ToString("N");
        public string? Challenge { get; set; }
        public bool Partial, Refreshed, Revoked, Deleted;
        public int Sends, Writes;
        public string[] Matches = [];
        public string LastRaw = "";
        public bool FailSend;
        public HttpClient CreateClient(string name) => new(this, false) { BaseAddress = new Uri($"https://{name}.invalid/") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
            var form = QueryHelpers.ParseQuery(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/token":
                    Assert.True(form["client_secret"] == TestSecret);
                    if (form["grant_type"] == "refresh_token")
                    {
                        Assert.True(form["refresh_token"] == Refresh);
                        Refreshed = true;
                        return Json(new { access_token = "refreshed", expires_in = 3600 });
                    }
                    Assert.Equal(Callback, form["redirect_uri"]);
                    Assert.Equal(Challenge, WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))));
                    return Json(new { access_token = "short-lived", refresh_token = Refresh, expires_in = 1,
                        scope = Partial ? GmailScopes.Full : GmailScopes.ForFeatures("gmail_full") });
                case "/users/me/profile": return Json(new { emailAddress = "fictional@example.test" });
                case "/users/me/messages":
                    Assert.True(request.Headers.Authorization?.Parameter == "refreshed");
                    return Json(new { messages = Matches.Select(id => new { id }) });
                case "/users/me/messages/demo":
                    if (request.Method == HttpMethod.Delete)
                    {
                        Deleted = true;
                        return new HttpResponseMessage(HttpStatusCode.NoContent);
                    }
                    Assert.Equal(HttpMethod.Get, request.Method);
                    return Json(new
                    {
                        id = "demo", threadId = "thread",
                        raw = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes("From: sender@example.test\r\nSubject: Offline\r\n\r\nHello")),
                        payload = new { headers = new[] { new { name = "From", value = "sender@example.test" }, new { name = "Subject", value = "Offline" } } },
                    });
                case "/users/me/messages/send":
                    Assert.Equal(HttpMethod.Post, request.Method);
                    Sends++;
                    LastRaw = (await request.Content!.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("raw").GetString()!;
                    if (FailSend) return new HttpResponseMessage(HttpStatusCode.BadGateway);
                    return Json(new { id = "sent" });
                case "/users/me/drafts":
                case "/users/me/drafts/demo":
                case "/users/me/drafts/send":
                case "/users/me/messages/demo/trash":
                case "/users/me/messages/demo/untrash":
                case "/users/me/labels/demo":
                case "/users/me/settings/filters/demo":
                case "/users/me/settings/vacation":
                case "/users/me/settings/language":
                case "/users/me/settings/sendAs/fictional%40example.test":
                case "/users/me/settings/sendAs/fictional@example.test":
                case "/users/me/messages/demo/modify":
                case "/users/me/labels":
                case "/users/me/settings/filters":
                    if (request.Method == HttpMethod.Get)
                    {
                        return request.RequestUri.AbsolutePath switch
                        {
                            "/users/me/labels" => Json(new { labels = new[] { new { id = "demo", type = "user", name = "Offline" } } }),
                            "/users/me/drafts" => Json(new { drafts = new[] { new { id = "demo" } } }),
                            "/users/me/drafts/demo" => Json(new { message = new { id = "version1", threadId = "t1", payload = new { headers = new[] { new { name = "To", value = "draft@example.test" }, new { name = "Subject", value = "Draft" } } } } }),
                            "/users/me/settings/filters" => Json(new { filter = Array.Empty<object>() }),
                            _ => throw new InvalidOperationException("Unexpected GET")
                        };
                    }
                    Writes++;
                    return Json(new { id = "demo", name = "Offline" });
                case "/revoke":
                    Revoked = form["token"] == Refresh;
                    return Json(new { });
                default: throw new InvalidOperationException("Unexpected provider call");
            }
        }
    }
}
