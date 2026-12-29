using System.Text.Json;
using System.Text.RegularExpressions;
using Daksh.Ai;
using Daksh.Platform.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using MongoDB.Driver;
using G = Daksh.Api.Modules.GmailIntegrationModule;

namespace Daksh.Api.Modules;

public sealed record GmailReview(Guid Id, string Action, string Label, string Account, string Target,
    string? To, string? Subject, string? Body, bool EditTo, bool EditSubject, bool EditBody, DateTime ExpiresAtUtc, bool NeedsFiles);
public sealed record GmailDecision(bool Confirm, string? To = null, string? Subject = null, string? Body = null, List<OutgoingAttachment>? Attachments = null);
internal sealed record GmailChatTurn(AssistantResult Result, GmailReview? Review = null, bool PrivateRead = false);
internal sealed record GmailOperation(string User, string Conversation, string AccountId, GmailChatPlan Plan, GmailReview Review,
    string? LabelId = null, string? DraftVersion = null, string? Thread = null, string? Cc = null, List<OutgoingAttachment>? Files = null);

// Short-lived, single-use and owner-bound. No message bodies or model-produced payloads in durable tickets.
internal sealed class GmailChatReviews : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 500 });
    private readonly object gate = new();

    public void Add(GmailOperation operation) =>
        cache.Set(operation.Review.Id, operation, new MemoryCacheEntryOptions { AbsoluteExpiration = operation.Review.ExpiresAtUtc, Size = 1 });

    public GmailOperation? Take(Guid id, string user)
    {
        lock (gate)
        {
            if (!cache.TryGetValue<GmailOperation>(id, out var op) || op?.User != user) return null;
            cache.Remove(id);
            return op;
        }
    }

    public void Dispose() => cache.Dispose();
}

