# Swiggy Instamart in Daksh

The [web workspace](../../../apps/web/src/components/InstamartWorkspace.tsx) is available under **Apps → Swiggy Instamart** on a local server or a [configured Oracle API VM](#oracle-api-vm). Local users can choose one mode at a time. The hosted workspace only offers Swiggy sign-in.

- **Start offline demo** uses fictional inventory, two addresses, sample prices and a per-user cart. Simulating checkout records a local receipt and empties the basket. No Swiggy login, payment, order, external AI provider or shopping browser helper is involved.
- **Continue with Swiggy** opens the official consent page. If Swiggy grants access, searches, addresses, orders and cart edits use the user's real account. Check the final basket, fees and payment in Swiggy. Daksh cannot place a live order. Whether the cart carries over to a particular Swiggy app version needs live verification.

## Try the offline demo

Use the [API and web setup](../../SETUP.md) with a development database. Run the API in **Development** on `http://localhost:5080` and sign in to the web app at [localhost](http://localhost:3000/apps/swiggy-instamart). Both the browser and API must use loopback for the demo. No Swiggy account is required.

1. Start the demo. Choose **Home** and search for **Milk**. Pick a specific pack and add one more with **+**. Search for **Coffee** to see an unavailable product.
2. Change the delivery location. The existing cart remains intact and edits are blocked until you switch back. Use **Refresh shop** to re-read the active cart.
3. Select **Simulate checkout** and confirm. Check **Recent orders** for the demo receipt. **End demo** deletes the demo connection, basket and receipts. Assistant conversations are stored separately and can be deleted from chat history.

### Ask Daksh

In the Assistant, send each of these messages in the same conversation. You can also use an already configured local WhatsApp self-chat or Telegram Saved Messages. The demo works without either bridge.

```text
Add milk and eggs to my Instamart cart
Instamart address 1
Instamart add 1 x2
Instamart add 1
Instamart cart
Instamart orders
```

The demo returns a total of ₹192 for two 1 L cartons and one six-pack. Search options expire after five minutes. An explicit numbered choice is required for each pack. A plain shopping-list request still uses Lists. The API handles these commands without calling Gemini. It excludes both the requests and the responses from later Ask model history.

## Official connection

The API implements [delegated OAuth](https://mcp.swiggy.com/builders/docs/start/enterprise/delegated-auth/) with PKCE and public dynamic client registration. The optional `Instamart__ClientId` setting selects a previously registered public client. There is no shared end-user API key. Phone and OTP stay on Swiggy's site. Use the web origin shown for your profile and finish in the original tab.

| Profile | OAuth callback | Web origin |
| --- | --- | --- |
| Development | `http://localhost:5080/api/integrations/instamart/callback` | `http://localhost:3000` |

The login callback consumes a ten-minute single-use attempt and redirects with a short-lived ticket. Only the initiating Daksh user with the original tab state can redeem it. Access and rotating refresh tokens are protected server-side. Disconnect attempts Swiggy logout and deletes local credentials even if the remote service is unavailable. A failed logout is reported.

## Oracle API VM

Hosted access is disabled by default. Confirm [Swiggy onboarding](https://mcp.swiggy.com/builders/docs/operate/access/), the approved redirect URI, account capabilities and applicable costs before enabling it. The live path has only been tested against a simulated provider. The offline demo remains free and local.

The existing [API Compose service](../../../infrastructure/free-hosting/api/docker-compose.yml) loads `~/daksh/.env` at container creation. Use the [example](../../../infrastructure/free-hosting/api/.env.example) as a reference. Add these settings to the API VM's existing file, preserving the encryption keys and other credentials.

| Setting | Value |
| --- | --- |
| `Instamart__HostedEnabled` | Keep `false` until approved. Use `true` to enable hosted sign-in. |
| `Instamart__OAuth__RedirectUri` | Exact registered HTTPS URL, for example `https://api.example.com/api/integrations/instamart/callback`. The hostname must match the API host served by Caddy. |
| `Instamart__OAuth__FrontendUrl` | Full return URL, for example `https://qa.daksha.ampalab.com/apps/swiggy-instamart/`. Its origin must be in `Cors__AllowedOrigins__N` and match the web origin used to start login. |
| `Instamart__ClientId` | Public OAuth client ID if assigned. Leave empty for dynamic registration. |

The API hides the connector on other hosts or when either URL fails validation. Recreate the API container after an authorized configuration change. The web build needs only its existing public API URL. No Swiggy password, OTP, access token or refresh token belongs in the VM environment. Each user grants access separately. Daksh encrypts their credentials with the API's existing `Security__Encryption__ActiveKeyId` and corresponding key such as `Security__Encryption__Keys__k1`. Keep the old keys available to read existing connections.

Development uses loopback URLs even when hosted settings are present.

## API and storage

All paths below start with `/api/integrations/instamart`. They require a signed-in Daksh session except for the provider callback. See the [typed client](../../../apps/web/src/lib/instamart.ts) for request and response types.

| Route | Purpose |
| --- | --- |
| `GET /status`, `POST /demo`, `DELETE /connection` | Inspect connection and `demoAvailable`, start a local demo or disconnect |
| `POST /connect`, `GET /callback`, `POST /finish` | Start, receive and complete Swiggy sign-in |
| `GET /addresses`, `POST /search` | Saved addresses and pack-level search, including optional offset |
| `GET /cart`, `POST /cart` | Read the versioned cart or apply one edit |
| `POST /demo/checkout` | Simulate a purchase for the displayed demo revision |
| `GET /orders`, `GET /orders/{id}/status` | Latest ten orders and on-demand active delivery status |

[InstamartModule](../../../services/api/Daksh.Api/Modules/Instamart/InstamartModule.cs) reuses AppConnections and the MongoDB collections `appOAuthAttempts`, `appAccounts`, `integrationConnections` and `integrationCredentials`. The protected session contains either the demo basket and receipts or Swiggy tokens. No new migrations are required. Pending completions, chat selections and refresh/write locks are process-local. Run one API process. Restarting it during sign-in requires starting the sign-in again.

The [client](../../../services/api/Daksh.Api/Modules/Instamart/SwiggyClient.cs) sends only named [Instamart tools](https://mcp.swiggy.com/builders/docs/reference/instamart/) to the fixed HTTPS endpoint. It never sends arbitrary tool names from a model or browser. [Cart handling](../../../services/api/Daksh.Api/Modules/Instamart/InstamartStore.cs) checks the selected address, variant, price, stock and revision. Search adds a quantity. Existing cart edits set an absolute quantity. Swiggy's [update_cart](https://mcp.swiggy.com/builders/docs/reference/instamart/update_cart/) replaces all lines, so Daksh reads, merges and re-reads. An ambiguous write is checked without replaying it. The last removal needs explicit confirmation. A simultaneous edit in another Swiggy client between read and write is still possible.

## Verification

Use a disposable MongoDB on localhost port 27017 for the API tests. The fake HTTP provider exercises OAuth, token rotation, isolation, lost update responses and delivery status. No Swiggy account is needed.

```bash
dotnet test tests/api/Daksh.Api.Tests --filter 'FullyQualifiedName~Instamart|FullyQualifiedName~ApiEnvironmentTests'
(cd apps/web && npm test -- Instamart && npm run typecheck)
```
