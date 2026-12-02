using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Daksh.Api.Auth;
using Daksh.Api.Modules;
using Daksh.Platform.Security;
using Daksh.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;

namespace Daksh.Api.Tests;

/// <summary>
/// The Connectors page's API and the background worker, against the real MongoDB the other API tests use. Provider traffic (Readwise) goes to a fake, so nothing leaves the process.
/// </summary>
public class ConnectorsApiTests : IClassFixture<DakshApiFactory>
{
    private sealed class FakeProvider : HttpMessageHandler, IHttpClientFactory
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ => new(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        public List<string> Seen { get; } = [];
        public HttpClient CreateClient(string name) => new(this, false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Seen) Seen.Add($"{request.Method} {request.RequestUri}");
            return Task.FromResult(Respond(request));
        }
    }

    private readonly DakshApiFactory _root;
    private readonly FakeProvider _provider = new();
    private readonly WebApplicationFactory<Program> _f;
    private static int _n;

    public ConnectorsApiTests(DakshApiFactory root)
    {
        _root = root;
        _f = root.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<IHttpClientFactory>(_provider)));
    }

    private static string NewUser() => $"conn-{Environment.TickCount64}-{Interlocked.Increment(ref _n)}";
    private HttpClient As(string user)
    {
        var c = _f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _f.Services.GetRequiredService<UserTokenService>().CreateAccessToken(user, $"{user}@test.local").Token);
        return c;
    }
    private IMongoDatabase Db => _f.Services.GetRequiredService<IMongoDatabase>();
    private IMongoCollection<ConnectorAutomation> Autos => Db.GetCollection<ConnectorAutomation>("connectorAutomations");

    /// <summary>Connects Readwise for the user (the credentials-based provider app), with or without full access.</summary>
    private async Task Connect(string user, bool write = true, string app = "readwise")
    {
        var c = await AppConnections.SaveAccountAsync(Db, user, app, "acct", "Test Reader", write, "", null, CancellationToken.None);
        await AppConnections.SaveSecretAsync(Db, _f.Services.GetRequiredService<ISecretProtector>(), c.Id, "provider-credentials", JsonSerializer.Serialize(new Dictionary<string, string> { ["token"] = "T" }), CancellationToken.None);
    }

    private static object Body(string? name = null, string frequency = "daily", int hour = 9, int minute = 0, int weekday = 1, int tz = 330, string appKey = "readwise", string actionId = "save", Dictionary<string, string>? inputs = null) =>
        new { appKey, actionId, name, frequency, hour, minute, weekday, tzOffsetMinutes = tz, inputs = inputs ?? new Dictionary<string, string> { ["url"] = "https://example.com/a", ["tags"] = "work" } };

    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private async Task<string> Create(HttpClient c, object? body = null) => (await Json(await c.PostAsJsonAsync("/api/connectors/automations", body ?? Body()))).GetProperty("id").GetString()!;

    private ConnectorAutomation Seed(string user, Action<ConnectorAutomation>? tweak = null)
    {
        var a = new ConnectorAutomation { Id = Guid.NewGuid().ToString("N"), UserId = user, AppKey = "readwise", ActionId = "save", Name = "Seeded", Inputs = new() { ["url"] = "https://example.com/s", ["tags"] = "" }, NextRunUtc = DateTime.UtcNow.AddMinutes(-5), CreatedAtUtc = DateTime.UtcNow };
        tweak?.Invoke(a);
        Autos.InsertOne(a);
        return a;
    }

    private async Task<ConnectorAutomation> Reload(string id) => await Autos.Find(x => x.Id == id).FirstAsync();

    // ---- the connectors list ---------------------------------------------------------------------

    [Fact]
    public async Task The_page_needs_a_signed_in_user()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.CreateClient().GetAsync("/api/connectors")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.CreateClient().GetAsync("/api/connectors/automations")).StatusCode);
    }

    [Fact]
    public async Task Connectors_lists_every_app_with_connected_ones_first_and_counts_automations()
    {
        var user = NewUser(); var c = As(user);
        await Connect(user);
        await Create(c);
        var list = (await Json(await c.GetAsync("/api/connectors"))).EnumerateArray().ToList();
        Assert.Equal(ProviderApps.All.Count, list.Count);
        var first = list[0];
        Assert.Equal("readwise", first.GetProperty("key").GetString());
        Assert.True(first.GetProperty("connected").GetBoolean());
        Assert.True(first.GetProperty("write").GetBoolean());
        Assert.Equal("Test Reader", first.GetProperty("accountName").GetString());
        Assert.Equal(1, first.GetProperty("automations").GetInt32());
        Assert.Contains(first.GetProperty("actions").EnumerateArray(), a => a.GetProperty("id").GetString() == "save");
        Assert.True(first.GetProperty("views").GetInt32() > 0);
        Assert.All(list.Skip(1), x => Assert.False(x.GetProperty("connected").GetBoolean()));
        Assert.Equal(list.Skip(1).Select(x => x.GetProperty("name").GetString()).Order(StringComparer.Ordinal).ToList(), list.Skip(1).Select(x => x.GetProperty("name").GetString()).ToList());
    }

    [Fact]
    public async Task A_disconnected_app_is_not_listed_as_connected_and_other_people_do_not_see_it()
    {
        var user = NewUser(); await Connect(user);
        var mine = await Json(await As(user).GetAsync("/api/connectors"));
        Assert.True(mine.EnumerateArray().First(x => x.GetProperty("key").GetString() == "readwise").GetProperty("connected").GetBoolean());
        var theirs = await Json(await As(NewUser()).GetAsync("/api/connectors"));
        Assert.All(theirs.EnumerateArray(), x => Assert.False(x.GetProperty("connected").GetBoolean()));
        await Db.GetCollection<IntegrationConnection>("integrationConnections").UpdateManyAsync(x => x.UserId == user, Builders<IntegrationConnection>.Update.Set(x => x.Status, ConnectionStatus.NotConnected));
        var after = await Json(await As(user).GetAsync("/api/connectors"));
        Assert.False(after.EnumerateArray().First(x => x.GetProperty("key").GetString() == "readwise").GetProperty("connected").GetBoolean());
    }

    // ---- creating --------------------------------------------------------------------------------

    [Fact]
    public async Task Creating_an_automation_saves_it_with_a_future_first_run_and_a_default_name()
    {
        var user = NewUser(); var c = As(user); await Connect(user);
        var res = await c.PostAsJsonAsync("/api/connectors/automations", Body());
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var dto = await Json(res);
        Assert.Equal("Readwise: Save an article to Reader", dto.GetProperty("name").GetString());
        Assert.Equal("Readwise", dto.GetProperty("appName").GetString());
        Assert.Equal("Save an article to Reader", dto.GetProperty("actionLabel").GetString());
        Assert.True(dto.GetProperty("enabled").GetBoolean());
        Assert.True(dto.GetProperty("nextRunUtc").GetDateTime() > DateTime.UtcNow);
        var list = (await Json(await c.GetAsync("/api/connectors/automations"))).EnumerateArray().ToList();
        Assert.Single(list);
        Assert.Equal("https://example.com/a", list[0].GetProperty("inputs").GetProperty("url").GetString());
    }

    [Fact]
    public async Task A_custom_name_is_trimmed_and_cut_to_eighty_characters()
    {
        var user = NewUser(); var c = As(user); await Connect(user);
        Assert.Equal("Morning read", (await Json(await c.PostAsJsonAsync("/api/connectors/automations", Body(name: "  Morning read  ")))).GetProperty("name").GetString());
        Assert.Equal(80, (await Json(await c.PostAsJsonAsync("/api/connectors/automations", Body(name: new string('x', 200))))).GetProperty("name").GetString()!.Length);
    }

    [Fact]
    public async Task Each_kind_of_bad_request_is_refused_with_its_own_message()
    {
        var user = NewUser(); var c = As(user); await Connect(user);
        async Task<(HttpStatusCode, string)> Post(object body) { var r = await c.PostAsJsonAsync("/api/connectors/automations", body); return (r.StatusCode, await r.Content.ReadAsStringAsync()); }

        var (s1, b1) = await Post(Body(appKey: "nope")); Assert.Equal(HttpStatusCode.BadRequest, s1); Assert.Contains("Choose a connector", b1);
        var (s2, _) = await Post(Body(actionId: "nope")); Assert.Equal(HttpStatusCode.BadRequest, s2);
        var (s3, b3) = await Post(Body(frequency: "monthly")); Assert.Equal(HttpStatusCode.BadRequest, s3); Assert.Contains("hourly, daily or weekly", b3);
        foreach (var bad in new[] { Body(hour: 24), Body(hour: -1), Body(minute: 60), Body(weekday: 7), Body(tz: 900), Body(tz: -900) })
        { var (s, b) = await Post(bad); Assert.Equal(HttpStatusCode.BadRequest, s); Assert.Contains("not valid", b); }
        var (s4, b4) = await Post(Body(inputs: new() { ["tags"] = "x" })); Assert.Equal(HttpStatusCode.BadRequest, s4); Assert.Contains("Enter address", b4);
        Assert.Empty(await Autos.Find(a => a.UserId == user).ToListAsync());
    }

    [Fact]
    public async Task An_unconnected_app_is_refused_and_a_read_only_connection_is_refused_with_a_hint()
    {
        var user = NewUser(); var c = As(user);
        var none = await c.PostAsJsonAsync("/api/connectors/automations", Body());
        Assert.Equal(HttpStatusCode.Conflict, none.StatusCode);
        Assert.Contains("Connect Readwise first", await none.Content.ReadAsStringAsync());
        await Connect(user, write: false);
        var ro = await c.PostAsJsonAsync("/api/connectors/automations", Body());
        Assert.Equal(HttpStatusCode.Forbidden, ro.StatusCode);
        Assert.Contains("full access", await ro.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_person_can_have_at_most_twenty_automations()
    {
        var user = NewUser(); var c = As(user); await Connect(user);
        for (var i = 0; i < ConnectorsModule.MaxPerUser; i++) Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/connectors/automations", Body())).StatusCode);
        var over = await c.PostAsJsonAsync("/api/connectors/automations", Body());
        Assert.Equal(HttpStatusCode.BadRequest, over.StatusCode);
        Assert.Contains("up to 20", await over.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await As(NewUser()).GetAsync("/api/connectors/automations")).StatusCode); // another person is not affected
    }

    // ---- pausing, resuming, deleting -------------------------------------------------------------

    [Fact]
    public async Task Pausing_stops_it_and_resuming_clears_failures_and_schedules_the_next_run()
    {
        var user = NewUser(); var c = As(user); await Connect(user);
        var a = Seed(user, x => { x.Failures = 5; x.Enabled = false; x.Frequency = "daily"; x.Hour = 9; });
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsync($"/api/connectors/automations/{a.Id}/enabled?on=true", null)).StatusCode);
        var on = await Reload(a.Id);
        Assert.True(on.Enabled); Assert.Equal(0, on.Failures); Assert.True(on.NextRunUtc > DateTime.UtcNow);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsync($"/api/connectors/automations/{a.Id}/enabled?on=false", null)).StatusCode);
        Assert.False((await Reload(a.Id)).Enabled);
    }

    [Fact]
    public async Task Nobody_can_pause_run_or_delete_somebody_elses_automation_or_one_that_does_not_exist()
    {
        var owner = NewUser(); var a = Seed(owner); var other = As(NewUser());
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/connectors/automations/{a.Id}/enabled?on=false", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/connectors/automations/{a.Id}/run", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/connectors/automations/{a.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync("/api/connectors/automations/missing")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync("/api/connectors/automations/missing/enabled?on=true", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync("/api/connectors/automations/missing/run", null)).StatusCode);
        Assert.True((await Reload(a.Id)).Enabled);
    }

    [Fact]
    public async Task Deleting_removes_it_once()
    {
        var user = NewUser(); var c = As(user); await Connect(user);
        var id = await Create(c);
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/connectors/automations/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.DeleteAsync($"/api/connectors/automations/{id}")).StatusCode);
        Assert.Empty((await Json(await c.GetAsync("/api/connectors/automations"))).EnumerateArray());
    }

    // ---- running ---------------------------------------------------------------------------------

    [Fact]
    public async Task Run_now_calls_the_connector_with_the_saved_inputs_and_records_success()
    {
        var user = NewUser(); var c = As(user); await Connect(user);
        var id = await Create(c);
        var res = await Json(await c.PostAsync($"/api/connectors/automations/{id}/run", null));
        Assert.True(res.GetProperty("ok").GetBoolean());
        Assert.Equal("Saved to Reader.", res.GetProperty("message").GetString());
        Assert.Contains("POST https://readwise.io/api/v3/save/", _provider.Seen);
        var saved = await Reload(id);
        Assert.Equal(("ok", 0), (saved.LastStatus, saved.Failures));
        Assert.NotNull(saved.LastRunUtc);
    }

    [Fact]
    public async Task A_failing_connector_is_recorded_as_a_failed_run_with_its_message_not_an_error_response()
    {
        var user = NewUser(); var c = As(user); await Connect(user);
        var id = await Create(c);
        _provider.Respond = _ => new(HttpStatusCode.BadRequest) { Content = new StringContent("""{"detail":"Bad address"}""", Encoding.UTF8, "application/json") };
        var res = await c.PostAsync($"/api/connectors/automations/{id}/run", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await Json(res);
        Assert.False(body.GetProperty("ok").GetBoolean());
        Assert.Contains("Readwise", body.GetProperty("message").GetString());
        var saved = await Reload(id);
        Assert.Equal(("failed", 1), (saved.LastStatus, saved.Failures));
        Assert.Equal(body.GetProperty("message").GetString(), saved.LastMessage);
        _provider.Respond = _ => new(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        await c.PostAsync($"/api/connectors/automations/{id}/run", null);
        Assert.Equal(("ok", 0), ((await Reload(id)).LastStatus, (await Reload(id)).Failures)); // a good run resets the count
    }

    [Fact]
    public async Task An_unreachable_connector_gives_a_plain_message()
    {
        var user = NewUser(); await Connect(user); var a = Seed(user);
        _provider.Respond = _ => throw new HttpRequestException("boom");
        var res = await Json(await As(user).PostAsync($"/api/connectors/automations/{a.Id}/run", null));
        Assert.False(res.GetProperty("ok").GetBoolean());
        Assert.Contains("could not be reached", res.GetProperty("message").GetString());
    }

    [Fact]
    public async Task A_run_after_the_connector_was_disconnected_or_downgraded_fails_cleanly()
    {
        var user = NewUser(); var c = As(user); await Connect(user); var a = Seed(user);
        await Db.GetCollection<AppAccountDoc>("appAccounts").UpdateManyAsync(x => x.UserId == user, Builders<AppAccountDoc>.Update.Set(x => x.Write, false));
        var ro = await Json(await c.PostAsync($"/api/connectors/automations/{a.Id}/run", null));
        Assert.False(ro.GetProperty("ok").GetBoolean());
        Assert.Contains("read-only", ro.GetProperty("message").GetString());
        await Db.GetCollection<AppAccountDoc>("appAccounts").DeleteManyAsync(x => x.UserId == user);
        var gone = await Json(await c.PostAsync($"/api/connectors/automations/{a.Id}/run", null));
        Assert.Contains("Connect Readwise", gone.GetProperty("message").GetString());
    }

    [Fact]
    public async Task A_saved_automation_whose_app_action_or_inputs_no_longer_fit_fails_with_a_reason()
    {
        var user = NewUser(); await Connect(user); var c = As(user);
        var noApp = Seed(user, x => x.AppKey = "retired-app");
        var noAction = Seed(user, x => x.ActionId = "retired-action");
        var badInputs = Seed(user, x => x.Inputs = []);
        string Msg(JsonElement j) => j.GetProperty("message").GetString()!;
        Assert.Contains("no longer exists", Msg(await Json(await c.PostAsync($"/api/connectors/automations/{noApp.Id}/run", null))));
        Assert.Contains("no longer exists", Msg(await Json(await c.PostAsync($"/api/connectors/automations/{noAction.Id}/run", null))));
        Assert.Contains("Enter address", Msg(await Json(await c.PostAsync($"/api/connectors/automations/{badInputs.Id}/run", null))));
        var list = (await Json(await c.GetAsync("/api/connectors/automations"))).EnumerateArray().ToList(); // listing survives apps that no longer exist
        Assert.Contains(list, x => x.GetProperty("appName").GetString() == "retired-app");
        Assert.Contains(list, x => x.GetProperty("actionLabel").GetString() == "retired-action");
    }

    [Fact]
    public async Task Five_failed_runs_in_a_row_pause_the_automation_and_long_messages_are_cut()
    {
        var user = NewUser(); await Connect(user);
        var a = Seed(user, x => { x.Failures = 4; x.Inputs = []; });
        var res = await Json(await As(user).PostAsync($"/api/connectors/automations/{a.Id}/run", null));
        Assert.False(res.GetProperty("ok").GetBoolean());
        var saved = await Reload(a.Id);
        Assert.False(saved.Enabled); Assert.Equal(5, saved.Failures);

        var (ok, message) = await ConnectorsModule.RunAsync(new ConnectorAutomation { Id = a.Id, UserId = user, AppKey = "readwise", ActionId = "save", Inputs = new() { ["url"] = new string('a', 600) } }, Db,
            _f.Services.GetRequiredService<ISecretProtector>(), _f.Services.GetRequiredService<IConfiguration>(), _provider, CancellationToken.None);
        Assert.False(ok);
        Assert.True((await Reload(a.Id)).LastMessage!.Length <= 300);
        Assert.NotEmpty(message);
    }

    // ---- the worker ------------------------------------------------------------------------------

    private ConnectorAutomationWorker Worker() => new(Db, _f.Services.GetRequiredService<ISecretProtector>(), _f.Services.GetRequiredService<IConfiguration>(), _provider, NullLogger<ConnectorAutomationWorker>.Instance);

    [Fact]
    public async Task The_worker_runs_what_is_due_moves_the_next_run_on_and_leaves_the_rest_alone()
    {
        await Autos.DeleteManyAsync(_ => true); // the worker runs everything that is due, so start from an empty collection
        var user = NewUser(); await Connect(user);
        var due = Seed(user, x => { x.Frequency = "hourly"; x.Minute = 0; });
        var later = Seed(user, x => x.NextRunUtc = DateTime.UtcNow.AddHours(5));
        var paused = Seed(user, x => x.Enabled = false);
        await Worker().RunDueAsync(CancellationToken.None);
        var ran = await Reload(due.Id);
        Assert.Equal("ok", ran.LastStatus);
        Assert.True(ran.NextRunUtc > DateTime.UtcNow);
        Assert.Null((await Reload(later.Id)).LastRunUtc);
        Assert.Null((await Reload(paused.Id)).LastRunUtc);
        Assert.Single(_provider.Seen, s => s.Contains("/api/v3/save/"));
    }

    [Fact]
    public async Task Two_workers_never_run_the_same_automation_twice()
    {
        await Autos.DeleteManyAsync(_ => true); // the worker runs everything that is due, so start from an empty collection
        var user = NewUser(); await Connect(user);
        Seed(user);
        await Task.WhenAll(Worker().RunDueAsync(CancellationToken.None), Worker().RunDueAsync(CancellationToken.None), Worker().RunDueAsync(CancellationToken.None));
        Assert.Single(_provider.Seen, s => s.Contains("/api/v3/save/"));
    }

    [Fact]
    public async Task The_worker_loop_runs_a_pass_at_start_and_stops_cleanly()
    {
        await Autos.DeleteManyAsync(_ => true); // the worker runs everything that is due, so start from an empty collection
        var user = NewUser(); await Connect(user);
        var a = Seed(user);
        var worker = Worker();
        await worker.StartAsync(CancellationToken.None);
        for (var i = 0; i < 100 && (await Reload(a.Id)).LastRunUtc is null; i++) await Task.Delay(100);
        await worker.StopAsync(CancellationToken.None);
        Assert.Equal("ok", (await Reload(a.Id)).LastStatus);
    }

    [Fact]
    public void The_app_runs_the_worker_unless_it_is_switched_off()
    {
        Assert.DoesNotContain(_f.Services.GetServices<IHostedService>(), s => s is ConnectorAutomationWorker); // off in the test host
        using var on = _root.WithWebHostBuilder(b => b.UseSetting("Connectors:Worker", "true"));
        Assert.Contains(on.Services.GetServices<IHostedService>(), s => s is ConnectorAutomationWorker);
    }

    [Fact]
    public async Task A_cancelled_pass_is_not_an_automation_failure()
    {
        await Autos.DeleteManyAsync(_ => true); // the worker runs everything that is due, so start from an empty collection
        var user = NewUser(); await Connect(user);
        var a = Seed(user);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Worker().RunDueAsync(cts.Token));
        Assert.Null((await Reload(a.Id)).LastRunUtc);
    }

    private sealed class CapturingLogger : Microsoft.Extensions.Logging.ILogger<ConnectorAutomationWorker>
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        { if (logLevel == Microsoft.Extensions.Logging.LogLevel.Warning) lock (Warnings) Warnings.Add(formatter(state, exception)); }
    }

    [Fact]
    public async Task A_pass_that_cannot_reach_the_database_is_logged_and_the_loop_keeps_running()
    {
        var dead = new MongoClient("mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=300&connectTimeoutMS=300").GetDatabase("none");
        var log = new CapturingLogger();
        var worker = new ConnectorAutomationWorker(dead, _f.Services.GetRequiredService<ISecretProtector>(), _f.Services.GetRequiredService<IConfiguration>(), _provider, log);
        await worker.StartAsync(CancellationToken.None);
        for (var i = 0; i < 100 && log.Warnings.Count == 0; i++) await Task.Delay(100);
        await worker.StopAsync(CancellationToken.None);
        Assert.Contains(log.Warnings, w => w.Contains("Connector automation pass failed"));
    }
}
