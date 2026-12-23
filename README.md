# Work Management Starter

A .NET 10 and Angular 22 starter repository built around a small work management domain:
projects, work items, comments and notifications. It is meant to be cloned and extended, and to
show the engineering decisions behind it rather than a long feature list.

The backend is a modular monolith organised with Clean Architecture. Two of its modules can also run
as [microservices](docs/microservices.md). The frontend is a standalone Angular application using
Signals, RxJS and Angular Material. Optional [AI features](docs/assistant.md) use a model on your own
computer. Everything runs locally in Docker, without any paid account.

## Quick start

You need Docker with Compose v2, which Docker Desktop includes.

**1. Create `.env`** with random passwords and a signing key. On Windows, in PowerShell:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/new-env.ps1
```

On Linux and macOS:

```bash
sh scripts/new-env.sh
```

**2. Start everything.** The first time takes several minutes, because it downloads SQL Server and builds
the images:

```bash
docker compose up --build
```

**3. Open http://localhost:8080** and sign in with a demo account. The API has a page of its own, where you can
read about every endpoint and try it: http://localhost:8080/api/docs.

### Demo accounts

They all have the same password: the value of `SEED_DEFAULT_PASSWORD` in `.env`.

| Email | Role |
| --- | --- |
| admin@kestrel-logistics.test | Admin |
| dana.reyes@kestrel-logistics.test | Manager (owns WMS and PORTAL) |
| samir.okafor@kestrel-logistics.test | Manager (owns BILL) |
| lena.fischer@kestrel-logistics.test | Member |
| tomas.ruiz@kestrel-logistics.test | Member |

The company and people are fictional.

### Stopping

Press Ctrl+C, or run `docker compose down`. Your data stays. To delete it as well:

```bash
docker compose down --volumes
```

SQL Server keeps the password from its first start. If you replace `.env` later, delete the old data this
way first, or the application will not start.

## Other ways to run it

| Version | For | How |
| --- | --- | --- |
| Several copies of the API | Seeing a load balancer at work, and what happens when a copy stops | [docs/api.md](docs/api.md#several-copies-behind-a-load-balancer) |
| Microservices | Seeing the same application as three services with a message broker | [docs/microservices.md](docs/microservices.md) |
| Kubernetes | Running either version in a local cluster | [docs/kubernetes.md](docs/kubernetes.md) |
| API and client without containers | Changing the code | [Development](#development) |

For microservices, use both Compose files:

```bash
docker compose -f docker-compose.yml -f docker-compose.microservices.yml up --build
```

## AI features

They are off by default. With [Ollama](https://ollama.com) running on your computer and `AI_ENABLED=true`
in `.env`, the application can:

- show similar work items while you type the title of a new one, to prevent duplicates
- answer questions about a project from its work items and comments, with links to its sources

Everything else works the same without a model, and when the model stops. Both features were tested with a
small free model on a laptop. It answered the test questions correctly and refused those without an answer, but
it can still be wrong. [docs/assistant.md](docs/assistant.md) has the results, explains how it works, and shows
how to test another model.

## Technology stack

| Area | Choices |
| --- | --- |
| API | ASP.NET Core 10 (controllers), API versioning, OpenAPI with Swagger UI, ProblemDetails, rate limits shared through Redis, health checks |
| Data | Entity Framework Core 10, SQL Server 2025, migrations, row-version concurrency, vector search |
| Security | JWT access tokens signed with a key pair (ES256), rotating refresh tokens in HttpOnly cookies, ASP.NET Core Identity password hasher, role and resource authorization |
| Caching | In-memory or Redis behind one small interface, with fail-open behaviour |
| Messaging | Transactional outbox, idempotent subscribers, in-process transport or an Azure Service Bus topic |
| AI (optional) | Microsoft.Extensions.AI with any OpenAI-compatible server, such as Ollama |
| Frontend | Angular 22 (standalone, zoneless), Signals, RxJS, typed reactive forms, Angular Material, SCSS |
| Testing | xUnit v3, Testcontainers (SQL Server), WebApplicationFactory, Vitest |
| Observability | Structured logs, health checks, optional OpenTelemetry traces and metrics over OTLP |
| Delivery | Docker, Docker Compose, nginx as web server and load balancer, Kubernetes (Kustomize), GitHub Actions, Dependabot |

## Features

- Sign-in with short-lived access tokens and refresh token rotation with reuse detection.
- Administrator-provisioned accounts with three roles: Member, Manager and Admin.
- Projects with owners, archive and restore. Archiving cancels open work in one transaction.
- Work items with priorities, due dates, assignment and a five-state workflow
  (Open, InProgress, InReview, Completed, Cancelled) enforced by the domain model.
- Comments on work items, editable only by their author.
- Search, filtering, sorting and pagination on every list.
- Optimistic concurrency: stale edits get `409 Conflict` instead of silently overwriting.
- Audit columns (created and modified, by whom and when) on business entities.
- In-app notifications created asynchronously when work is assigned.
- A dashboard whose figures are all computed from current data.
- Optional: similar work items and questions about a project, answered by a local AI model.

Business rules worth knowing before changing the code:

- Completed and cancelled work items are read-only until reopened.
- Work cannot move to InProgress or InReview without an assignee.
- Project owners and administrators can assign anyone; other users can only pick up unassigned work.
- Archived projects accept no new or changed work items.
- A project with work in progress or in review cannot be archived.

## Architecture

```mermaid
flowchart LR
    Browser["Angular SPA"] -->|"/api (same origin)"| Api
    subgraph Backend["Starter.Api process"]
        subgraph Core["Core"]
            Api["Api: controllers, auth"] --> App["Application: services, rules, ports"]
            App --> Domain["Domain: entities, events"]
            Infra["Infrastructure: EF Core, Redis, outbox"] --> App
            Api --> Infra
        end
        subgraph Modules["Modules"]
            N["Notifications"]
            A["Assistant (optional)"]
        end
        Infra -->|messages| Modules
    end
    Core --> Sql[("SQL Server")]
    Core --> Redis[("Redis")]
    Modules --> Sql
    A -.-> Model["AI model"]
