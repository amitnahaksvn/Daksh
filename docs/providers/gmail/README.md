# Gmail integration

Daksha connects one or more Gmail accounts per user and offers a **Gmail control centre** inside the **Manage popup** (Apps → Gmail → Manage, or the gear in the mailbox) to
configure how it reads, understands, organises and acts on mail. Manage is the single place for every Gmail setting.
The mailbox supports saving new drafts, threaded replies, forwarding, explicit read/unread changes, starring, archive,
trash, restore and confirmed permanent deletion. See [setup](../../SETUP.md#gmail) and [offline tests](testing.md).

Flow: **connect → synchronise → understand → categorise → organise → assist → automate → monitor.**

| Area | Where |
|---|---|
| API | `services/api/Daksh.Api/Modules/GmailIntegrationModule.cs` (OAuth, list/read/send, settings) and `Modules/Gmail/*` (everything else) |
| UI | `apps/web/src/components/GmailControlCentre.tsx`, `components/gmail-control/*`, `lib/gmailControl.ts` |
| Tests | `tests/api/Daksh.Api.Tests/GmailManagementTests.cs`, `GmailIntegrationTests.cs`, `GmailOAuthFlowTests.cs`; `GmailControlCentre.test.tsx`, `GmailManagePanel.test.tsx` |

Read next: [implementation-status.md](implementation-status.md) for what is and isn't done, [limitations.md](limitations.md) for what Gmail
or this repository cannot do, [google-cloud-setup.md](google-cloud-setup.md) to make it work against real Google.

Important honesty notes:
- Background classification runs locally. Chat can share eligible email content with the configured provider when the user opts in.
- Daksha's central automation engine and Tasks module are not yet rebuilt on MongoDB in this repository, so Gmail publishes
  events to an outbox collection and records tasks itself. See [automation.md](automation.md).
- The [automated tests](testing.md) use synthetic mail and a simulated Google API.

## Gmail in chat

Go to **Apps → Gmail → Manage → Security** and select the account. Under **Gmail in chat**, choose
**Review changes first** (default), **Run on request** or **Off**. Save changes. The **Send email** switch
also controls replies, forwards and sending saved drafts. Disabling it here leaves manual sending available.

**Enable all Gmail actions** selects direct mode and allows all listed connector operations, including
permanent deletion. It changes connector overrides as well as the chat preferences. Save before leaving
the page. If Google permissions are missing, use **Request full Gmail access** under **Google permissions granted**
and choose the same Google account. This is separate from background automation and sharing email text with AI.

Chat requires a configured model and general AI consent. For summaries using synced email content, enable
**Share Gmail content with the chat AI** and **AI intelligence** for that mailbox. You can still fetch
specific messages with Gmail commands while keeping mailbox content out of the model request.

Try these requests in Ask, selecting a mailbox first if several are connected.

- “List my Gmail drafts” or “Search Gmail for messages from the store.”
- “Create a Gmail draft to alex@example.test asking about delivery.” Then “Update the Gmail draft with subject Delivery to say …”
- “Send an email to alex@example.test asking for the tracking number.”
- “Reply to the latest email from the store thanking them.” You can also reply all, draft a reply or forward with attachments.
- “Archive the latest email from the store.” Other message actions include restoring to inbox, marking read or unread,
  starring, changing importance, applying or removing labels, trashing, restoring and explicitly deleting permanently.
- “Create a Gmail label called Receipts.” Labels can be listed, renamed and deleted. Filters support listing,
  creation with a Gmail query and one action, and deletion by ID. Chat also supports vacation responses, language and signature changes.

Use one action per request. Include the relevant address, subject or item ID in that request.
Direct mode can send real messages immediately. Inferred recipients, missing fields, local files and an unspecified
mailbox when several are connected still require review. Reviews expire after ten minutes or an API restart.
If delivery is uncertain, check Sent before asking again.
