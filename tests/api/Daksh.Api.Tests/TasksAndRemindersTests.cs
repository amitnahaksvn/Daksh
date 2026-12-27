using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Daksh.Api.Hubs;
using Daksh.Api.Modules;
using Daksh.TestSupport;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;

namespace Daksh.Api.Tests;

/// <summary>The Tasks and Reminders pages' API and the worker that delivers reminders, against the real MongoDB the other API tests use.</summary>
public class TasksAndRemindersTests(DakshApiFactory f) : IClassFixture<DakshApiFactory>
{
    private static int _n;
    private static string NewUser() => $"tasks-{Environment.TickCount64}-{Interlocked.Increment(ref _n)}";
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();
    private IMongoDatabase Db => f.Services.GetRequiredService<IMongoDatabase>();

    [Fact]
    public async Task Tasks_need_a_signed_in_user()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.CreateClient().GetAsync("/api/v1/tasks")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.CreateClient().GetAsync("/api/v1/reminders")).StatusCode);
    }

    [Fact]
    public async Task A_task_is_created_listed_open_first_and_completed_once_for_its_owner_only()
    {
        var c = f.ClientFor(NewUser());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/v1/tasks", new { title = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/v1/tasks", new { title = new string('x', 301) })).StatusCode);

        var first = await c.PostAsJsonAsync("/api/v1/tasks", new { title = "  Write report  " });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var a = await Json(first);
        Assert.Equal("Write report", a.GetProperty("title").GetString());
        Assert.False(a.GetProperty("completed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, a.GetProperty("dueAt").ValueKind);
        var due = DateTimeOffset.UtcNow.AddDays(2);
        var b = await Json(await c.PostAsJsonAsync("/api/v1/tasks", new { title = "Pay rent", dueAt = due }));
        Assert.Equal(due.ToUnixTimeSeconds(), b.GetProperty("dueAt").GetDateTimeOffset().ToUnixTimeSeconds());

        var done = await c.PostAsync($"/api/v1/tasks/{a.GetProperty("id").GetString()}/complete", null);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.True((await Json(done)).GetProperty("completed").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync($"/api/v1/tasks/{a.GetProperty("id").GetString()}/complete", null)).StatusCode); // completing twice is harmless

        var list = (await Json(await c.GetAsync("/api/v1/tasks"))).EnumerateArray().Select(x => x.GetProperty("title").GetString()).ToList();
        Assert.Equal(["Pay rent", "Write report"], list); // open before finished

        Assert.Equal(HttpStatusCode.NotFound, (await f.ClientFor(NewUser()).PostAsync($"/api/v1/tasks/{b.GetProperty("id").GetString()}/complete", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync($"/api/v1/tasks/{Guid.NewGuid()}/complete", null)).StatusCode);
        Assert.Empty((await Json(await f.ClientFor(NewUser()).GetAsync("/api/v1/tasks"))).EnumerateArray()); // nobody sees someone else's tasks
    }

    [Fact]
    public async Task Open_tasks_are_ordered_by_due_date_with_undated_ones_last()
    {
        var c = f.ClientFor(NewUser());
        await c.PostAsJsonAsync("/api/v1/tasks", new { title = "Later", dueAt = DateTimeOffset.UtcNow.AddDays(5) });
        await c.PostAsJsonAsync("/api/v1/tasks", new { title = "No date" });
        await c.PostAsJsonAsync("/api/v1/tasks", new { title = "Soon", dueAt = DateTimeOffset.UtcNow.AddDays(1) });
        var titles = (await Json(await c.GetAsync("/api/v1/tasks"))).EnumerateArray().Select(x => x.GetProperty("title").GetString()).ToList();
        Assert.Equal(["Soon", "Later", "No date"], titles);
    }

    [Fact]
    public async Task A_reminder_in_the_past_or_without_text_is_refused_and_a_good_one_is_listed_soonest_first()
    {
        var c = f.ClientFor(NewUser());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/v1/reminders", new { text = "x", remindAt = DateTimeOffset.UtcNow.AddDays(-1) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/v1/reminders", new { text = "", remindAt = DateTimeOffset.UtcNow.AddHours(1) })).StatusCode);
        var later = await c.PostAsJsonAsync("/api/v1/reminders", new { text = " Call mum ", remindAt = DateTimeOffset.UtcNow.AddHours(5) });
        Assert.Equal(HttpStatusCode.Created, later.StatusCode);
        Assert.Equal("Call mum", (await Json(later)).GetProperty("text").GetString());
        await c.PostAsJsonAsync("/api/v1/reminders", new { text = "Stand up", remindAt = DateTimeOffset.UtcNow.AddHours(1) });
        var texts = (await Json(await c.GetAsync("/api/v1/reminders"))).EnumerateArray().Select(x => x.GetProperty("text").GetString()).ToList();
        Assert.Equal(["Stand up", "Call mum"], texts);
        Assert.Empty((await Json(await f.ClientFor(NewUser()).GetAsync("/api/v1/reminders"))).EnumerateArray());
    }

    private ReminderDeliveryWorker Worker() => new(Db, f.Services.GetRequiredService<IHubContext<IntegrationsHub>>(), NullLogger<ReminderDeliveryWorker>.Instance);

    private ReminderDoc Seed(string user, DateTime at, bool delivered = false)
    {
        var r = new ReminderDoc { Id = Guid.NewGuid().ToString("D"), UserId = user, Text = "Due", RemindAtUtc = at, Delivered = delivered, CreatedAtUtc = DateTime.UtcNow };
        Db.GetCollection<ReminderDoc>("reminders").InsertOne(r);
        return r;
    }

    private async Task<ReminderDoc> Reload(string id) => await Db.GetCollection<ReminderDoc>("reminders").Find(x => x.Id == id).FirstAsync();

    [Fact]
    public async Task The_worker_delivers_due_reminders_once_and_leaves_future_and_delivered_ones()
    {
        await Db.GetCollection<ReminderDoc>("reminders").DeleteManyAsync(_ => true);
        var user = NewUser();
        var due = Seed(user, DateTime.UtcNow.AddMinutes(-2));
        var later = Seed(user, DateTime.UtcNow.AddHours(3));
        var already = Seed(user, DateTime.UtcNow.AddMinutes(-9), delivered: true);
        await Task.WhenAll(Worker().DeliverDueAsync(CancellationToken.None), Worker().DeliverDueAsync(CancellationToken.None));
        var d = await Reload(due.Id);
        Assert.True(d.Delivered); Assert.NotNull(d.DeliveredAtUtc);
        Assert.False((await Reload(later.Id)).Delivered);
        Assert.Null((await Reload(already.Id)).DeliveredAtUtc);
        var left = (await Json(await f.ClientFor(user).GetAsync("/api/v1/reminders"))).EnumerateArray().ToList();
        Assert.Single(left); // only the future one is still to come
    }

    [Fact]
    public async Task The_worker_loop_runs_a_pass_at_start_and_stops_cleanly()
    {
        await Db.GetCollection<ReminderDoc>("reminders").DeleteManyAsync(_ => true);
        var r = Seed(NewUser(), DateTime.UtcNow.AddMinutes(-1));
        var worker = Worker();
        await worker.StartAsync(CancellationToken.None);
        for (var i = 0; i < 100 && !(await Reload(r.Id)).Delivered; i++) await Task.Delay(100);
        await worker.StopAsync(CancellationToken.None);
        Assert.True((await Reload(r.Id)).Delivered);
    }

    [Fact]
    public async Task A_pass_that_cannot_reach_the_database_is_logged_and_the_loop_keeps_running()
    {
        var dead = new MongoClient("mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=300&connectTimeoutMS=300").GetDatabase("none");
        var warned = new TaskCompletionSource();
        var log = new WarnLogger(warned);
        var worker = new ReminderDeliveryWorker(dead, f.Services.GetRequiredService<IHubContext<IntegrationsHub>>(), log);
        await worker.StartAsync(CancellationToken.None);
        await Task.WhenAny(warned.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        await worker.StopAsync(CancellationToken.None);
        Assert.True(warned.Task.IsCompleted);
    }

    private sealed class WarnLogger(TaskCompletionSource warned) : Microsoft.Extensions.Logging.ILogger<ReminderDeliveryWorker>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        { if (logLevel == Microsoft.Extensions.Logging.LogLevel.Warning) warned.TrySetResult(); }
    }
}
