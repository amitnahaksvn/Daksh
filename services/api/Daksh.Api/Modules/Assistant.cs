using Daksh.Ai;
using Daksh.Api.Auth;
using Daksh.Api.Infrastructure;
using Daksh.Platform.Security;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Daksh.Api.Modules;

public sealed record SendMessageRequest(string? Message, Guid? ConversationId, string? GmailAccountId = null);
public sealed record AssistantReply(Guid ConversationId, Guid MessageId, string Reply, string Provider, bool IsSimulated, IReadOnlyList<string>? Sources = null, GmailReview? GmailReview = null);
public sealed record ConversationSummary(Guid Id, DateTimeOffset CreatedAt, int MessageCount, string? Title = null);
public sealed record MessageDto(Guid Id, string Role, string Content, DateTimeOffset CreatedAt);

public sealed class SendMessageValidator : AbstractValidator<SendMessageRequest>
{
    public SendMessageValidator() =>
        RuleFor(x => x.Message).NotEmpty().MaximumLength(4000);
}

[BsonIgnoreExtraElements]
public sealed class AssistantConversationDoc
{
    [BsonId] public string Id { get; set; } = Guid.NewGuid().ToString();
    public required string UserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

[BsonIgnoreExtraElements]
public sealed class AssistantMessageDoc
{
    [BsonId] public string Id { get; set; } = Guid.NewGuid().ToString();
    public required string ConversationId { get; set; }
    public required string UserId { get; set; }
    public required string Role { get; set; }
    public required string Content { get; set; }
    [BsonIgnoreIfDefault] public bool LocalOnly { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// The Ask box. A question goes to the AI model together with whatever the owner's connected apps hold that is relevant to it
/// (recent chats, a named person's messages, the inbox, open tasks), gathered for that one question. Gmail commands are planned separately from untrusted app data. The owner must have
/// allowed the AI provider to see their data first; every question is logged (which apps were looked at, never their contents).
/// </summary>
public static class AssistantModule
{
    public const string ConsentCode = "ai_consent_required";

    public static void MapAssistant(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/assistant").RequireAuthorization(AuthSetup.UserScheme).WithTags("Assistant");
        g.MapPost("/messages", SendAsync).Validate<SendMessageRequest>();
        g.MapPost("/gmail/{id:guid}", (Guid id, GmailDecision decision, GmailChat chat, CancellationToken ct) => chat.Decide(id, decision, ct));
        g.MapGet("/conversations", ListConversationsAsync);
        g.MapGet("/conversations/{id:guid}/messages", ListMessagesAsync);
        g.MapDelete("/conversations/{id:guid}", DeleteConversationAsync);
    }

    private static async Task<IResult> SendAsync(SendMessageRequest req, HttpContext http, IMongoDatabase db, ClaimsPrincipalAccessor who, IAssistantOrchestrator orchestrator,
        ISecretProtector protector, IConfiguration config, IHttpClientFactory clients, ILoggerFactory loggers, CancellationToken ct)
    {
        var logger = loggers.CreateLogger("Assistant");
        var privacy = await PrivacyStore.GetAsync(db, who.UserId, ct);
        var question = req.Message!.Trim();
        if (req.GmailAccountId != null && !MongoDB.Bson.ObjectId.TryParse(req.GmailAccountId, out _))
            return Results.Problem(statusCode: 400, title: "Choose a valid Gmail account.");
        var localShop = InstamartModule.Available(http) && InstamartService.IsCommand(question);
        if (!localShop && !privacy.AllowProviderDataSharing)
            return Results.Problem(statusCode: 403, title: "To answer, Daksha needs to send your question (and the app data it uses) to its AI provider. Allow that to continue.",
                extensions: new Dictionary<string, object?> { ["code"] = ConsentCode });

        var conversations = db.GetCollection<AssistantConversationDoc>("assistantConversations");
        var messages = db.GetCollection<AssistantMessageDoc>("assistantMessages");
        var conversationId = req.ConversationId?.ToString();
        if (conversationId is null || await conversations.Find(c => c.Id == conversationId && c.UserId == who.UserId).AnyAsync(ct) is false)
        {
            var created = new AssistantConversationDoc { UserId = who.UserId };
            await conversations.InsertOneAsync(created, cancellationToken: ct);
            conversationId = created.Id;
        }

        if (localShop)
        {
            var reply = await http.RequestServices.GetRequiredService<InstamartService>().Chat(who.UserId, "ask:" + conversationId, question, ct);
            return await RecordAsync(new AssistantResult(reply, "Instamart", reply.StartsWith("Instamart demo", StringComparison.Ordinal), 0, 0, [], []), ["Swiggy Instamart"]);
        }
        if (GmailChatPlanner.Candidate(question))
        {
            GmailChatTurn? turn;
            try { turn = await http.RequestServices.GetRequiredService<GmailChat>().TryRun(question, req.GmailAccountId, conversationId, orchestrator, ct); }
            catch (HttpRequestException ex)
            {
                var (title, code) = DescribeAiFailure(ex);
                return Results.Problem(statusCode: 502, title: title, extensions: new Dictionary<string, object?> { ["code"] = code });
            }
            if (turn != null) return await RecordAsync(turn.Result, ["Gmail"], turn.Review, turn.PrivateRead);
        }
        var history = (await messages.Find(m => m.ConversationId == conversationId && m.UserId == who.UserId && !m.LocalOnly).SortByDescending(m => m.CreatedAt).Limit(12).ToListAsync(ct))
            .OrderBy(m => m.CreatedAt).Select(m => (m.Role, m.Content)).ToList();

        AssistantContextResult context;
        try { context = await AssistantContextBuilder.BuildAsync(db, who.UserId, question,
            accountId => GmailIntegrationModule.RecentForAssistantAsync(who.UserId, accountId, "in:inbox newer_than:7d", 10, db, protector, config, clients, ct), ct,
            (accountId, messageId) => GmailIntegrationModule.ReadBodyForAssistantAsync(who.UserId, accountId, messageId, db, protector, config, clients, ct),
            q => MicrosoftAssistant.BuildAsync(db, protector, config, clients, who.UserId, q, ct),
            workspace: q => WorkspaceAssistant.BuildAsync(db, protector, config, clients, who.UserId, q, ct), gmailAccountId: req.GmailAccountId); }
        catch (Exception ex) { logger.LogWarning(ex, "Could not gather app data for the assistant; answering without it"); context = new AssistantContextResult("", []); }

        AssistantResult result;
        try { result = await orchestrator.RespondAsync(new AssistantRequest(new UserAiContext(who.UserId, privacy.MemoryEnabled, AllowProviderDataSharing: true), question, history, context.Text), ct); }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The AI model did not answer");
            var (title, code) = DescribeAiFailure(ex);
            return Results.Problem(statusCode: 502, title: title, extensions: new Dictionary<string, object?> { ["code"] = code });
        }

        return await RecordAsync(result, context.Sources);

        async Task<IResult> RecordAsync(AssistantResult answer, IReadOnlyList<string> sources, GmailReview? review = null, bool privateRead = false)
        {
            var now = DateTime.UtcNow;
            // Don't re-share old Gmail results after account access or AI sharing changes.
            var localOnly = localShop || sources.Contains("Gmail");
            var userDoc = new AssistantMessageDoc { ConversationId = conversationId, UserId = who.UserId, Role = "user", Content = question, LocalOnly = localOnly, CreatedAt = now };
            var replyDoc = new AssistantMessageDoc { Id = (review?.Id ?? Guid.NewGuid()).ToString(), ConversationId = conversationId, UserId = who.UserId, Role = "assistant", Content = privateRead ? "Gmail results were displayed for this turn." : answer.Text, LocalOnly = localOnly, CreatedAt = now.AddMilliseconds(1) };
            await messages.InsertManyAsync([userDoc, replyDoc], cancellationToken: ct);
            await AuditStore.WriteAsync(db, who.UserId, "assistant.ask", "assistant", conversationId,
                sources.Count == 0 ? "Answered without looking at any connected app" : "Looked at: " + string.Join(", ", sources), ct);
            return Results.Ok(new AssistantReply(Guid.Parse(conversationId), Guid.Parse(replyDoc.Id), answer.Text, answer.Model, answer.IsSimulated, sources, review));
        }
    }

    /// <summary>Turns an AI provider failure into something a person can act on.</summary>
    public static (string Title, string Code) DescribeAiFailure(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden } =>
            ("The AI provider rejected Daksha's API key, so no answer can be generated. The key needs to be replaced in the API's settings (Ai:Gemini:ApiKey).", "ai_key_invalid"),
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } =>
            ("The AI provider is rate limiting Daksha right now (its free quota may be used up). Try again in a minute.", "ai_rate_limited"),
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } =>
            ("The AI provider does not know the configured model name. Check Ai:Gemini:Model in the API's settings.", "ai_model_missing"),
        _ => ("The AI service did not answer just now. Try again in a moment.", "ai_unavailable"),
    };

    private static async Task<IResult> ListConversationsAsync(IMongoDatabase db, ClaimsPrincipalAccessor who, CancellationToken ct)
    {
        var list = await db.GetCollection<AssistantConversationDoc>("assistantConversations").Find(c => c.UserId == who.UserId).SortByDescending(c => c.CreatedAt).Limit(50).ToListAsync(ct);
        var counts = new List<ConversationSummary>();
        var msgs = db.GetCollection<AssistantMessageDoc>("assistantMessages");
        foreach (var c in list)
        {
            var count = (int)await msgs.CountDocumentsAsync(m => m.ConversationId == c.Id, cancellationToken: ct);
            if (count == 0) continue; // a chat nobody has written in yet is not history
            // Like ChatGPT, a chat is titled by what it began with.
            var first = await msgs.Find(m => m.ConversationId == c.Id && m.Role == "user").SortBy(m => m.CreatedAt).Limit(1).FirstOrDefaultAsync(ct);
            var title = first is null ? null : first.Content.Replace('\n', ' ').Trim();
            if (title is { Length: > 60 }) title = title[..60].TrimEnd() + "…";
            counts.Add(new ConversationSummary(Guid.Parse(c.Id), new DateTimeOffset(DateTime.SpecifyKind(c.CreatedAt, DateTimeKind.Utc)), count, title));
        }
        return Results.Ok(counts);
    }

    private static async Task<IResult> ListMessagesAsync(Guid id, IMongoDatabase db, ClaimsPrincipalAccessor who, CancellationToken ct)
    {
        var key = id.ToString();
        if (await db.GetCollection<AssistantConversationDoc>("assistantConversations").Find(c => c.Id == key && c.UserId == who.UserId).AnyAsync(ct) is false) return Results.NotFound();
        var list = await db.GetCollection<AssistantMessageDoc>("assistantMessages").Find(m => m.ConversationId == key && m.UserId == who.UserId).SortBy(m => m.CreatedAt).ToListAsync(ct);
        return Results.Ok(list.Select(m => new MessageDto(Guid.Parse(m.Id), m.Role, m.Content, new DateTimeOffset(DateTime.SpecifyKind(m.CreatedAt, DateTimeKind.Utc)))));
    }

    private static async Task<IResult> DeleteConversationAsync(Guid id, IMongoDatabase db, ClaimsPrincipalAccessor who, CancellationToken ct)
    {
        var key = id.ToString();
        var gone = await db.GetCollection<AssistantConversationDoc>("assistantConversations").DeleteOneAsync(c => c.Id == key && c.UserId == who.UserId, ct);
        if (gone.DeletedCount == 0) return Results.NotFound();
        await db.GetCollection<AssistantMessageDoc>("assistantMessages").DeleteManyAsync(m => m.ConversationId == key && m.UserId == who.UserId, ct);
        return Results.NoContent();
    }
}
