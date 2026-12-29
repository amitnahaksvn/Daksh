using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using static Daksh.Api.Modules.AppConnections;

namespace Daksh.Api.Modules;

internal sealed record SwiggyTokens(string Access, string Refresh, DateTimeOffset Expires, string ClientId);

/// <summary>Public OAuth client and the stateless JSON subset of Streamable HTTP used by Instamart.
/// Credentials never go through the configurable generic MCP connector or a model.</summary>
internal sealed class SwiggyClient(IHttpClientFactory clients, InstamartSettings settings)
{
    internal const string Origin = "https://mcp.swiggy.com";
    private const string Version = "2025-03-26";
    private readonly SemaphoreSlim registration = new(1);
    private string? clientId;
    internal string Callback => settings.Callback;
    internal string Landing => settings.Landing;
    internal bool AllowDemo => settings.Local;
    private HttpClient Client => clients.CreateClient("instamart");

    internal async Task<string> RegisterAsync(CancellationToken ct)
    {
        if (settings.ClientId is { Length: > 0 } preset) return preset;
        await registration.WaitAsync(ct);
        try
        {
            if (clientId is not null) return clientId;
            using var res = await Client.PostAsJsonAsync(Origin + "/auth/register", new
            {
                client_name = settings.Hosted ? "Daksh" : "Daksh Local", redirect_uris = new[] { Callback }, token_endpoint_auth_method = "none",
                grant_types = new[] { "authorization_code", "refresh_token" }, response_types = new[] { "code" }
            }, ct);
            if (!res.IsSuccessStatusCode) throw new AppException(502, "Swiggy declined registration. Check access for the configured callback.");
            var reply = await res.Content.ReadFromJsonAsync<JsonElement>(ct);
            return clientId = Required(reply, "client_id");
        }
        finally { registration.Release(); }
    }

    internal string Authorize(string id, string verifier, string state) =>
        QueryHelpers.AddQueryString(Origin + "/auth/authorize", new Dictionary<string, string?>
        {
            ["response_type"] = "code", ["client_id"] = id, ["redirect_uri"] = Callback,
            ["code_challenge"] = Challenge(verifier), ["code_challenge_method"] = "S256",
            ["state"] = state, ["scope"] = "mcp:tools"
        });

    internal Task<SwiggyTokens> ExchangeAsync(string id, string code, string verifier, CancellationToken ct) =>
        TokenAsync(id, new { grant_type = "authorization_code", client_id = id, code, code_verifier = verifier, redirect_uri = Callback }, ct);

    internal Task<SwiggyTokens> RefreshAsync(SwiggyTokens tokens, CancellationToken ct) =>
        TokenAsync(tokens.ClientId, new { grant_type = "refresh_token", client_id = tokens.ClientId, refresh_token = tokens.Refresh }, ct);

    private async Task<SwiggyTokens> TokenAsync(string id, object body, CancellationToken ct)
    {
        using var res = await Client.PostAsJsonAsync(Origin + "/auth/token", body, ct);
        if (!res.IsSuccessStatusCode)
            throw (int)res.StatusCode is 400 or 401 or 403 or 419 ? Reconnect() : Unavailable();
        var json = await res.Content.ReadFromJsonAsync<JsonElement>(ct);
        var seconds = Num(json, "expires_in");
        if (seconds <= 0 || (Str(json, "scope") is { } scopes && !scopes.Split(' ').Contains("mcp:tools"))) throw Reconnect();
        return new(Required(json, "access_token"), Required(json, "refresh_token"), DateTimeOffset.UtcNow.AddSeconds(seconds), id);
    }

    internal async Task<bool> LogoutAsync(SwiggyTokens tokens, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, Origin + "/auth/logout");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Access);
        using var res = await Client.SendAsync(req, ct);
        return res.IsSuccessStatusCode;
    }

    internal static AppException Reconnect() => new(409, "Disconnect and sign in to Swiggy again.", "reconnect_required");
    internal static AppException Unavailable() => new(502, "Swiggy could not complete this request. Check your connection.");
    internal static AppException Invalid() => new(502, "Instamart returned incomplete data. Refresh before making any changes.");
    internal static string Required(JsonElement e, string path) => J.S(e, path) is { Length: > 0 } value ? value : throw Invalid();

    internal async Task<JsonElement> CallAsync(string token, string tool, object args, CancellationToken ct)
    {
        if (tool is not ("get_addresses" or "search_products" or "get_cart" or "update_cart" or "clear_cart" or "get_orders" or "get_delivery_status"))
            throw new AppException(403, "This Instamart action is not available.");
        using var client = Client;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
        var init = await RpcAsync(client, 1, "initialize", new { protocolVersion = Version, capabilities = new { }, clientInfo = new { name = "Daksh", version = "1.0" } }, ct);
        var version = Required(init, "protocolVersion");
        if (version is not ("2025-03-26" or "2025-06-18" or "2025-11-25" or "2024-11-05")) throw Invalid();
        client.DefaultRequestHeaders.Add("MCP-Protocol-Version", version);
        await RpcAsync(client, null, "notifications/initialized", new { }, ct);
        var result = await RpcAsync(client, 2, "tools/call", new { name = tool, arguments = args }, ct);
        if (Flag(result, "isError")) throw ToolFailure();
        var data = Obj(result, "structuredContent");
        if (data.ValueKind != JsonValueKind.Object || !data.EnumerateObject().Any())
        {
            using var envelope = JsonDocument.Parse(Required(result, "content[0].text"));
            data = envelope.RootElement.Clone();
        }
        if (Obj(data, "success").ValueKind == JsonValueKind.False || Obj(data, "error").ValueKind == JsonValueKind.Object) throw ToolFailure();
        return Obj(data, "data").ValueKind == JsonValueKind.Object ? Obj(data, "data") : data;
    }

    private static AppException ToolFailure() => new(502, "Instamart could not complete this action. Check the address, stock and cart in Swiggy.");

    private static async Task<JsonElement> RpcAsync(HttpClient client, int? id, string method, object parameters, CancellationToken ct)
    {
        object payload = id is null ? new { jsonrpc = "2.0", method } : new { jsonrpc = "2.0", id, method, @params = parameters };
        using var res = await client.PostAsJsonAsync(Origin + "/im", payload, ct);
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new AppException(409, "Swiggy session expired.", "refresh");
        if ((int)res.StatusCode == 419) throw Reconnect();
        if ((int)res.StatusCode == 429) throw new AppException(429, "Swiggy is busy. Wait before trying again.");
        if (!res.IsSuccessStatusCode) throw Unavailable();
        if (id is null) return default;
        var json = await res.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (J.S(json, "error.code") == "-32001") throw new AppException(409, "Swiggy session expired.", "refresh");
        if (Obj(json, "error").ValueKind == JsonValueKind.Object) throw ToolFailure();
        if (Num(json, "id") != id || Obj(json, "result").ValueKind != JsonValueKind.Object) throw Invalid();
        return Obj(json, "result");
    }
}
