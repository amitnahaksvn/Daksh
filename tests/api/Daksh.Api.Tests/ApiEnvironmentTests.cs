using System.Net;
using System.Net.Http.Json;
using Daksh.Ai;
using Daksh.Api.Modules;
using Daksh.Integrations;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Daksh.Api.Tests;

public class ApiEnvironmentTests
{
    [Theory]
    [InlineData("true", "https://api.example.test", "https://web.example.test", true)]
    [InlineData("false", "https://api.example.test", "https://web.example.test", false)]
    [InlineData("true", "http://api.example.test", "https://web.example.test", false)]
    [InlineData("true", "https://localhost", "https://web.example.test", false)]
    [InlineData("true", "https://api.example.test", "https://other.example.test", false)]
    [InlineData("true", "https://api.example.test?redirect=", "https://web.example.test", false)]
    [InlineData("true", "", "https://web.example.test", false)]
    public void Oracle_settings_use_server_environment_names_and_fail_closed(string enabled, string api, string web, bool expected)
    {
        // Isolate each test's synthetic variables from real developer and machine settings.
        var prefix = $"DAKSH_TEST_{Guid.NewGuid():N}_";
        var values = new Dictionary<string, string>
        {
            ["Instamart__HostedEnabled"] = enabled,
            ["Instamart__OAuth__RedirectUri"] = api + "/api/integrations/instamart/callback",
            ["Instamart__OAuth__FrontendUrl"] = web + "/apps/swiggy-instamart/",
            ["Cors__AllowedOrigins__0"] = "https://web.example.test",
            ["Ai__Gemini__ApiKey"] = "fake-test-key"
        };
        try
        {
            foreach (var (k, v) in values) Environment.SetEnvironmentVariable(prefix + k, v);
            var config = new ConfigurationBuilder().AddEnvironmentVariables(prefix).Build();
            var env = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = "Production" }).Environment;
            var options = InstamartSettings.Read(config, env);
            Assert.Equal(expected, options.Hosted);
            Assert.False(options.Local);
            using var services = new ServiceCollection().AddDakshIntegrations(config).BuildServiceProvider();
            var router = services.GetRequiredService<IModelRouter>();
            Assert.IsType<GeminiChatClient>(router.Select(AiTask.Chat, new UserAiContext("one", false, true)).Client);
            Assert.True(router.Select(AiTask.Chat, new UserAiContext("two", false, false)).IsSimulated);
        }
        finally
        {
            foreach (var k in values.Keys) Environment.SetEnvironmentVariable(prefix + k, null);
        }
    }

    [Fact]
    public async Task Shared_Gemini_key_is_sent_only_in_a_header()
    {
        using var gemini = new GeminiChatClient(new HttpClient(new FakeGoogle()), "fake-test-key", "unit-test");
        var response = await gemini.GetResponseAsync([new ChatMessage(ChatRole.User, "hello")]);
        Assert.Equal("ok", response.Text);
    }

    private sealed class FakeGoogle : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/unit-test:generateContent", request.RequestUri!.AbsoluteUri);
            Assert.Equal("fake-test-key", Assert.Single(request.Headers.GetValues("x-goog-api-key")));
            Assert.DoesNotContain("fake-test-key", await request.Content!.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { candidates = new[] { new { content = new { parts = new[] { new { text = "ok" } } } } } })
            };
        }
    }
}
