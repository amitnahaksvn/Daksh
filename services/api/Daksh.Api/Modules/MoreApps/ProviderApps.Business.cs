using System.Text.RegularExpressions;

namespace Daksh.Api.Modules;

// WhatsApp Business (Meta's WhatsApp Business Platform, "Cloud API"): a business number you own, not your personal WhatsApp.
// The Cloud API cannot list conversations (messages only arrive by webhook), so this app shows the number's health, profile and
// message templates, and sends template and free-text messages.

public static partial class ProviderApps
{
    private const string WabaApi = "https://graph.facebook.com/v21.0/";
    private static readonly Regex WabaId = new(@"^\d{5,20}$", RegexOptions.Compiled);
    private static readonly Regex WabaTemplate = new(@"^[a-z0-9_]{1,512}/[A-Za-z_]{2,10}$", RegexOptions.Compiled);

    /// <summary>The phone number in international form, digits only ("+91 98765-43210" becomes "919876543210").</summary>
    public static string WabaPhone(string raw)
    {
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (digits.Length is < 8 or > 15) throw new AppException(400, "Enter the number with its country code, for example +91 98765 43210.");
        return digits;
    }

    private static string WabaPhoneId(ProviderCtx c) => WabaId.IsMatch(c.Cred["phoneNumberId"]) ? c.Cred["phoneNumberId"] : throw new AppException(400, "The phone number ID must be a number. Copy it again from Meta.");
    private static string WabaAccountId(ProviderCtx c) => WabaId.IsMatch(c.Cred["wabaId"]) ? c.Cred["wabaId"] : throw new AppException(400, "The WhatsApp Business Account ID must be a number. Copy it again from Meta.");

