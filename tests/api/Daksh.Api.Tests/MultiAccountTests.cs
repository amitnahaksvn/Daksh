using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Daksh.Api.Auth;
using Daksh.Api.Modules;
using Daksh.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;

namespace Daksh.Api.Tests;

/// <summary>Several WhatsApp accounts for one person. The bridge service is faked, so nothing leaves the process.</summary>
public class MultiAccountTests : IClassFixture<DakshApiFactory>
{
    private const string Key = "multi-account-test-key";

    private sealed class FakeBridge : HttpMessageHandler
    {
        public List<string> Seen { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Seen) Seen.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"status":"Connecting"}""", Encoding.UTF8, "application/json") });
        }
    }

    private readonly FakeBridge _bridge = new();
    private readonly WebApplicationFactory<Program> _f;

    public MultiAccountTests(DakshApiFactory root) => _f = root.WithWebHostBuilder(b =>
    {
        b.UseSetting("Integrations:Whatsapp:InternalServiceKey", Key);
        b.ConfigureServices(s => s.AddHttpClient<WhatsAppIntegrationProvider>().ConfigurePrimaryHttpMessageHandler(() => _bridge));
    });

    private IMongoCollection<IntegrationConnection> Connections => _f.Services.GetRequiredService<IMongoDatabase>().GetCollection<IntegrationConnection>("integrationConnections");

    private HttpClient NewUser()
    {
        var user = $"multi-{Guid.NewGuid():N}";
        var c = _f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _f.Services.GetRequiredService<UserTokenService>().CreateAccessToken(user, $"{user}@test.local").Token);
        return c;
    }

    private static async Task<string> Connect(HttpClient c, string query = "")
    {
        var res = await c.PostAsync("/api/integrations/whatsapp/connect" + query, null);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("connectionId").GetString()!;
    }

    private static async Task<List<string>> Listed(HttpClient c) =>
        [.. (await c.GetFromJsonAsync<JsonElement>("/api/integrations/whatsapp/connections")).EnumerateArray().Select(a => a.GetProperty("connectionId").GetString()!)];

    private async Task Report(string connectionId, string status, string? account = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/integrations/whatsapp/internal/events")
        {
            Content = JsonContent.Create(new { connectionId, eventType = "WhatsApp" + status, status, accountIdentifier = account }),
        };
        request.Headers.Add("X-Internal-Key", Key);
        (await _f.CreateClient().SendAsync(request)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Adding_an_account_keeps_the_first_and_reuses_an_unfinished_sign_in()
    {
        var c = NewUser();
        var first = await Connect(c);
        await Report(first, "Connected", "919800000001:1@s.whatsapp.net");

        var second = await Connect(c, "?add=true");
        Assert.NotEqual(first, second);
        Assert.Equal(second, await Connect(c, "?add=true"));
        Assert.Equal(first, await Connect(c)); // without "add" it is still the working account
        Assert.Equal([first, second], await Listed(c));
        Assert.Equal(HttpStatusCode.NotFound, (await NewUser().PostAsync($"/api/integrations/whatsapp/connect?connectionId={first}", null)).StatusCode);
    }

    [Fact]
    public async Task The_same_number_cannot_be_linked_twice()
    {
        var c = NewUser();
        var first = await Connect(c);
        await Report(first, "Connected", "919800000002:1@s.whatsapp.net");
        var second = await Connect(c, "?add=true");
        await Report(second, "Connected", "919800000002:2@s.whatsapp.net");

        Assert.Equal([first], await Listed(c));
        Assert.Equal("That account is already connected.", (await Connections.Find(x => x.Id == second).FirstAsync()).LastError);
        Assert.Contains($"/sessions/{second}/disconnect", _bridge.Seen);
    }

    [Fact]
    public async Task An_account_signed_out_from_the_phone_stays_listed_but_a_removed_one_does_not()
    {
        var c = NewUser();
        var first = await Connect(c);
        await Report(first, "Connected", "919800000003@s.whatsapp.net");
        await Report(first, "Disconnected");
        Assert.Equal([first], await Listed(c));

        (await c.PostAsync($"/api/integrations/{first}/disconnect", null)).EnsureSuccessStatusCode();
        Assert.Empty(await Listed(c));
    }

    [Fact]
    public async Task There_is_a_limit_on_linked_accounts()
    {
        var c = NewUser();
        for (var i = 0; i < 5; i++) await Report(await Connect(c, "?add=true"), "Connected", $"91980000010{i}@s.whatsapp.net");
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsync("/api/integrations/whatsapp/connect?add=true", null)).StatusCode);
    }
}
