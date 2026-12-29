using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Daksh.Ai;
using Daksh.Api.Auth;
using Daksh.Api.Modules;
using Daksh.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;

namespace Daksh.Api.Tests;

public class GmailChatTests
{
    private sealed class Planner : IAssistantOrchestrator
    {
        public string Output = "";
        public Task<AssistantResult> RespondAsync(AssistantRequest request, CancellationToken ct = default)
        {
            Assert.Null(request.Context);
            Assert.Null(request.History);
            Assert.False(request.User.MemoryEnabled);
            Assert.DoesNotContain("@example.test", request.Message);
            return Task.FromResult(new AssistantResult(Output, "test-ai", false, 0, 0, [], []));
        }
    }

    [Theory]
    [InlineData("Send an email to alex@example.test", true)]
    [InlineData("Reply to the latest Gmail message", true)]
    [InlineData("Create a Gmail label called Returns", true)]
    [InlineData("Summarize my recent email", false)]
    [InlineData("Never send this email", false)]
    [InlineData("How do I delete an email?", false)]
    [InlineData("Send a Telegram message to Alice", false)]
    public void Route_only_Gmail_requests(string question, bool expected) =>
        Assert.Equal(expected, GmailChatPlanner.Candidate(question));

    [Theory]
    [InlineData("not JSON")]
    [InlineData("{\"action\":\"send\",\"accountId\":\"arbitrary\"}")]
    [InlineData("{\"action\":\"trash\",\"id\":\"guessed\"}")]
    public async Task Reject_malformed_plans_unknown_fields_and_unprovided_ids(string output)
    {
        var (plan, _) = await GmailChatPlanner.PlanAsync(new Planner { Output = output }, "test", "Trash the latest Gmail message", default);
        Assert.Null(plan);
    }

    [Fact]
    public async Task Realistic_provider_response_maps_address_aliases_without_inventing_an_address()
    {
        var spy = new Planner { Output = """{"action":"send","to":"ADDR1","subject":"Offline","body":"Contact ADDR2"}""" };
        var (plan, _) = await GmailChatPlanner.PlanAsync(spy, "test", "Send email to a@example.test about b@example.test", default);
        Assert.Equal("a@example.test", plan!.To);
        Assert.Equal("Contact b@example.test", plan.Body);
    }

    [Fact]
    public void Chat_configuration_rejects_unrecognized_permissions_and_modes()
    {
        var cfg = new GmailAccountConfig { Permissions = new() { ChatMode = "Anything", ChatDenied = ["unrecognized"] } };
        var errors = GmailConfigValidator.Validate(cfg);
        Assert.Contains("permissions.chatMode", errors.Keys);
        Assert.Contains("permissions.chatDenied", errors.Keys);
    }

