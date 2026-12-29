# Testing

## Automated checks

Use the same disposable MongoDB instance as the other API tests at `localhost:27017`
(database `daksh-test`). Run from the repository root with dependencies installed.

```bash
dotnet test tests/api/Daksh.Api.Tests --filter "FullyQualifiedName~Gmail"
(cd apps/web && npm test -- Gmail Calendar GoogleWorkspace)
(cd apps/web && npm run typecheck)
```

`GmailOAuthFlowTests` hosts the API in process and handles Google requests in memory.
It uses synthetic mail and two test identities. It checks consent cancellation, single-use state,
PKCE, incomplete grants, encrypted token storage, refresh and per-user access. It also exercises
drafts, sends, replies, forwarding, permission checks, skipped sync and disconnect.
The browser tests cover the consent choice, popup origin and source, draft saving,
threaded replies, forwarding and cancellation of permanent deletion.
No Google credentials or real mailbox are needed.

`GmailChatTests` uses synthetic plans and a fake Google service. It exercises authenticated direct and reviewed requests,
edited recipients and bodies, cancellation, replay protection, denied chat actions, cross-user access, ambiguous searches,
mailbox actions, settings and privacy. The web tests cover the mailbox selector, review card and per-account controls.
The AI project tests check history redaction. These tests do not establish live model accuracy or Google delivery.

## Optional manual test

After the [Google setup](google-cloud-setup.md), use only a dedicated
test mailbox with fictional messages. This is separate from offline verification.

1. Cancel consent once. Check that no account is newly connected. Repeat with full access if desired.
2. In **Gmail settings → Accounts**, test the connection. Check the granted scopes in **Security**.
3. Search for a fictional subject and open the message. Save a new draft addressed to the test mailbox.
   Confirm it appears in Drafts without sending. Star and unstar a test message.
4. Stop syncing and verify that **Sync now** is disabled. Deny reading in **Security**, save and reload.
   Check that the inbox and message details are blocked. Restore permissions when done.
5. Use **Accounts → Disconnect**. Confirm the account disappears. No permanent deletion is needed.

These checks do not establish production verification, live Google consent, public push delivery, or
the behavior of every rule and background job.