```

In the core, dependencies point inwards: Domain has no package references, Application depends only on
Domain and Microsoft.Extensions abstractions, Infrastructure implements Application's interfaces,
and Api composes everything. The modules know nothing of the core except the messages it sends, which is
why they can also run on their own. See [docs/architecture.md](docs/architecture.md).

## Project structure

```
src/
  Starter.Domain/          Entities, value objects, domain events and business rules
  Starter.Application/     Services, DTOs, validation, repository and infrastructure interfaces
  Starter.Infrastructure/  EF Core, migrations, repositories, caching, outbox, token issuing
  Starter.Api/             Controllers, authentication, startup
  Starter.Contracts/       The messages between the core and the modules
  Starter.Messaging/       Sending and receiving them, in process or over Service Bus
  Starter.ServiceDefaults/ Token checks, errors, rate limits, health and telemetry for every process
  Starter.Notifications/   Module: in-app notifications
  Starter.Assistant/       Module: optional AI features
  Starter.*.Service/       Run one module as a process of its own
tests/
  Starter.Domain.Tests/        Business rules, including every status transition
  Starter.Application.Tests/   Service workflows and authorization with in-memory fakes
  Starter.Modules.Tests/       The two modules with fakes
  Starter.IntegrationTests/    HTTP and database tests against SQL Server in a container
