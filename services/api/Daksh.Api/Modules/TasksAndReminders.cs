using Daksh.Api.Auth;
using Daksh.Api.Infrastructure;
using Daksh.Api.Hubs;
using FluentValidation;
using Microsoft.AspNetCore.SignalR;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Daksh.Api.Modules;

public sealed record CreateTaskRequest(string? Title, DateTimeOffset? DueAt);
public sealed record TaskDto(Guid Id, string Title, DateTimeOffset? DueAt, bool Completed);
public sealed record CreateReminderRequest(string? Text, DateTimeOffset RemindAt);
public sealed record ReminderDto(Guid Id, string Text, DateTimeOffset RemindAt);

public sealed class CreateTaskValidator : AbstractValidator<CreateTaskRequest>
{
    public CreateTaskValidator() => RuleFor(x => x.Title).NotEmpty().MaximumLength(300);
}

public sealed class CreateReminderValidator : AbstractValidator<CreateReminderRequest>
{
    public CreateReminderValidator()
    {
        RuleFor(x => x.Text).NotEmpty().MaximumLength(500);
        RuleFor(x => x.RemindAt).GreaterThan(DateTimeOffset.UtcNow.AddSeconds(-5))
            .WithMessage("RemindAt must not be in the past.");
    }
}

[BsonIgnoreExtraElements]
public sealed class TaskDoc
{
    [BsonId] public required string Id { get; set; }
    public required string UserId { get; set; }
    public required string Title { get; set; }
    public DateTime? DueAtUtc { get; set; }
    public bool Completed { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

[BsonIgnoreExtraElements]
public sealed class ReminderDoc
{
    [BsonId] public required string Id { get; set; }
    public required string UserId { get; set; }
    public required string Text { get; set; }
    public DateTime RemindAtUtc { get; set; }
    public bool Delivered { get; set; }
    public DateTime? DeliveredAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public static class TasksModule
{
    internal const string TasksCollection = "tasks";
    internal const string RemindersCollection = "reminders";

    private static TaskDto ToDto(TaskDoc t) => new(Guid.Parse(t.Id), t.Title, t.DueAtUtc is { } d ? new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc)) : null, t.Completed);
    private static ReminderDto ToDto(ReminderDoc r) => new(Guid.Parse(r.Id), r.Text, new DateTimeOffset(DateTime.SpecifyKind(r.RemindAtUtc, DateTimeKind.Utc)));

    public static void MapTasksAndReminders(this IEndpointRouteBuilder app)
    {
        var t = app.MapGroup("/api/v1/tasks").RequireAuthorization(AuthSetup.UserScheme).WithTags("Tasks");

        // Open tasks first (soonest due, then newest), then the finished ones.
        t.MapGet("/", async (HttpContext http, IMongoDatabase db, CancellationToken ct) =>
        {
            var userId = http.User.UserId();
            var all = await db.GetCollection<TaskDoc>(TasksCollection).Find(x => x.UserId == userId).SortByDescending(x => x.CreatedAtUtc).Limit(500).ToListAsync(ct);
            return Results.Ok(all.OrderBy(x => x.Completed).ThenBy(x => x.DueAtUtc ?? DateTime.MaxValue).ThenByDescending(x => x.CreatedAtUtc).Select(ToDto));
        });

        t.MapPost("/", async (CreateTaskRequest req, HttpContext http, IMongoDatabase db, CancellationToken ct) =>
        {
            var doc = new TaskDoc { Id = Guid.NewGuid().ToString("D"), UserId = http.User.UserId(), Title = req.Title!.Trim(), DueAtUtc = req.DueAt?.UtcDateTime, CreatedAtUtc = DateTime.UtcNow };
            await db.GetCollection<TaskDoc>(TasksCollection).InsertOneAsync(doc, cancellationToken: ct);
            return Results.Created($"/api/v1/tasks/{doc.Id}", ToDto(doc));
        }).Validate<CreateTaskRequest>();

        t.MapPost("/{id:guid}/complete", async (Guid id, HttpContext http, IMongoDatabase db, CancellationToken ct) =>
        {
            var userId = http.User.UserId(); var key = id.ToString("D");
            var doc = await db.GetCollection<TaskDoc>(TasksCollection).FindOneAndUpdateAsync(
                x => x.Id == key && x.UserId == userId,
                Builders<TaskDoc>.Update.Set(x => x.Completed, true).Set(x => x.CompletedAtUtc, DateTime.UtcNow),
                new FindOneAndUpdateOptions<TaskDoc> { ReturnDocument = ReturnDocument.After }, ct);
            return doc is null ? Results.NotFound() : Results.Ok(ToDto(doc));
        });

        var r = app.MapGroup("/api/v1/reminders").RequireAuthorization(AuthSetup.UserScheme).WithTags("Reminders");

        // What is still to come, soonest first.
        r.MapGet("/", async (HttpContext http, IMongoDatabase db, CancellationToken ct) =>
        {
            var userId = http.User.UserId();
            var list = await db.GetCollection<ReminderDoc>(RemindersCollection).Find(x => x.UserId == userId && !x.Delivered).SortBy(x => x.RemindAtUtc).Limit(500).ToListAsync(ct);
            return Results.Ok(list.Select(ToDto));
        });

        // The ReminderDeliveryWorker tells the person (over the live connection) when RemindAt arrives.
        r.MapPost("/", async (CreateReminderRequest req, HttpContext http, IMongoDatabase db, CancellationToken ct) =>
        {
            var doc = new ReminderDoc { Id = Guid.NewGuid().ToString("D"), UserId = http.User.UserId(), Text = req.Text!.Trim(), RemindAtUtc = req.RemindAt.UtcDateTime, CreatedAtUtc = DateTime.UtcNow };
            await db.GetCollection<ReminderDoc>(RemindersCollection).InsertOneAsync(doc, cancellationToken: ct);
            return Results.Created($"/api/v1/reminders/{doc.Id}", ToDto(doc));
        }).Validate<CreateReminderRequest>();
    }
}

/// <summary>Delivers reminders that have come due. Each is claimed (marked delivered) before it is sent, so two API instances never send it twice.</summary>
public sealed class ReminderDeliveryWorker(IMongoDatabase db, IHubContext<IntegrationsHub> hub, ILogger<ReminderDeliveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await DeliverDueAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Reminder delivery pass failed"); }
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ConfigureAwait(false);
        }
    }

    public async Task DeliverDueAsync(CancellationToken ct)
    {
        var col = db.GetCollection<ReminderDoc>(TasksModule.RemindersCollection);
        for (var n = 0; n < 100; n++)
        {
            var now = DateTime.UtcNow;
            var claimed = await col.FindOneAndUpdateAsync(x => !x.Delivered && x.RemindAtUtc <= now, Builders<ReminderDoc>.Update.Set(x => x.Delivered, true).Set(x => x.DeliveredAtUtc, now),
                new FindOneAndUpdateOptions<ReminderDoc> { Sort = Builders<ReminderDoc>.Sort.Ascending(x => x.RemindAtUtc), ReturnDocument = ReturnDocument.After }, ct);
            if (claimed is null) return;
            await IntegrationEvents.PublishAsync(hub, claimed.UserId, IntegrationEvents.TaskReminderDue, new { id = claimed.Id, text = claimed.Text, dueAt = new DateTimeOffset(DateTime.SpecifyKind(claimed.RemindAtUtc, DateTimeKind.Utc)) }, ct);
        }
    }
}