internal sealed class GmailChat(GmailServices svc, GmailPipeline pipe, ClaimsPrincipalAccessor who, GmailChatReviews reviews,
    ISecretProtector protector, IConfiguration config, IHttpClientFactory clients, ILoggerFactory logs)
{
    private string User => who.UserId;
    private IMongoDatabase Db => svc.Db;
    private const string Security = "Open Gmail → Security to change chat access or approve the required Google permission.";

    internal static void RequireChat(GmailAuthorized auth, string permission)
    {
        var p = auth.Config.Permissions;
        if (p.ChatMode is not ("Direct" or "Review") || p.ChatDenied.Contains(permission))
            throw new GmailIntegrationException(403, $"Chat can't {GmailPermission.Label(permission)} on this account. {Security}", "chat_denied");
        GmailGuard.Require(auth, permission);
    }

    private async Task<GmailAuthorized> Authorize(string? accountId, GmailChatPlan plan, CancellationToken ct)
    {
        var auth = await GmailGuard.AuthorizeAsync(Db, User, accountId, plan.Permission, ct);
        RequireChat(auth, plan.Permission);
        if (plan.IsMessage || plan.IsDraft || plan.Action is "listDrafts" or "listLabels" or "renameLabel" or "deleteLabel")
            RequireChat(auth, GmailPermission.Read);
        if (plan.Sends) RequireChat(auth, GmailPermission.Send);
        if (plan.Action == "forward" && plan.Attachments) RequireChat(auth, GmailPermission.ReadAttachments);
        if (plan.Action == "createFilter" && plan.Name is "archive" or "star" or "read")
            RequireChat(auth, GmailServices.LabelActions[plan.Name].Permission);
        return auth;
    }

    public async Task<GmailChatTurn?> TryRun(string question, string? accountId, string conversation, IAssistantOrchestrator ai, CancellationToken ct)
    {
        var (plan, response) = await GmailChatPlanner.PlanAsync(ai, User, question, ct);
        if (plan == null) return new(response);
        if (plan.Action == "none") return null;
        GmailChatTurn Answer(string text, GmailReview? review = null) => new(response with { Text = text }, review, plan.IsRead);
        try
        {
            var auth = await Authorize(accountId, plan, ct);
            var account = auth.Connection.Id;
            var email = auth.Account.Email;
            var target = "";
            string? labelId = null, draftVersion = null, thread = null, cc = null;
            var latest = Regex.IsMatch(question, @"\b(latest|last|newest|most recent)\b", RegexOptions.IgnoreCase);
            var direct = auth.Config.Permissions.ChatMode == "Direct" && plan.Explicit(question);
            if (plan.Action == "send" && Regex.IsMatch(question, @"\b(draft|reply|forward)\b", RegexOptions.IgnoreCase)) direct = false;
            if (plan.IsMessage && plan.Id == null && !latest && plan.Query is "in:inbox" or "in:anywhere")
                return Answer("Which message should I use? Include the sender or subject.");
            if (plan.Action == "permanentDelete" && !Regex.IsMatch(question, @"\b(permanent(?:ly)?|forever)\b", RegexOptions.IgnoreCase))
                return Answer("For ordinary deletion, ask me to move the email to trash.");
            if (plan.Query is { Length: > 500 }) return Answer("Please shorten the Gmail search.");
            if (plan.IsRead && plan.Action is "listLabels" or "listFilters")
                return Answer(await ListSettings(account, plan.Action, ct));
            if (plan.Action is "search" or "listDrafts")
                return Answer(await Search(auth, plan, ct));

            if (plan.IsMessage || plan.IsDraft)
            {
                if (plan.Id is null)
                {
                    if (!latest && string.IsNullOrWhiteSpace(plan.Query)) return Answer("Which email or draft? Include a sender, subject or Gmail ID.");
                    var ids = await MatchingIds(auth, plan, 2, ct);
                    if (ids.Length == 0) return Answer("No matching Gmail item. Try a different sender or subject.");
                    if (ids.Length > 1 && !latest)
                        return Answer("More than one item matched. Specify the subject, Gmail ID or ask for the latest match.");
                    plan = plan with { Id = ids[0] };
                }
                if (plan.IsDraft)
                {
                    var draft = await Draft(account, plan.Id, ct);
                    target = $"Draft · {draft.Header("Subject")} · {draft.Header("To")}";
                    if (plan.Action == "readDraft") return Answer(target + "\n\n" + Clip(draft.Text));
                    if (plan.Action == "updateDraft" && (draft.Attachments.Count > 0 || draft.Header("Bcc").Length > 0))
                        return Answer("This draft has attachments or hidden recipients. Edit it in Gmail to preserve them.");
                    draftVersion = draft.Id;
                    thread = draft.ThreadId;
                    cc = draft.Header("Cc");
                    if (!string.IsNullOrEmpty(cc)) target += $" · CC {cc}";
                    if (draft.Header("Bcc").Length > 0) target += $" · BCC {draft.Header("Bcc")}";
                    if (draft.Attachments.Count > 0) target += $" · {draft.Attachments.Count} attachments";
                    plan = plan.Action == "updateDraft"
                        ? plan with { To = plan.To ?? draft.Header("To"), Subject = plan.Subject ?? draft.Header("Subject"), Body = plan.Body ?? draft.Text }
                        : plan with { To = draft.Header("To"), Subject = draft.Header("Subject"), Body = draft.Text };
                }
                else
                {
                    var msg = await svc.Fetch(User, account, plan.Id, ct);
                    target = $"{msg.Header("Subject")} · {msg.Header("From")} · {msg.Date:u}";
                    if (plan.Action == "readMessage") return Answer(target + "\n\n" + Clip(msg.Text));
                    if (plan.IsReply)
                    {
                        var recipient = string.IsNullOrWhiteSpace(msg.Header("Reply-To")) ? msg.Header("From") : msg.Header("Reply-To");
                        if (plan.Action == "replyAll")
                            target += $" · Also replying to original To and Cc recipients except yourself ({msg.Header("To")} {msg.Header("Cc")})";
                        plan = plan with { To = recipient, Subject = GmailServices.ReplyHeaders(msg).Item3 };
                    }
                    if (plan.Action == "forward")
                    {
                        if (plan.Attachments && !Regex.IsMatch(question, @"\b(attachments?|files?)\b", RegexOptions.IgnoreCase))
                            plan = plan with { Attachments = false };
                        target += plan.Attachments ? " · Include eligible attachments" : " · Without attachments";
                    }
                }
            }

            if (plan.Action is "createLabel" or "renameLabel" or "deleteLabel" or "applyLabel" or "removeLabel" or "createFilter")
            {
                if (string.IsNullOrWhiteSpace(plan.Name)) return Answer("Which label or filter action should I use?");
                if (plan.Action != "createLabel" && !(plan.Action == "createFilter" && plan.Name is "archive" or "read" or "star"))
                {
                    RequireChat(auth, GmailPermission.Read);
                    labelId = await UserLabelId(account, plan.Name, ct);
                    if (labelId == null) return Answer("I couldn't find that custom label. Ask me to list Gmail labels.");
                    if (plan.Action == "createFilter") RequireChat(auth, GmailPermission.ApplyLabels);
                }
                target = string.Join(" · ", new[] { target, plan.Action == "createFilter" ? plan.Query : null, plan.Name, plan.NewName }.Where(x => !string.IsNullOrWhiteSpace(x)));
            }
            if (plan.Action == "deleteFilter")
            {
                if (string.IsNullOrWhiteSpace(plan.Id)) return Answer("Specify the filter ID from “list Gmail filters”.");
                target = "Filter " + plan.Id;
            }
            if (plan.Action == "language") target = plan.Name ?? "";
            if (plan.Action is "send" or "createDraft" && string.IsNullOrWhiteSpace(plan.To) && !string.IsNullOrWhiteSpace(plan.Query))
            {
                var ids = await MatchingIds(auth, plan, 2, ct);
                if (ids.Length > 0)
                {
                    var msg = await svc.Fetch(User, account, ids[0], ct);
                    var from = msg.Header("From");
                    if (MimeKit.MailboxAddress.TryParse(from, out var sender))
                    {
                        plan = plan with { To = sender.Address };
                        target = "Suggested from " + msg.Header("Subject");
                    }
                }
                direct = false; // Inferred recipients must be checked, even when the search returned one message.
            }
            var needsFiles = (plan.IsCompose || plan.Action is "reply" or "replyAll") &&
                (plan.Attachments || Regex.IsMatch(question, @"\b(attach|attaching|attachments?)\b", RegexOptions.IgnoreCase));
            if (needsFiles || response.GuardrailFlags.Contains("pii:card")) direct = false;
            var editTo = plan.IsCompose || plan.Action == "forward";
            var editSubject = plan.IsCompose || plan.Action == "vacationOn";
            var editBody = editSubject || plan.IsReply || plan.Action is "forward" or "signature";
            if (editTo && string.IsNullOrWhiteSpace(plan.To) || editSubject && string.IsNullOrWhiteSpace(plan.Subject)
                || editBody && plan.Action != "forward" && string.IsNullOrWhiteSpace(plan.Body)) direct = false;
            if (plan.Action == "replyAll" && !Regex.IsMatch(question, @"\breply\s+(?:to\s+)?all\b", RegexOptions.IgnoreCase)) direct = false;
            if (accountId == null && await Db.GetCollection<IntegrationConnection>("integrationConnections")
                .CountDocumentsAsync(c => c.UserId == User && c.IntegrationKey == "gmail" && c.Status == ConnectionStatus.Connected, cancellationToken: ct) > 1)
                direct = false;
            var review = new GmailReview(Guid.NewGuid(), plan.Action, plan.Label, email, target,
                editTo || plan.IsReply || plan.IsDraft ? plan.To : null, editSubject || plan.IsReply || plan.IsDraft ? plan.Subject : null,
                editBody || plan.IsDraft ? plan.Body : null, editTo, editSubject, editBody, DateTime.UtcNow.AddMinutes(10), needsFiles);
            var op = new GmailOperation(User, conversation, account, plan, review, labelId, draftVersion, thread, cc);
            if (direct)
            {
                var result = await Execute(op, true, ct);
                return Answer(result.Text);
            }
            reviews.Add(op);
            return Answer("Review this Gmail action. Nothing has changed yet.", review);
        }
        catch (GmailIntegrationException ex) { return Answer(ex.Message + (ex.Code == "scope_upgrade_required" ? " " + Security : "")); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or FormatException)
        {
            return Answer("Gmail didn't confirm the request. Check the mailbox before retrying.");
        }
    }

    private static string Clip(string s) => s.Length <= 5000 ? s : s[..5000] + "\n…";
    private async Task<string[]> MatchingIds(GmailAuthorized auth, GmailChatPlan p, int max, CancellationToken ct)
    {
        RequireChat(auth, GmailPermission.Read);
        RequireChat(auth, GmailPermission.Search);
        var collection = p.IsDraft || p.Action == "listDrafts" ? "drafts" : "messages";
        var url = $"users/me/{collection}?maxResults={max}&q={Uri.EscapeDataString(p.Query ?? "")}";
        if (collection == "messages" && (p.Action is "untrash" or "permanentDelete" || p.Query?.Contains("in:trash") == true))
            url += "&includeSpamTrash=true";
        using var list = await svc.Api(User, auth.Connection.Id, url, ct: ct);
        return list.RootElement.TryGetProperty(collection, out var items)
            ? items.EnumerateArray().Take(max).Select(m => m.GetProperty("id").GetString()!).ToArray() : [];
    }

    private async Task<GmailFetched> Draft(string account, string id, CancellationToken ct)
    {
        using var doc = await svc.Api(User, account, $"users/me/drafts/{Uri.EscapeDataString(id)}?format=full", ct: ct);
        return GmailMessageParser.Parse(doc.RootElement.GetProperty("message"));
    }

    private async Task<string> Search(GmailAuthorized auth, GmailChatPlan plan, CancellationToken ct)
    {
        var ids = await MatchingIds(auth, plan, 8, ct);
        if (ids.Length == 0) return "No matching Gmail items.";
        var rows = new List<string>();
        foreach (var id in ids)
        {
            var draft = plan.Action == "listDrafts";
            var m = draft ? await Draft(auth.Connection.Id, id, ct) : await svc.Fetch(User, auth.Connection.Id, id, ct);
            rows.Add($"- {m.Header("Subject")} · {m.Header(draft ? "To" : "From")} · ID {id}");
        }
        return string.Join("\n", rows);
    }

    private async Task<string?> UserLabelId(string account, string name, CancellationToken ct)
    {
        using var doc = await svc.Api(User, account, "users/me/labels", ct: ct);
        return doc.RootElement.GetProperty("labels").EnumerateArray().Where(x => x.GetProperty("type").GetString() == "user"
            && string.Equals(x.GetProperty("name").GetString(), name, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.GetProperty("id").GetString()).FirstOrDefault();
    }

    private async Task<string> ListSettings(string account, string action, CancellationToken ct)
    {
        bool labels = action == "listLabels";
        using var doc = await svc.Api(User, account, labels ? "users/me/labels" : "users/me/settings/filters", ct: ct);
        if (!doc.RootElement.TryGetProperty(labels ? "labels" : "filter", out var items) || items.GetArrayLength() == 0) return "No Gmail items found.";
        return Clip(string.Join("\n", items.EnumerateArray().Select(x => labels ? "- " + x.GetProperty("name").GetString()
            : $"- ID {x.GetProperty("id")} · {x.GetProperty("criteria")} → {x.GetProperty("action")}")));
    }

    public async Task<IResult> Decide(Guid id, GmailDecision decision, CancellationToken ct)
    {
        var op = reviews.Take(id, User);
        if (op == null || !await Db.GetCollection<AssistantConversationDoc>("assistantConversations")
            .Find(c => c.UserId == User && c.Id == op.Conversation).AnyAsync(ct))
            return Results.Problem(statusCode: 409, title: "This review is no longer available. Ask again.");
        var text = "Cancelled. Gmail was unchanged.";
        if (decision.Confirm)
        {
            if (!(await PrivacyStore.GetAsync(Db, User, ct)).AllowProviderDataSharing)
                return Results.Problem(statusCode: 403, title: "AI access has been turned off.");
            if (op.Review.NeedsFiles && decision.Attachments is not { Count: > 0 })
                return Results.Problem(statusCode: 400, title: "No attachments were selected.");
            var p = op.Plan with
            {
                To = op.Review.EditTo ? decision.To ?? op.Plan.To : op.Plan.To,
                Subject = op.Review.EditSubject ? decision.Subject ?? op.Plan.Subject : op.Plan.Subject,
                Body = op.Review.EditBody ? decision.Body ?? op.Plan.Body : op.Plan.Body
            };
            try
            {
                var outcome = await Execute(op with { Plan = p, Files = decision.Attachments }, false, ct);
                if (!outcome.Ok) return Results.Problem(statusCode: 409, title: outcome.Text);
                text = outcome.Text;
            }
            catch (GmailIntegrationException ex) { return Results.Problem(statusCode: ex.StatusCode, title: ex.Message); }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException)
            {
                return Results.Problem(statusCode: 502, title: "Gmail didn't confirm the request. Check the mailbox before retrying.");
            }
        }
        await Db.GetCollection<AssistantMessageDoc>("assistantMessages").UpdateOneAsync(m => m.Id == id.ToString() && m.UserId == User,
            Builders<AssistantMessageDoc>.Update.Set(m => m.Content, text), cancellationToken: ct);
        return Results.Ok(new { reply = text });
    }

    private async Task<(bool Ok, string Text)> Execute(GmailOperation op, bool direct, CancellationToken ct)
    {
        var p = op.Plan;
        var a = op.AccountId;
        var auth = await Authorize(a, p, ct);
        if (auth.Account.Email != op.Review.Account || (direct && auth.Config.Permissions.ChatMode != "Direct"))
            return (false, "Gmail access changed. Ask again.");
        if (p.IsDraft && (await Draft(a, p.Id!, ct)).Id != op.DraftVersion)
            return (false, "This draft changed. Open it again before continuing.");
        if (op.LabelId != null)
        {
            RequireChat(auth, GmailPermission.Read);
            if (p.Action == "createFilter") RequireChat(auth, GmailPermission.ApplyLabels);
            if (await UserLabelId(a, p.Name!, ct) != op.LabelId) return (false, "This label changed. Ask again.");
        }
        var id = p.Id!;
        var compose = new ComposeRequest(p.To, op.Cc, p.Subject, p.Body, op.Thread, op.Files);
        var filter = new FilterRequest(null, null, null, p.Query, null, op.LabelId is null ? null : [op.LabelId], null,
            p.Name == "archive", p.Name == "read", p.Name == "star", null);
        var result = await (p.Action switch
        {
            "send" => G.SendMessageAsync(new(p.To, p.Subject, p.Body, op.Files), Db, who, protector, config, clients, logs, ct, a),
            "reply" or "replyAll" or "replyDraft" => G.ReplyMessageAsync(id, a, new(p.Body, p.Action == "replyAll", p.Action != "replyDraft", op.Files), svc, pipe, who, ct),
            "forward" => G.ForwardMessageAsync(id, a, new(p.To, p.Body, p.Attachments, op.Files), svc, who, ct),
            "createDraft" => G.CreateDraftAsync(a, compose, svc, who, ct),
            "updateDraft" => G.UpdateDraftAsync(id, a, compose, svc, who, ct),
            "deleteDraft" => G.DeleteDraftAsync(id, a, svc, who, ct),
            "sendDraft" => G.SendDraftAsync(id, a, svc, who, ct),
            "permanentDelete" => G.DeleteMessageAsync(id, a, true, svc, who, ct),
            "createLabel" => G.CreateLabelAsync(a, new(p.Name), svc, who, ct),
            "renameLabel" => G.RenameLabelAsync(op.LabelId!, a, new(p.NewName), svc, who, ct),
            "deleteLabel" => G.DeleteLabelAsync(op.LabelId!, a, svc, who, ct),
            "applyLabel" => G.SetMessageLabelsAsync(id, a, new([op.LabelId!], null), svc, who, ct),
            "removeLabel" => G.SetMessageLabelsAsync(id, a, new(null, [op.LabelId!]), svc, who, ct),
            "createFilter" => G.CreateFilterAsync(a, filter, svc, pipe, who, ct),
            "deleteFilter" => G.DeleteFilterAsync(id, a, svc, who, ct),
            "vacationOn" or "vacationOff" => G.SetVacationAsync(a, new(p.Action == "vacationOn", p.Subject, p.Body, null, null, false, false), svc, who, ct),
            "language" => G.SetLanguageAsync(a, new(p.Name), svc, who, ct),
            "signature" => G.SetSendAsAsync(auth.Account.Email, a, new(null, p.Body), svc, who, ct),
            "trash" or "untrash" or "archive" or "unarchive" or "star" or "unstar" or "read" or "unread" or "important" or "unimportant"
                => G.ChangeMessageAsync(id, p.Action, a, svc, who, ct),
            _ => throw new GmailIntegrationException(400, "Unsupported Gmail action.")
        });
        var ok = result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 };
        await svc.Audit(User, a, "chat." + p.Action, p.Id, "Assistant", ok ? "Success" : "Failed",
            approval: direct ? "Direct" : "Approved", ct: ct);
        if (!ok)
        {
            var problem = (result as IValueHttpResult)?.Value as ProblemDetails;
            var error = (problem as HttpValidationProblemDetails)?.Errors.Values.SelectMany(x => x).FirstOrDefault();
            return (false, error ?? problem?.Title ?? "Gmail didn't confirm the request. Check the mailbox before retrying.");
        }
        if (p.Sends)
        {
            var attachments = "";
            if (p.Action == "forward" && p.Attachments && result is IValueHttpResult value)
            {
                var sent = JsonSerializer.SerializeToElement(value.Value);
                attachments = $" Included {sent.GetProperty("attachmentCount")} attachments. Skipped {sent.GetProperty("skipped").GetArrayLength()}.";
            }
            return (true, $"Sent from {auth.Account.Email} to {p.To}.{attachments}");
        }
        return (true, $"{p.Label} completed for {auth.Account.Email}. {op.Review.Target}".Trim());
    }
}
