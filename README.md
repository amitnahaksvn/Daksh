# Daksh

Daksh is a personal AI operator platform: an assistant that manages conversations, tasks, reminders, email and calendar,
under the user's control. This monorepo holds every component.

| Component | Path | Tech |
|-----------|------|------|
| Web | `apps/web` | Next.js, TypeScript |
| Mobile (iOS/Android) | `apps/mobile` | Flutter |
| Desktop (Windows/macOS) | `apps/desktop` | Electron (the web app in a native window) |
| API | `services/api` | ASP.NET Core, .NET 10 (LTS) |
| Worker | `services/worker` | .NET Worker Service |
| AI core (LLM/RAG/ML orchestration) | `services/ai` | .NET, Microsoft.Extensions.AI |
| Integrations (adapters) | `services/integrations` | .NET |
| Shared domain/data | `services/shared` | MongoDB.Driver, MongoDB Atlas |

Tests live in `tests/` (plus colocated web/mobile unit tests), infrastructure in `infrastructure/`, docs in `docs/`.

> The legacy `GET /api/v1/integrations` endpoint reports mock adapters. Configured connectors can use real accounts.
> See the [API guide](docs/API.md) for connector routes and the access each one needs.
> The Daksh Master Prompt is **not** in this repository yet; see `docs/REQUIREMENTS_TRACKER.md`.

## Prerequisites

.NET SDK 10, Node.js 22+, Flutter stable (mobile only). MongoDB is a remote Atlas cluster -- nothing to install locally.

## Quick start

For [Gmail in chat](docs/providers/gmail/README.md#gmail-in-chat), connect a mailbox and choose which actions to allow in Gmail Security. Review is the default for changes. See [Google setup](docs/SETUP.md#gmail) for full access.

Try the [Swiggy Instamart workspace](docs/providers/instamart/README.md) for offline grocery search, chat, cart editing and simulated checkout. Optional [hosted sign-in](docs/providers/instamart/README.md#oracle-api-vm) uses the Oracle API VM configuration.

```bash
cp .env.example .env   # fill in MONGO_CONNECTION_STRING / MONGO_DATABASE
./scripts/dev.sh                      # API on http://localhost:5080
dotnet run --project services/worker/Daksh.Worker   # in another terminal
cd apps/web && cp .env.example .env.local && npm ci && npm run dev    # http://localhost:3000
cd apps/mobile && flutter run --dart-define=API_URL=http://10.0.2.2:5080 --dart-define=DEV_USER=dev-user
./scripts/test.sh                     # all tests
```

Full outstanding-work checklist: [docs/ROADMAP.md](docs/ROADMAP.md). Next steps are listed in [docs/REQUIREMENTS_TRACKER.md](docs/REQUIREMENTS_TRACKER.md#next-actions).

Docs: [Architecture](docs/ARCHITECTURE.md) · [AI architecture](docs/AI_ARCHITECTURE.md) · [Setup](docs/SETUP.md) ·
[API](docs/API.md) · [Mobile platform limits](docs/MOBILE_PLATFORM_LIMITS.md) · [Requirements](docs/REQUIREMENTS_TRACKER.md)
