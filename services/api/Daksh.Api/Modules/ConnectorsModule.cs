using Daksh.Api.Auth;
using Daksh.Platform.Security;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Daksh.Api.Modules;

// The Connectors page: every connector (app) with its details, and automations, which run one of a connector's actions on a schedule.

[BsonIgnoreExtraElements]
public sealed class ConnectorAutomation
{
    [BsonId] public required string Id { get; set; }
    public required string UserId { get; set; }
    public required string AppKey { get; set; }
    public required string ActionId { get; set; }
    public string Name { get; set; } = "";
    public Dictionary<string, string> Inputs { get; set; } = [];
    /// <summary>hourly, daily or weekly.</summary>
    public string Frequency { get; set; } = "daily";
    public int Hour { get; set; }
    public int Minute { get; set; }
    /// <summary>0 = Sunday.</summary>
    public int Weekday { get; set; }
    /// <summary>Minutes east of UTC, so 330 for India.</summary>
    public int TzOffsetMinutes { get; set; }
    public bool Enabled { get; set; } = true;
    public DateTime NextRunUtc { get; set; }
    public DateTime? LastRunUtc { get; set; }
    /// <summary>ok or failed.</summary>
    public string? LastStatus { get; set; }
    public string? LastMessage { get; set; }
    public int Failures { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public static class ConnectorSchedule
{
    public static readonly string[] Frequencies = ["hourly", "daily", "weekly"];

    /// <summary>The first run strictly after <paramref name="afterUtc"/>, for a time of day in the person's own time zone.</summary>
    public static DateTime Next(string frequency, int hour, int minute, int weekday, int tzOffsetMinutes, DateTime afterUtc)
    {
        var local = afterUtc.AddMinutes(tzOffsetMinutes);
        DateTime candidate;
        if (frequency == "hourly")
        {
            candidate = new DateTime(local.Year, local.Month, local.Day, local.Hour, minute, 0, DateTimeKind.Unspecified);
            if (candidate <= local) candidate = candidate.AddHours(1);
        }
        else
        {
            candidate = new DateTime(local.Year, local.Month, local.Day, hour, minute, 0, DateTimeKind.Unspecified);
            if (candidate <= local) candidate = candidate.AddDays(1);
            if (frequency == "weekly") while ((int)candidate.DayOfWeek != weekday) candidate = candidate.AddDays(1);
        }
        return DateTime.SpecifyKind(candidate.AddMinutes(-tzOffsetMinutes), DateTimeKind.Utc);
    }
}

public static class ConnectorsModule
{
    public const int MaxPerUser = 20;
    private const int PauseAfterFailures = 5;

    public sealed record ConnectorDto(string Key, string Name, string Icon, string Color, string Account, string Auth, bool HasWrite, bool Connected, string? AccountName, bool Write, DateTime? UpdatedAtUtc,
        int Views, ActionDto[] Actions, int Automations);
    public sealed record ActionDto(string Id, string Label, string? Hint, InputSpec[] Inputs);
    public sealed record AutomationDto(string Id, string AppKey, string AppName, string ActionId, string ActionLabel, string Name, Dictionary<string, string> Inputs, string Frequency, int Hour, int Minute, int Weekday,
        bool Enabled, DateTime NextRunUtc, DateTime? LastRunUtc, string? LastStatus, string? LastMessage);
    public sealed record AutomationRequest(string AppKey, string ActionId, string? Name, string Frequency, int Hour, int Minute, int Weekday, int TzOffsetMinutes, Dictionary<string, string>? Inputs);

    private static AutomationDto ToDto(ConnectorAutomation a)
    {
        var app = ProviderApps.All.FirstOrDefault(x => x.Key == a.AppKey);
        return new(a.Id, a.AppKey, app?.Name ?? a.AppKey, a.ActionId, app?.Actions.FirstOrDefault(x => x.Id == a.ActionId)?.Label ?? a.ActionId, a.Name, a.Inputs, a.Frequency, a.Hour, a.Minute, a.Weekday,
            a.Enabled, a.NextRunUtc, a.LastRunUtc, a.LastStatus, a.LastMessage);
    }

    /// <summary>Runs one automation now and records how it went. Never throws for an app problem: that becomes a failed run.</summary>
    public static async Task<(bool Ok, string Message)> RunAsync(ConnectorAutomation a, IMongoDatabase db, ISecretProtector protector, IConfiguration config, IHttpClientFactory clients, CancellationToken ct)
    {
        bool ok; string message;
        try
        {
            var app = ProviderApps.All.FirstOrDefault(x => x.Key == a.AppKey) ?? throw new AppException(404, "That connector no longer exists.");
            var spec = app.Actions.FirstOrDefault(x => x.Id == a.ActionId) ?? throw new AppException(404, "That action no longer exists.");
            var inputs = ProviderEngine.NormalizeActionInputs(spec, a.Inputs) ?? throw new AppException(400, ProviderEngine.LastInputError(spec, a.Inputs));
            var ctx = await ProviderEngine.RequireAsync(app, a.UserId, true, db, protector, config, clients, ct);
            message = (await spec.Run(ctx, inputs).WaitAsync(TimeSpan.FromSeconds(60), ct)).Message; ok = true;
        }
        catch (AppException ex) { ok = false; message = ex.Message; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException or System.Security.Cryptography.CryptographicException) { ok = false; message = "The connector could not be reached or its saved sign-in could not be read."; }

        var failures = ok ? 0 : a.Failures + 1;
        var update = Builders<ConnectorAutomation>.Update.Set(x => x.LastRunUtc, DateTime.UtcNow).Set(x => x.LastStatus, ok ? "ok" : "failed").Set(x => x.LastMessage, message.Length > 300 ? message[..300] : message).Set(x => x.Failures, failures);
        if (failures >= PauseAfterFailures) update = update.Set(x => x.Enabled, false);
        await db.GetCollection<ConnectorAutomation>("connectorAutomations").UpdateOneAsync(x => x.Id == a.Id, update, cancellationToken: CancellationToken.None);
        return (ok, message);
    }

    public static void MapConnectors(this IEndpointRouteBuilder routes)
    {
        var g = routes.MapGroup("/api/connectors").RequireAuthorization(AuthSetup.UserScheme).WithTags("Connectors");

        g.MapGet("", async (IMongoDatabase db, ClaimsPrincipalAccessor who, CancellationToken ct) =>
        {
            var userId = who.UserId;
            var accounts = await db.GetCollection<AppAccountDoc>("appAccounts").Find(a => a.UserId == userId).SortByDescending(a => a.UpdatedAtUtc).ToListAsync(ct);
            var live = (await db.GetCollection<IntegrationConnection>("integrationConnections").Find(c => c.UserId == userId && c.Status == ConnectionStatus.Connected).Project(c => c.Id).ToListAsync(ct)).ToHashSet();
            var byApp = accounts.Where(a => live.Contains(a.ConnectionId)).GroupBy(a => a.AppKey).ToDictionary(x => x.Key, x => x.First());
            var counts = (await db.GetCollection<ConnectorAutomation>("connectorAutomations").Find(a => a.UserId == userId).Project(a => a.AppKey).ToListAsync(ct)).GroupBy(k => k).ToDictionary(x => x.Key, x => x.Count());
            return Results.Ok(ProviderApps.All.Select(app =>
            {
                byApp.TryGetValue(app.Key, out var acc);
                return new ConnectorDto(app.Key, app.Name, app.Icon, app.Color, app.Account, app.Auth.ToString().ToLowerInvariant(), app.HasWrite, acc is not null, acc?.AccountName, acc?.Write ?? false, acc?.UpdatedAtUtc,
                    app.Views.Count(v => !v.Hidden), app.Actions.Select(x => new ActionDto(x.Id, x.Label, x.Hint, x.Inputs)).ToArray(), counts.GetValueOrDefault(app.Key));
            }).OrderByDescending(c => c.Connected).ThenBy(c => c.Name));
        });

        g.MapGet("/automations", async (IMongoDatabase db, ClaimsPrincipalAccessor who, CancellationToken ct) =>
            Results.Ok((await db.GetCollection<ConnectorAutomation>("connectorAutomations").Find(a => a.UserId == who.UserId).SortBy(a => a.NextRunUtc).ToListAsync(ct)).Select(ToDto)));

        g.MapPost("/automations", async (AutomationRequest body, IMongoDatabase db, ClaimsPrincipalAccessor who, CancellationToken ct) =>
        {
            var userId = who.UserId;
            var app = ProviderApps.All.FirstOrDefault(a => a.Key == body.AppKey);
            var spec = app?.Actions.FirstOrDefault(x => x.Id == body.ActionId);
            if (app is null || spec is null) return Results.Problem(statusCode: 400, title: "Choose a connector and an action.");
            if (!ConnectorSchedule.Frequencies.Contains(body.Frequency)) return Results.Problem(statusCode: 400, title: "Choose hourly, daily or weekly.");
            if (body.Hour is < 0 or > 23 || body.Minute is < 0 or > 59 || body.Weekday is < 0 or > 6 || Math.Abs(body.TzOffsetMinutes) > 14 * 60) return Results.Problem(statusCode: 400, title: "That time is not valid.");
            var account = await AppConnections.LoadAccountAsync(db, userId, app.Key, ct);
            if (account is null) return Results.Problem(statusCode: 409, title: $"Connect {app.Name} first.");
            if (!account.Write) return Results.Problem(statusCode: 403, title: $"Automations change things in {app.Name}, so turn on full access for it first.");
            var inputs = ProviderEngine.NormalizeActionInputs(spec, body.Inputs);
            if (inputs is null) return Results.Problem(statusCode: 400, title: ProviderEngine.LastInputError(spec, body.Inputs));
            var col = db.GetCollection<ConnectorAutomation>("connectorAutomations");
            if (await col.CountDocumentsAsync(a => a.UserId == userId, cancellationToken: ct) >= MaxPerUser) return Results.Problem(statusCode: 400, title: $"You can have up to {MaxPerUser} automations.");
            var name = (body.Name ?? "").Trim();
            var a = new ConnectorAutomation
            {
                Id = Guid.NewGuid().ToString("N"), UserId = userId, AppKey = app.Key, ActionId = spec.Id, Name = name.Length > 0 ? name[..Math.Min(name.Length, 80)] : $"{app.Name}: {spec.Label}", Inputs = inputs,
                Frequency = body.Frequency, Hour = body.Hour, Minute = body.Minute, Weekday = body.Weekday, TzOffsetMinutes = body.TzOffsetMinutes, CreatedAtUtc = DateTime.UtcNow,
                NextRunUtc = ConnectorSchedule.Next(body.Frequency, body.Hour, body.Minute, body.Weekday, body.TzOffsetMinutes, DateTime.UtcNow),
            };
            await col.InsertOneAsync(a, cancellationToken: ct);
            return Results.Ok(ToDto(a));
        });

        g.MapPost("/automations/{id}/enabled", async (string id, bool on, IMongoDatabase db, ClaimsPrincipalAccessor who, CancellationToken ct) =>
        {
            var col = db.GetCollection<ConnectorAutomation>("connectorAutomations");
            var a = await col.Find(x => x.Id == id && x.UserId == who.UserId).FirstOrDefaultAsync(ct);
            if (a is null) return Results.NotFound();
            await col.UpdateOneAsync(x => x.Id == id, Builders<ConnectorAutomation>.Update.Set(x => x.Enabled, on).Set(x => x.Failures, 0)
                .Set(x => x.NextRunUtc, ConnectorSchedule.Next(a.Frequency, a.Hour, a.Minute, a.Weekday, a.TzOffsetMinutes, DateTime.UtcNow)), cancellationToken: ct);
            return Results.NoContent();
        });

        g.MapDelete("/automations/{id}", async (string id, IMongoDatabase db, ClaimsPrincipalAccessor who, CancellationToken ct) =>
        {
            var r = await db.GetCollection<ConnectorAutomation>("connectorAutomations").DeleteOneAsync(x => x.Id == id && x.UserId == who.UserId, ct);
            return r.DeletedCount == 0 ? Results.NotFound() : Results.NoContent();
        });

        g.MapPost("/automations/{id}/run", async (string id, IMongoDatabase db, ClaimsPrincipalAccessor who, ISecretProtector p, IConfiguration c, IHttpClientFactory h, CancellationToken ct) =>
        {
            var a = await db.GetCollection<ConnectorAutomation>("connectorAutomations").Find(x => x.Id == id && x.UserId == who.UserId).FirstOrDefaultAsync(ct);
            if (a is null) return Results.NotFound();
            var (ok, message) = await RunAsync(a, db, p, c, h, ct);
            return Results.Ok(new { ok, message });
        });
    }
}

/// <summary>Runs due automations. Each one is claimed (its next run moved on) before it runs, so two API instances never run the same one twice.</summary>
public sealed class ConnectorAutomationWorker(IMongoDatabase db, ISecretProtector protector, IConfiguration config, IHttpClientFactory clients, ILogger<ConnectorAutomationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunDueAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Connector automation pass failed"); }
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task RunDueAsync(CancellationToken ct)
    {
        var col = db.GetCollection<ConnectorAutomation>("connectorAutomations");
        for (var n = 0; n < 25; n++)
        {
            var now = DateTime.UtcNow;
            var due = await col.Find(a => a.Enabled && a.NextRunUtc <= now).SortBy(a => a.NextRunUtc).FirstOrDefaultAsync(ct);
            if (due is null) return;
            var next = ConnectorSchedule.Next(due.Frequency, due.Hour, due.Minute, due.Weekday, due.TzOffsetMinutes, now);
            var claimed = await col.FindOneAndUpdateAsync(a => a.Id == due.Id && a.NextRunUtc == due.NextRunUtc, Builders<ConnectorAutomation>.Update.Set(a => a.NextRunUtc, next), cancellationToken: ct);
            if (claimed is null) continue; // another instance took it
            await ConnectorsModule.RunAsync(claimed, db, protector, config, clients, ct);
        }
    }
}