client/                    Angular application (core, shared, features, layout)
docker/                    Service Bus topic, routes for the microservices version, model stand-in
k8s/                       Kustomize base, overlays and the microservices component
scripts/                   Creates local secrets; checks a running copy from the outside
docs/                      Architecture notes and decision records
```

## Development

To change the code, run the API and the client directly, without containers. You need:

- .NET SDK 10.0
- Node.js 24 LTS with npm 11 (the lock file is maintained with npm 11; npm 10 is not supported)
- Docker, for SQL Server and the integration tests

Create `.env` as in the quick start, and start only the database:

```bash
docker compose up -d sqlserver
```

Store local settings as user secrets (never in `appsettings*.json`). Take the values from `.env`:

```bash
dotnet user-secrets --project src/Starter.Api set "ConnectionStrings:Database" "Server=127.0.0.1,1433;Database=Starter;User Id=sa;Password=<MSSQL_SA_PASSWORD>;TrustServerCertificate=True"
```

```bash
dotnet user-secrets --project src/Starter.Api set "Jwt:PrivateKey" "<JWT_PRIVATE_KEY>"
```

```bash
dotnet user-secrets --project src/Starter.Api set "Seed:DefaultPassword" "<SEED_DEFAULT_PASSWORD>"
```

Run the API (http://localhost:5080, with its page at http://localhost:5080/api/docs):

```bash
dotnet run --project src/Starter.Api --launch-profile http
```

Run the client in a second terminal (http://localhost:4200, proxies `/api` to the API):

```bash
cd client
```

```bash
npm ci
```

```bash
npm start
```

In Development the API applies migrations and seeds demo data on startup.

## Configuration

Settings are bound to options classes and validated at startup, so a missing signing key or an
invalid value stops the application immediately rather than failing on first use.

| Setting | Purpose | Default |
| --- | --- | --- |
| `ConnectionStrings:Database` | SQL Server connection | required |
| `ConnectionStrings:Redis` | Redis connection. All copies of the API then share their rate limits, and the cache when `Caching:Provider` is `Redis` | none |
| `Jwt:PrivateKey` | Private key that signs access tokens (EC P-256, PKCS#8, base64), see [authentication.md](docs/authentication.md#signing-key) | required |
| `Jwt:KeysUrl` | Only for the separate services: where they get the public key | none |
| `Jwt:Issuer`, `Jwt:Audience` | Token validation values | `starter-api`, `starter-client` |
| `Authentication:AccessTokenLifetime` | Access token lifetime | 15 minutes |
| `Authentication:RefreshTokenLifetime` | Refresh token lifetime | 7 days |
| `Caching:Provider` | `Memory` or `Redis` | `Memory` |
| `Caching:LookupExpiration` | Expiry of cached lookup lists | 10 minutes |
| `Messaging:Transport` | `InProcess` or `AzureServiceBus` | `InProcess` |
| `Messaging:ServiceBus:ConnectionString` | Service Bus connection, from secrets only | none |
| `Modules:Notifications`, `Modules:Assistant` | Run the module inside the API; `false` when it runs as a service of its own | `true` |
| `Ai:*` | AI features, see [assistant.md](docs/assistant.md#settings) | off |
| `Database:ApplyMigrationsOnStartup` | Apply migrations when the API starts | `false` (`true` in Development) |
| `Database:SeedDevelopmentData` | Seed demo data (Development environment only) | `false` (`true` in Development) |
| `RateLimiting:*` | Requests per minute, see [api.md](docs/api.md#rate-limits) | 10 for signing in, 10 questions to the assistant, 300 in total |
| `OpenTelemetry:Enabled` | Export traces and metrics over OTLP; endpoint from `OTEL_EXPORTER_OTLP_ENDPOINT` | `false` |
| `Cors:AllowedOrigins` | Only needed if the SPA is served from another origin | empty |
| `ReverseProxy:TrustForwardedHeaders` | Trust `X-Forwarded-*` from a proxy in front of the API | `false` |
| `ReverseProxy:ForwardLimit` | How many proxies sit in front of the API | `1` |

Environment variables use double underscores, for example `ConnectionStrings__Database`.
In Azure, the same keys map to App Service settings or Key Vault references.

## Database migrations

The core and each module have their own tables, `DbContext` and migrations. The tool is pinned in
`dotnet-tools.json`. On a fresh clone, get the tool and the packages first:

```bash
dotnet tool restore
```

```bash
dotnet restore
```

Add a migration after changing the model of the core:

```bash
dotnet ef migrations add <Name> --context StarterDbContext --project src/Starter.Infrastructure --startup-project src/Starter.Api --output-dir Persistence/Migrations
```

For a module, use its own values:

| Part | `--context` | `--project` | `--output-dir` |
| --- | --- | --- | --- |
| Core | `StarterDbContext` | `src/Starter.Infrastructure` | `Persistence/Migrations` |
| Notifications | `NotificationsDbContext` | `src/Starter.Notifications` | `Migrations` |
| Assistant | `AssistantDbContext` | `src/Starter.Assistant` | `Content/Migrations` |

In Development, migrations are applied on startup. For a deployment, apply them before the new version
starts. Every image does that when it runs with `--migrate`, and then exits. Or create a script for each
part and run it as a pipeline step:

```bash
dotnet ef migrations script --idempotent --context StarterDbContext --project src/Starter.Infrastructure --startup-project src/Starter.Api --output migrate.sql
```

See [docs/database.md](docs/database.md) for the schema and indexing decisions.

## Testing

With only Docker installed:

```bash
docker compose -f docker-compose.tests.yml run --rm backend
```

```bash
docker compose -f docker-compose.tests.yml run --rm client
```

With the .NET SDK and Node.js installed (the integration tests start SQL Server in Docker by themselves):

```bash
dotnet test --solution Starter.slnx
```

```bash
npm --prefix client test -- --watch=false
```

With [Ollama](docs/assistant.md#turning-it-on) running, this checks the AI features with a real model:

```bash
docker compose -f docker-compose.tests.yml run --rm ai
```

| Suite | What it covers |
| --- | --- |
| Domain | Every status transition, closed-item rules, assignment rules, archiving, project keys, lockout, token rotation |
| Application | Authorization decisions, login and refresh flows including reuse detection, concurrency handling |
| Modules | Notification texts, what the assistant does with the model's answers, late and repeated messages, Service Bus settings and failures |
| Integration | HTTP status codes and problem details, cookies, persistence and audit columns, database-level concurrency, archive transaction rollback, cache invalidation, outbox dispatch, duplicate and concurrent message delivery, dead-lettering, retries, nonsense sent to every endpoint, limits on size and time, rate limits with one and several copies and without Redis, both services on their own, the assistant with a fake model |
| Client | Token interceptor (refresh and replay, single shared refresh), guards, error mapping, components |

The smoke test checks a running copy from the outside, the way a browser uses it. It works for every
version and needs Node.js 20 or later:

```bash
node scripts/smoke-test.mjs
```

## Continuous integration

`.github/workflows/ci.yml` builds and tests the backend in Release, fails on vulnerable NuGet
packages, checks that no EF model has unmigrated changes, builds and tests the client, and audits
production npm dependencies. It then starts the normal version and the microservices version, first with
Docker Compose and then in a temporary Kubernetes cluster, and runs the smoke test against each. With Docker
Compose it also runs three copies of the API and stops one of them.
Dependabot keeps NuGet, npm, Docker and Actions dependencies current within the current major versions.

Nothing is deployed by this repository. `docs/architecture.md` describes how the containers map
onto Azure services.

## Documentation

- [Architecture](docs/architecture.md)
- [The API: standards, load balancing, limits and security](docs/api.md)
- [Database](docs/database.md)
- [Authentication and authorization](docs/authentication.md)
- [Caching](docs/caching.md)
- [Messaging](docs/messaging.md)
- [AI assistant](docs/assistant.md)
- [Microservices](docs/microservices.md)
- [Observability](docs/observability.md)
- [Kubernetes](docs/kubernetes.md)
- [Architecture decision records](docs/decisions/)

## Known limitations

- Offset pagination: deep pages get slower on very large tables. Keyset pagination is the upgrade path.
- Text search uses `LIKE '%term%'`, which cannot use an index. Full-text search would be needed at scale.
- Without Redis, each copy of the API has its own cache and its own rate limits. Use Redis when running more than one.
- Rate limits are counted per minute, so around the end of a minute twice as many requests can come close together.
- Processed outbox rows and inbox records are never purged; a retention job is needed for long-running systems.
- Notifications are polled when the menu opens; there is no push channel.
- The AI features were tested with one small model and short texts in English. Other models and languages need their own test.
- The assistant compares a question with every text of the project. Very large projects need a vector index.
- The API knows one signing key at a time, so changing it refuses the access tokens issued before. Clients then use their refresh token.
- A message is traced separately from the request that caused it; the two are related by id, not joined into one trace.

## Possible improvements

- Keyset pagination and SQL Server full-text search for work item lists.
- Push notifications over SignalR, backed by the existing outbox events.
- Managed identity for SQL Server and Service Bus in Azure instead of connection strings.
- Playwright end-to-end tests in CI against the Compose stack.
- An activity history per work item built from domain events.

## License

[MIT](LICENSE)