    [Fact]
    public async Task Gmail_chat_uses_the_real_connector_with_fake_Google_and_owner_bound_reviews()
    {
        const string root = "/api/integrations/gmail", assistant = "/api/v1/assistant";
        const string callback = "https://api.example.test" + root + "/callback";
        var google = new GmailOAuthFlowTests.FakeGoogle();
        var ai = new Planner();
        using var setup = new DakshApiFactory();
        using var factory = setup.WithWebHostBuilder(b =>
        {
            b.UseSetting("Gmail:OAuth:ClientId", "test-client");
            b.UseSetting("Gmail:OAuth:ClientSecret", google.TestSecret);
            b.UseSetting("Gmail:OAuth:RedirectUri", callback);
            b.UseSetting("Gmail:OAuth:FrontendUrl", "https://app.example.test/apps/gmail");
            b.ConfigureServices(s => { s.AddSingleton<IHttpClientFactory>(google); s.AddSingleton<IAssistantOrchestrator>(ai); });
        });
        HttpClient Client(string user)
        {
            var c = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            var token = factory.Services.GetRequiredService<UserTokenService>().CreateAccessToken(user, $"{user}@example.test");
            c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            return c;
        }

        string uid = Guid.NewGuid().ToString("N");
        using var owner = Client(uid);
        using var other = Client(Guid.NewGuid().ToString("N"));
        var db = factory.Services.GetRequiredService<IMongoDatabase>();
        var start = (await (await owner.PostAsync(root + "/connect?features=gmail_full", null)).Content.ReadFromJsonAsync<GmailAuthorizationResponse>())!;
        var query = QueryHelpers.ParseQuery(new Uri(start.AuthorizationUrl).Query);
        google.Challenge = query["code_challenge"].ToString();
        Assert.Equal(HttpStatusCode.Redirect, (await owner.GetAsync(callback + "?state=" + query["state"] + "&code=test")).StatusCode);
        const string send = "Send email to user@example.test asking about delivery";
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync(assistant + "/messages", new { message = send })).StatusCode);
        foreach (var client in new[] { owner, other })
            (await client.PutAsJsonAsync("/api/v1/privacy", new PrivacySettingsDto(false, true, 30))).EnsureSuccessStatusCode();
        var cfg = (await owner.GetFromJsonAsync<GmailAccountConfig>(root + "/config"))!;
        async Task Save()
        {
            var result = await owner.PutAsJsonAsync(root + "/config", cfg);
            cfg = (await result.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<GmailAccountConfig>())!;
        }
        async Task<AssistantReply> Ask(string message, GmailChatPlan p, HttpClient? c = null)
        {
            ai.Output = JsonSerializer.Serialize(p, JsonSerializerOptions.Web);
            var res = await (c ?? owner).PostAsJsonAsync(assistant + "/messages", new { message, gmailAccountId = cfg.ConnectionId });
            return (await res.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<AssistantReply>())!;
        }
        string Review(AssistantReply r) => assistant + "/gmail/" + r.GmailReview!.Id;
        var plan = new GmailChatPlan("send", To: "ADDR1", Subject: "Delivery", Body: "Please update me.");
        var preview = await Ask(send, plan);
        Assert.Equal("user@example.test", preview.GmailReview!.To);
        Assert.Equal(0, google.Sends);
        Assert.Null((await Ask(send, plan, other)).GmailReview);
        Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsJsonAsync(Review(preview), new { confirm = true })).StatusCode);
        (await owner.PostAsJsonAsync(Review(preview), new { confirm = true, to = "edited@example.test", body = "Edited body" })).EnsureSuccessStatusCode();
        Assert.Equal(1, google.Sends);
        var raw = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(google.LastRaw));
        Assert.Contains("edited@example.test", raw);
        Assert.Contains("Edited body", raw);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Review(preview), new { confirm = true })).StatusCode);
        var cancel = Review(await Ask(send, plan));
        (await owner.PostAsJsonAsync(cancel, new { confirm = false })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(cancel, new { confirm = true })).StatusCode);
        var pending = Review(await Ask(send, plan));
        cfg.Permissions.ChatDenied = ["send"];
        cfg.Permissions.ChatMode = "Direct";
        await Save();
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync(pending, new { confirm = true })).StatusCode);
        foreach (var action in new[] { "send", "reply", "replyAll", "forward", "sendDraft" })
            Assert.Contains("Chat can't", (await Ask(send, plan with { Action = action })).Reply);
        Assert.Equal(1, google.Sends);
        (await owner.PostAsJsonAsync(root + "/messages", new { to = "manual@example.test", subject = "Manual", body = "Test" })).EnsureSuccessStatusCode();
        Assert.Equal(2, google.Sends);
        cfg.Permissions.ChatDenied = [];
        cfg.Permissions.Overrides[GmailPermission.PermanentDelete] = true;
        cfg.Permissions.Profile = GmailProfiles.Autonomous;
        await Save();
        Assert.StartsWith("Sent from", (await Ask(send, plan)).Reply);
        Assert.Equal(3, google.Sends);
        Assert.Null((await Ask(send, plan with { To = "invented@example.test" })).GmailReview!.To);
        Assert.False(GmailChatPlanner.Candidate("Do not send email to user@example.test"));
        Assert.True((await Ask("Send email to user@example.test with attachment", plan)).GmailReview!.NeedsFiles);
        google.FailSend = true;
        Assert.DoesNotContain("Sent from", (await Ask(send, plan)).Reply);
        Assert.Equal(4, google.Sends);
        google.FailSend = false;
        google.Matches = ["demo", "demo2"];
        Assert.Contains("More than one", (await Ask("Archive email with subject Offline", new("archive", Query: "subject:Offline"))).Reply);
        Assert.Equal(0, google.Writes);
        google.Matches = ["demo"];
        foreach (var (verb, action) in new (string, string)[] {
            ("Archive","archive"), ("Unarchive","unarchive"), ("Star","star"), ("Unstar","unstar"), ("Mark","read"), ("Mark","unread"),
            ("Mark","important"), ("Mark","unimportant"), ("Trash","trash"), ("Restore","untrash"), ("Apply","applyLabel"), ("Remove","removeLabel"),
            ("Create","createLabel"), ("Rename","renameLabel"), ("Delete","deleteLabel"), ("Create","createFilter"), ("Delete","deleteFilter"),
            ("Enable","vacationOn"), ("Disable","vacationOff"), ("Set","signature"), ("Set","language"), ("Create","createDraft"),
            ("Update","updateDraft"), ("Send","sendDraft"), ("Delete","deleteDraft") })
        {
            var before = google.Writes;
            var result = await Ask($"{verb} Gmail {action} demo user@example.test",
                new(action, "subject:Offline", "ADDR1", "Offline", "Test", "Offline", "Updated", "demo"));
            Assert.True(google.Writes == before + 1, action + " failed: " + result.Reply);
        }
        foreach (var (verb, action) in new[] { ("Reply","reply"), ("Reply all","replyAll"), ("Forward","forward") })
            Assert.StartsWith("Sent from", (await Ask($"{verb} Gmail demo to user@example.test", new(action, To: "ADDR1", Body: "Hello", Id: "demo"))).Reply);
        Assert.Equal(7, google.Sends);
        Assert.Contains("Offline", (await Ask("Search Gmail for Offline", new("search", "Offline"))).Reply);
        Assert.Contains("Offline", (await Ask("List Gmail labels", new("listLabels"))).Reply);
        Assert.Contains("Draft", (await Ask("List Gmail drafts", new("listDrafts"))).Reply);
        Assert.False(google.Deleted);
        await Ask("Permanently delete Gmail message demo", new("permanentDelete", Id: "demo"));
        Assert.True(google.Deleted);

        await db.GetCollection<GmailMessageDoc>("gmailMessages").InsertOneAsync(new GmailMessageDoc
            { Key = cfg.ConnectionId + ":demo", AccountId = cfg.ConnectionId, UserId = uid, MessageId = "demo", Subject = "Private test", Important = true, DateUtc = DateTime.UtcNow });
        async Task<string> Context() => (await AssistantContextBuilder.BuildAsync(db, uid, "important Gmail", _ => throw new Exception("unexpected live lookup"), default)).Text;
        Assert.DoesNotContain("Private test", await Context());
        cfg.Permissions.Overrides[GmailPermission.ExternalAi] = true;
        cfg.Ai.AllowExternalProviders = true;
        await Save();
        Assert.Contains("Private test", await Context());
        cfg.Permissions.ChatMode = "Off";
        await Save();
        Assert.DoesNotContain("Private test", await Context());
        Assert.Null((await Ask(send, plan)).GmailReview);
        Assert.Equal(7, google.Sends);
    }
}