    private static ProviderApp WhatsAppBusiness() => new()
    {
        Key = "whatsapp-business", Name = "WhatsApp Business", Icon = "SiWhatsapp", Color = "#128C7E", Account = "Your WhatsApp Business number (Cloud API)",
        ConnectTitle = "Connect WhatsApp Business", ConnectLabel = "Connect WhatsApp Business",
        ConnectBlurb = "Enter the details of your WhatsApp Business number from Meta (developers.facebook.com → your app → WhatsApp → API setup). Daksha shows its status and templates and can send messages.",
        WriteLabel = "Allow Daksh to send messages", WriteHint = "Full access lets Daksha send approved template messages and replies (free text only within 24 hours of the customer's last message) and update the business profile.",
        Auth = AuthKind.Credentials, WriteNeedsSignIn = false, SetupDoc = "Amit.md#whatsapp-business",
        Ask = Rx("whatsapp business|business whatsapp|whatsapp templates?|whatsapp cloud"),
        Setup = ["Nothing to set on the server. Each business creates a Meta app with the **WhatsApp** product, then copies three things into Daksha: a **permanent access token** (Business Settings → System users → generate a token with `whatsapp_business_messaging` and `whatsapp_business_management`), the **Phone number ID** and the **WhatsApp Business Account ID** (both shown on the app's WhatsApp → API setup page)."],
        Notes = "This is the WhatsApp Business Platform for a business number. It is separate from the WhatsApp app you connect with a QR code. Meta only delivers incoming messages by webhook, so incoming chats are not listed here; Daksha shows the number, its profile and templates, and sends messages. Marketing and notification messages must use an approved template.",
        Credentials = new()
        {
            Fields = [F("accessToken", "Access token", "secret"), F("phoneNumberId", "Phone number ID", placeholder: "1090000000000000"), F("wabaId", "WhatsApp Business Account ID", placeholder: "1020000000000000")],
            Probe = async c =>
            {
                c.Token = c.Cred["accessToken"]; WabaAccountId(c);
                using var d = await c.GetAsync(WabaApi + WabaPhoneId(c) + "?fields=display_phone_number,verified_name");
                return new ProfileInfo(WabaPhoneId(c), $"{J.S(d.RootElement, "verified_name") ?? "WhatsApp Business"} ({J.S(d.RootElement, "display_phone_number")})");
            },
        },
        Views =
        [
            new ViewSpec { Id = "number", Label = "Number and quality", Dashboard = true, Load = async (c, _) =>
                { c.Token = c.Cred["accessToken"]; using var d = await c.GetAsync(WabaApi + WabaPhoneId(c) + "?fields=display_phone_number,verified_name,quality_rating,messaging_limit_tier,code_verification_status,name_status,platform_type");
                  var r = d.RootElement;
                  return [new AppItem("number", J.S(r, "verified_name") ?? "Business number", $"{J.S(r, "display_phone_number")} · quality {(J.S(r, "quality_rating") ?? "unknown").ToLowerInvariant()}",
                      null, J.S(r, "messaging_limit_tier") is { Length: > 0 } t ? t.Replace("TIER_", "limit ").Replace('_', ' ').ToLowerInvariant() : null, null, null, $"Name review: {J.S(r, "name_status") ?? "unknown"}. Number: {J.S(r, "code_verification_status") ?? "unknown"}. Platform: {J.S(r, "platform_type") ?? "unknown"}.")]; } },
            new ViewSpec { Id = "profile", Label = "Business profile", Load = async (c, _) =>
                { c.Token = c.Cred["accessToken"]; using var d = await c.GetAsync(WabaApi + WabaPhoneId(c) + "/whatsapp_business_profile?fields=about,address,description,email,websites,vertical");
                  var p = J.Arr(d.RootElement, "data").FirstOrDefault();
                  if (p.ValueKind != System.Text.Json.JsonValueKind.Object) return [];
                  return new List<AppItem>
                  {
                      new("about", "About", J.S(p, "about") ?? "(empty)"), new("description", "Description", J.Clip(J.S(p, "description"), 200) is { Length: > 0 } s ? s : "(empty)"),
                      new("email", "Email", J.S(p, "email") ?? "(empty)"), new("address", "Address", J.S(p, "address") ?? "(empty)"),
                      new("websites", "Websites", string.Join(", ", J.Arr(p, "websites").Select(w => w.GetString())) is { Length: > 0 } w2 ? w2 : "(none)"), new("vertical", "Industry", J.S(p, "vertical") ?? "(not set)"),
                  }; } },
            new ViewSpec { Id = "templates", Label = "Message templates", Dashboard = true, Empty = "No templates yet. Create them in WhatsApp Manager and wait for Meta to approve them.", Load = async (c, _) =>
                { c.Token = c.Cred["accessToken"]; using var d = await c.GetAsync(WabaApi + WabaAccountId(c) + "/message_templates?fields=name,status,category,language&limit=100");
                  return J.Items(d.RootElement, "data", t => new AppItem($"{J.S(t, "name")}/{J.S(t, "language")}", J.S(t, "name") ?? "Template", $"{(J.S(t, "category") ?? "").ToLowerInvariant()} · {J.S(t, "language")}", null, J.S(t, "status")?.ToLowerInvariant()), 100); } },
            new ViewSpec { Id = "approved", Label = "Approved templates", Load = async (c, _) =>
                { c.Token = c.Cred["accessToken"]; using var d = await c.GetAsync(WabaApi + WabaAccountId(c) + "/message_templates?fields=name,status,category,language&status=APPROVED&limit=100");
                  return J.Items(d.RootElement, "data", t => new AppItem($"{J.S(t, "name")}/{J.S(t, "language")}", $"{J.S(t, "name")} ({J.S(t, "language")})"), 100); } },
            new ViewSpec { Id = "numbers", Label = "All numbers on the account", Load = async (c, _) =>
                { c.Token = c.Cred["accessToken"]; using var d = await c.GetAsync(WabaApi + WabaAccountId(c) + "/phone_numbers?fields=display_phone_number,verified_name,quality_rating&limit=50");
                  return J.Items(d.RootElement, "data", n => new AppItem(J.S(n, "id") ?? "", J.S(n, "display_phone_number") ?? "Number", J.S(n, "verified_name"), null, J.S(n, "quality_rating")?.ToLowerInvariant()), 50); } },
        ],
        Actions =
        [
            new ActionSpec { Id = "template", Label = "Send a template message", Hint = "Works any time, including to people who have not written to you in the last 24 hours. Add the template's variables in order, separated by | .",
                Inputs = [F("to", "Phone number", placeholder: "+91 98765 43210"), new("template", "Template", "select-view", null, true, null, "approved"), F("variables", "Variables", placeholder: "Asha | Order 1042", required: false)],
                Run = async (c, i) =>
                {
                    if (!WabaTemplate.IsMatch(i["template"])) throw new AppException(400, "Choose an approved template.");
                    var (name, lang) = (i["template"].Split('/')[0], i["template"].Split('/')[1]);
                    var vars = i["variables"].Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Take(20).Select(v => new { type = "text", text = v }).ToArray();
                    c.Token = c.Cred["accessToken"];
                    using var _ = await c.PostAsync(WabaApi + WabaPhoneId(c) + "/messages", new { messaging_product = "whatsapp", to = WabaPhone(i["to"]), type = "template",
                        template = new { name, language = new { code = lang }, components = vars.Length == 0 ? Array.Empty<object>() : new object[] { new { type = "body", parameters = vars } } } });
                    return new ActionResult("Template sent.");
                } },
            new ActionSpec { Id = "text", Label = "Send a message", Hint = "Free text only works if the person wrote to you in the last 24 hours. Otherwise send a template.",
                Inputs = [F("to", "Phone number", placeholder: "+91 98765 43210"), F("body", "Message", "textarea")],
                Run = async (c, i) =>
                {
                    if (i["body"].Length > 4096) throw new AppException(400, "WhatsApp messages can be at most 4,096 characters.");
                    c.Token = c.Cred["accessToken"];
                    using var _ = await c.PostAsync(WabaApi + WabaPhoneId(c) + "/messages", new { messaging_product = "whatsapp", to = WabaPhone(i["to"]), type = "text", text = new { preview_url = false, body = i["body"] } });
                    return new ActionResult("Sent.");
                } },
            new ActionSpec { Id = "profile", Label = "Update the business profile", Hint = "Only the fields you fill in are changed.",
                Inputs = [F("about", "About", placeholder: "Short line shown under your name", required: false), F("description", "Description", "textarea", required: false), F("email", "Email", required: false), F("website", "Website", placeholder: "https://example.com", required: false)],
                Run = async (c, i) =>
                {
                    var body = new Dictionary<string, object> { ["messaging_product"] = "whatsapp" };
                    if (i["about"].Length > 0) body["about"] = i["about"].Length <= 139 ? i["about"] : throw new AppException(400, "About can be at most 139 characters.");
                    if (i["description"].Length > 0) body["description"] = i["description"].Length <= 512 ? i["description"] : throw new AppException(400, "The description can be at most 512 characters.");
                    if (i["email"].Length > 0) body["email"] = i["email"];
                    if (i["website"].Length > 0) body["websites"] = new[] { Uri.TryCreate(i["website"], UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? u.ToString() : throw new AppException(400, "The website must start with https://") };
                    if (body.Count == 1) throw new AppException(400, "Fill in at least one field.");
                    c.Token = c.Cred["accessToken"];
                    using var _ = await c.PostAsync(WabaApi + WabaPhoneId(c) + "/whatsapp_business_profile", body);
                    return new ActionResult("Profile updated.");
                } },
        ],
    };
}
