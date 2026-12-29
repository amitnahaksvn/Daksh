using System.Security.Cryptography;
using System.Text.Json;
using Daksh.Api.Auth;
using Daksh.Platform.Security;
using Microsoft.Extensions.Caching.Memory;
using MongoDB.Driver;
using static Daksh.Api.Modules.AppConnections;

namespace Daksh.Api.Modules;

internal sealed record GrocerySearch(string AddressId, string Query, int Offset = 0);
internal sealed record FinishSwiggy(string Ticket, string State);
internal sealed record DemoCheckout(string Version);

internal static class InstamartModule
{
    internal const string Key = "swiggy-instamart";
    internal static readonly IntegrationCatalogEntry Entry = new()
    {
        IntegrationKey = Key, Name = "Swiggy Instamart", Category = "Shopping", Icon = "SiSwiggy", Color = "#FC8019",
        Description = "Search groceries and manage your own Instamart cart.", IsEnabled = true
    };

    internal static bool Available(HttpContext http) =>
        http.RequestServices.GetRequiredService<InstamartSettings>().Allows(http);

    public static void AddInstamart(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.AddSingleton(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var settings = InstamartSettings.Read(config, sp.GetRequiredService<IHostEnvironment>());
            if (!settings.Local && !settings.Hosted && bool.TryParse(config["Instamart:HostedEnabled"], out var enabled) && enabled)
                sp.GetRequiredService<ILogger<InstamartSettings>>().LogWarning("Instamart disabled. Check HTTPS callback, web URL and allowed CORS origins.");
            return settings;
        });
        services.AddHttpClient("instamart", c => { c.Timeout = TimeSpan.FromSeconds(15); c.MaxResponseContentBufferSize = 4_000_000; })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddSingleton<SwiggyClient>();
        services.AddSingleton<InstamartService>();
    }

    public static void MapInstamart(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/integrations/instamart").WithTags("Instamart").RequireAuthorization(AuthSetup.UserScheme);
        group.AddEndpointFilter(async (ctx, next) =>
        {
            if (!Available(ctx.HttpContext)) return Results.NotFound();
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            ctx.HttpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
            try { return await next(ctx); }
            catch (AppException ex) { return Fail(ex); }
            catch (JsonException) { return Fail(SwiggyClient.Invalid()); }
            catch (CryptographicException) { return Fail(SwiggyClient.Reconnect()); }
            catch (HttpRequestException) { return Fail(SwiggyClient.Unavailable()); }
            catch (TaskCanceledException) { return Results.Problem(statusCode: 504, title: "Instamart timed out. Refresh your cart before trying again."); }
        });
        group.MapGet("/status", (InstamartService s, ClaimsPrincipalAccessor who, CancellationToken ct) => s.Status(who.UserId, ct));
        group.MapPost("/demo", (InstamartService s, ClaimsPrincipalAccessor who, CancellationToken ct) => s.StartDemo(who.UserId, ct));
        group.MapPost("/connect", (HttpContext http, InstamartSettings settings, InstamartService s, ClaimsPrincipalAccessor who, CancellationToken ct) =>
        {
            // A browser returning to a different web origin cannot recover the original tab's sign-in state.
            if (settings.Hosted && http.Request.Headers.TryGetValue("Origin", out var origin) &&
                !string.Equals(origin.ToString(), new Uri(settings.Landing).GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
                throw new AppException(403, $"Start Swiggy sign-in from {settings.Landing}");
            return s.Begin(who.UserId, ct);
        });
        group.MapGet("/callback", (InstamartService s, string? state, string? code, string? error, CancellationToken ct) =>
            s.Callback(state, code, error, ct)).AllowAnonymous();
        group.MapPost("/finish", (FinishSwiggy body, InstamartService s, ClaimsPrincipalAccessor who, CancellationToken ct) => s.Finish(who.UserId, body, ct));
        group.MapDelete("/connection", (InstamartService s, ClaimsPrincipalAccessor who, CancellationToken ct) => s.Disconnect(who.UserId, ct));
        group.MapGet("/addresses", (InstamartService s, ClaimsPrincipalAccessor who, CancellationToken ct) => s.Use(who.UserId, store => store.Addresses(), ct));
        group.MapPost("/search", (GrocerySearch body, InstamartService s, ClaimsPrincipalAccessor who, CancellationToken ct) =>
            s.Use(who.UserId, async store =>
            {
                if (!(await store.Addresses()).Any(a => a.Id == body.AddressId)) throw new AppException(400, "Choose a saved address.");
                return await store.Search(body.AddressId, body.Query, body.Offset);
            }, ct));
        group.MapGet("/cart", (InstamartService s, ClaimsPrincipalAccessor who, CancellationToken ct) => s.Use(who.UserId, store => store.Cart(), ct));
        group.MapPost("/cart", (BasketChange body, InstamartService s, ClaimsPrincipalAccessor who, CancellationToken ct) =>
            s.Use(who.UserId, store => store.Change(body), ct));
        group.MapPost("/demo/checkout", (DemoCheckout body, InstamartService s, ClaimsPrincipalAccessor who, CancellationToken ct) =>
            s.Use(who.UserId, store => store.DemoCheckout(body.Version), ct));
        group.MapGet("/orders", (InstamartService s, ClaimsPrincipalAccessor who, CancellationToken ct) => s.Use(who.UserId, store => store.Orders(), ct));
        group.MapGet("/orders/{id}/status", (string id, InstamartService s, ClaimsPrincipalAccessor who, CancellationToken ct) =>
            s.Delivery(who.UserId, id, ct));
    }
}

internal sealed partial class InstamartService(IMongoDatabase db, ISecretProtector protector, SwiggyClient swiggy, IMemoryCache cache)
{
    private const string Key = InstamartModule.Key;
    private const string Credential = "instamart-session";
    private sealed record Pending(string Code, string State, AppOAuthAttempt Attempt);

    // A single API process owns this profile. Serialize refresh, disconnect and read/merge/write per user.
    private readonly SemaphoreSlim[] locks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1)).ToArray();

    private async Task<T> Locked<T>(string user, Func<Task<T>> action, CancellationToken ct)
    {
        var gate = locks[(uint)user.GetHashCode() % locks.Length];
        await gate.WaitAsync(ct);
        try { return await action(); }
        finally { gate.Release(); }
    }

    internal async Task<object> Status(string user, CancellationToken ct)
    {
        var account = await LoadAccountAsync(db, user, Key, ct);
        return new { connected = account is not null, demo = account?.AccountId == "demo", demoAvailable = swiggy.AllowDemo };
    }

    private async Task RequireDisconnected(string user, CancellationToken ct)
    {
        if (await IsConnectedAsync(db, user, Key, ct)) throw new AppException(409, "Disconnect Instamart before switching accounts.");
    }

    private async Task<IResult> Connect(string user, SwiggyTokens? tokens, CancellationToken ct)
    {
        var session = new InstamartSession(NewState(), tokens);
        var c = await SaveAccountAsync(db, user, Key, session.Demo ? "demo" : "swiggy", session.Demo ? "Offline demo" : "Swiggy Instamart",
            true, session.Demo ? "" : "mcp:tools", null, ct);
        try { await Save(c.Id, session, ct); }
        catch
        {
            if (await LoadAccountAsync(db, user, Key, CancellationToken.None) is { } a) await RemoveAsync(db, a, CancellationToken.None);
            throw;
        }
        return Results.Ok(new { connected = true, demo = session.Demo, demoAvailable = swiggy.AllowDemo });
    }

    private Task Save(string id, InstamartSession session, CancellationToken ct) =>
        SaveSecretAsync(db, protector, id, Credential, JsonSerializer.Serialize(session), ct);

    private async Task<InstamartSession> Load(AppAccountDoc account, CancellationToken ct)
    {
        var raw = await LoadSecretAsync(db, protector, account.ConnectionId, Credential, ct) ?? throw SwiggyClient.Reconnect();
        var session = JsonSerializer.Deserialize<InstamartSession>(raw) ?? throw SwiggyClient.Reconnect();
        if (session.Demo != (account.AccountId == "demo")) throw SwiggyClient.Reconnect();
        return session;
    }

    internal Task<T> Use<T>(string user, Func<InstamartStore, Task<T>> operation, CancellationToken ct) => Locked(user, async () =>
    {
        var account = await LoadAccountAsync(db, user, Key, ct) ?? throw new AppException(409, "Connect Instamart in Apps first.", "not_connected");
        if (!swiggy.AllowDemo && account.AccountId == "demo") throw new AppException(409, "Disconnect the local demo before signing in to Swiggy.");
        var store = new InstamartStore(await Load(account, ct), swiggy, session => Save(account.ConnectionId, session, CancellationToken.None), ct);
        return await operation(store);
    }, ct);

    private async Task CancelAttempts(string user, CancellationToken ct)
    {
        cache.Remove((Key, user, "attempt"));
        await db.GetCollection<AppOAuthAttempt>("appOAuthAttempts").DeleteManyAsync(a => a.UserId == user && a.AppKey == Key, ct);
    }

    internal Task<DeliveryStatus> Delivery(string user, string id, CancellationToken ct) => Use(user, async store =>
    {
        var key = (Key, store.Session.Id, "delivery", id);
        if (cache.TryGetValue<DeliveryStatus>(key, out var existing) && existing is not null) return existing;
        var status = await store.Track(id);
        cache.Set(key, status, status.Finished ? TimeSpan.FromHours(1) : TimeSpan.FromSeconds(status.WaitSeconds));
        return status;
    }, ct);

    internal Task<IResult> StartDemo(string user, CancellationToken ct) => Locked(user, async () =>
    {
        if (!swiggy.AllowDemo) return Results.NotFound();
        await RequireDisconnected(user, ct);
        await CancelAttempts(user, ct);
        return await Connect(user, null, ct);
    }, ct);

    internal Task<IResult> Begin(string user, CancellationToken ct) => Locked(user, async () =>
    {
        await RequireDisconnected(user, ct);
        var id = await swiggy.RegisterAsync(ct);
        await CancelAttempts(user, ct);
        var verifier = NewState();
        var state = await StartAttemptAsync(db, Key, user, swiggy.Landing, true, id, protector.Protect(verifier), ct);
        cache.Set((Key, user, "attempt"), state, TimeSpan.FromMinutes(10));
        return Results.Ok(new AppAuthorizationResponse(swiggy.Authorize(id, verifier, state)));
    }, ct);

    // Only the signed-in user in the originating tab can finish linking. Never redirect with an OAuth code or tokens.
    internal async Task<IResult> Callback(string? state, string? code, string? error, CancellationToken ct)
    {
        var attempt = await TakeAttemptAsync(db, Key, state, ct);
        if (attempt is null) return Results.BadRequest("Invalid or expired Instamart sign-in.");
        if (error is not null || string.IsNullOrWhiteSpace(code)) return Results.Redirect(swiggy.Landing + "#cancelled");
        var ticket = NewState();
        cache.Set((Key, ticket), new Pending(code, state!, attempt), TimeSpan.FromSeconds(90));
        return Results.Redirect(swiggy.Landing + "#ticket=" + ticket);
    }

    internal Task<IResult> Finish(string user, FinishSwiggy request, CancellationToken ct) => Locked(user, async () =>
    {
        if (string.IsNullOrEmpty(request.Ticket) || !cache.TryGetValue<Pending>((Key, request.Ticket), out var pending) || pending is null ||
            pending.Attempt.UserId != user || pending.State != request.State || cache.Get<string>((Key, user, "attempt")) != request.State)
            throw new AppException(400, "Invalid or expired sign-in. Start again in the same tab.");
        cache.Remove((Key, request.Ticket));
        cache.Remove((Key, user, "attempt"));
        await RequireDisconnected(user, ct);
        var tokens = await swiggy.ExchangeAsync(pending.Attempt.Options, pending.Code, protector.Unprotect(pending.Attempt.ProtectedCodeVerifier!), ct);
        return await Connect(user, tokens, ct);
    }, ct);

    internal Task<IResult> Disconnect(string user, CancellationToken ct) => Locked(user, async () =>
    {
        await CancelAttempts(user, ct);
        var account = await LoadAccountAsync(db, user, Key, ct);
        var revoked = true;
        if (account is not null)
        {
            try
            {
                if ((await Load(account, ct)).Tokens is { } t) revoked = await swiggy.LogoutAsync(t, ct);
            }
            catch (Exception e) when (e is CryptographicException or JsonException or AppException or HttpRequestException or TaskCanceledException) { revoked = false; }
            finally { await RemoveAsync(db, account, CancellationToken.None); }
        }
        return Results.Ok(new { revoked });
    }, ct);
}
