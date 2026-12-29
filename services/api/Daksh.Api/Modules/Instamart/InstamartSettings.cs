using System.Net;

namespace Daksh.Api.Modules;

/// <summary>The API operator chooses the two public URLs. Never construct a return URL from request headers.</summary>
internal sealed record InstamartSettings(bool Local, bool Hosted, string Callback, string Landing, string? ClientId)
{
    private const string CallbackPath = "/api/integrations/instamart/callback";
    private const string Page = "/apps/swiggy-instamart";

    internal static InstamartSettings Read(IConfiguration config, IHostEnvironment environment)
    {
        var id = config["Instamart:ClientId"]?.Trim();
        if (environment.IsDevelopment() ||
            (environment.IsEnvironment("Testing") && config.GetValue<bool>("Instamart:Test")))
        {
            const string api = "http://localhost:5080";
            const string web = "http://localhost:3000";
            return new(true, false, api + CallbackPath, web + Page, id);
        }

        var callback = config["Instamart:OAuth:RedirectUri"];
        var landing = config["Instamart:OAuth:FrontendUrl"];
        if (bool.TryParse(config["Instamart:HostedEnabled"], out var enabled) && enabled &&
            PublicUrl(callback, CallbackPath) && PublicUrl(landing, Page) &&
            config.GetSection("Cors:AllowedOrigins").GetChildren().Any(origin =>
                string.Equals(origin.Value, new Uri(landing!).GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)))
            return new(false, true, callback!, landing!, id);

        return new(false, false, "", "", null);
    }

    private static bool PublicUrl(string? value, string path) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        !uri.IsLoopback && uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.') &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        (uri.AbsolutePath == path || (path == Page && uri.AbsolutePath == Page + "/")) && uri.AbsoluteUri == value;

    internal bool Allows(HttpContext http)
    {
        if (Hosted) return string.Equals(http.Request.Host.Value, new Uri(Callback).Authority, StringComparison.OrdinalIgnoreCase);
        return Local && http.Request.Host.Host is "localhost" or "127.0.0.1" or "[::1]"
            && (http.Connection.RemoteIpAddress is { } ip ? IPAddress.IsLoopback(ip) :
                http.RequestServices.GetRequiredService<IHostEnvironment>().IsEnvironment("Testing"));
    }
}
