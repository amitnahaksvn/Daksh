# Setup

## Prerequisites
.NET SDK 10 (`global.json` pins the feature band), Node.js 22+, Docker, Flutter stable (mobile). Copy `.env.example` to `.env`.

## Database
MongoDB (a remote Atlas cluster) -- nothing to run locally. Set `MONGO_CONNECTION_STRING` and `MONGO_DATABASE`
in `.env`; `scripts/dev.sh` loads them into `Mongo__ConnectionString`/`Mongo__Database` for the API process.
See `docs/POSTGRES_LEGACY.md` for the retired PostgreSQL/EF Core setup this replaced.

## API
`./scripts/dev.sh` -> http://localhost:5080. Health: `/health/live`, `/health/ready`. OpenAPI: `/openapi/v1.json` (non-production).
Auth: `Auth__Mode=Development` (local only) or `Jwt` with `Auth__Authority`/`Auth__Audience`.
Clients may send `X-Dev-User: <name>` in Development to act as different users.

## Instamart

The [Instamart instructions](providers/instamart/README.md) cover the offline demo in Development, optional Swiggy sign-in and callback URLs. Hosted access is off by default. See [Oracle API VM settings](providers/instamart/README.md#oracle-api-vm).

## Gmail

Configure one Google web client per environment in the API. Each signed-in user can then choose
**Connect Gmail** and grant access to their own Google account. Basic access requests read and send.
[Full Gmail access](providers/gmail/oauth-and-scopes.md) is optional. Calendar requests its own scope.

Enable the Gmail API and register the exact callback in [Google Cloud](providers/gmail/google-cloud-setup.md).
Use .NET user secrets in development or inject these settings through the server's secret configuration.

| API environment variable | Value |
| --- | --- |
| `Gmail__OAuth__ClientId` | Google web client ID |
| `Gmail__OAuth__ClientSecret` | Matching client secret, kept on the server |
| `Gmail__OAuth__RedirectUri` | API callback, defaults to `http://localhost:5080/api/integrations/gmail/callback` |
| `Gmail__OAuth__FrontendUrl` | Browser return page, defaults to `http://localhost:3000/apps/gmail` |

Use HTTPS URLs outside local development. Provide persistent `Security:Encryption:Keys` for token
encryption. Keep secrets out of Git, command history and browser bundles. Google may require
verification before additional users can connect.

## Worker
`dotnet run --project services/worker/Daksh.Worker` (needs `Mongo__ConnectionString`/`Mongo__Database` set in its environment).

## Web
```bash
cd apps/web && cp .env.example .env.local && npm ci
npm run dev        # http://localhost:3000
npm run lint && npm run typecheck && npm test && npm run build
```

## Mobile
```bash
cd apps/mobile && flutter pub get
flutter analyze && flutter test
flutter run --dart-define=API_URL=http://10.0.2.2:5080 --dart-define=DEV_USER=dev-user   # Android emulator; iOS simulator: http://localhost:5080
```
iOS builds need macOS + Xcode. Flutter is not run in Docker.

## Tests
`./scripts/test.sh`, or `dotnet test Daksh.sln`.
`./scripts/validate.sh` checks for committed secrets and config validity.
