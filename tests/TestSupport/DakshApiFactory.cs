using Daksh.Api.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Daksh.TestSupport;

/// <summary>Hosts the real API in-process with dev authentication. Data persistence is pending the MongoDB
/// rebuild, so endpoints backed by it return 501 for now (see AssistantModule/TasksModule/PlatformModules).</summary>
public sealed class DakshApiFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        // UseSetting applies before Program.cs reads configuration (ConfigureAppConfiguration does not).
        builder.UseSetting("Auth:Mode", "Development");
        builder.UseSetting("Mongo:ConnectionString", "mongodb://localhost:27017");
        builder.UseSetting("Mongo:Database", "daksh-test");
        builder.UseSetting("Connectors:Worker", "false");
        builder.UseSetting("Reminders:Worker", "false");
        // Per-user endpoints require a self-issued session token (see AuthSetup.UserScheme), so give the API a signing key and mint tokens in ClientFor.
        builder.UseSetting("Auth:Jwt:SigningKey", "and0LXNpZ25pbmcta2V5LWZvci10ZXN0cy1vbmx5LTAxMjM0NTY3ODk=");
        builder.UseSetting("Auth:Jwt:Issuer", "daksh-test");
        builder.UseSetting("Auth:Jwt:Audience", "daksh-test");
        // The API refuses to start without an encryption key for stored sign-ins. This one is for tests only (32 bytes, base64).
        builder.UseSetting("Security:Encryption:ActiveKeyId", "test");
        builder.UseSetting("Security:Encryption:Keys:test", "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=");
    }

    public HttpClient ClientFor(string user)
    {
        var c = CreateClient();
        c.DefaultRequestHeaders.Add("X-Dev-User", user);
        c.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Services.GetRequiredService<UserTokenService>().CreateAccessToken(user, $"{user}@test.local").Token);
        return c;
    }
}
