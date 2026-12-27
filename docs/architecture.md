# Architecture

## Shape of the system

One API process, one static web front end, SQL Server as the system of record, and Redis, Service
Bus and an AI model as optional supporting services. The API is a modular monolith: a layered core
and two modules that only receive messages from it. The modules can also run as services of their
own, without changes to the code, see [microservices.md](microservices.md).

```mermaid
flowchart TB
    SPA["Angular SPA (nginx in Docker)"]
    subgraph API["Starter.Api process"]
        subgraph Core["Core"]
            Controllers --> Services["Application services"]
            Services --> Repos["Repositories (EF Core)"]
            Services --> Cache["IAppCache"]
            Repos --> Outbox[("Outbox table")]
            Processor["OutboxProcessor (background)"] --> Outbox
        end
        Transport{"Transport"}
        subgraph Modules["Modules"]
            Notifications
            Assistant["Assistant (optional)"]
        end
        Processor --> Transport
        Transport --> Notifications
        Transport --> Assistant
    end
    SPA -->|"same-origin /api"| Controllers
    SPA -->|"same-origin /api"| Modules
    Core --> SQL[("SQL Server")]
    Modules --> SQL
    Cache --> Redis[("Redis")]
    Assistant -.-> Model["AI model"]
```

The transport is a method call by default and a Service Bus topic when configured, see
[messaging.md](messaging.md).

## The core and its layers

Projects, work items, comments, users and sign-in share data and rules, so they are one core. It is
layered:

| Project | Responsibility | May reference |
| --- | --- | --- |
| `Starter.Domain` | Entities, value objects, domain events, business rules, `DomainException` | nothing |
| `Starter.Application` | Use-case services, DTOs and validation attributes, resource authorization, interfaces for persistence, caching, hashing and token issuing | Domain, `Microsoft.Extensions.*.Abstractions` |
| `Starter.Infrastructure` | EF Core `DbContext`, configurations, migrations, repositories, unit of work, caches, outbox, JWT issuing, password hashing | Application, Contracts, Messaging |
| `Starter.Api` | HTTP surface: controllers, authentication and policies, versioning, OpenAPI, composition root | Infrastructure, ServiceDefaults, the modules |

The rule that matters is the direction: nothing inward knows about anything outward. Domain
entities do not reference EF Core attributes; mapping lives in `Infrastructure/Persistence/Configurations`.
Application never sees `DbContext`, `HttpContext` or Redis types.

Why this layering and where it costs more than it gives: [ADR 0001](decisions/0001-clean-architecture.md).

## The modules

| Project | Responsibility | May reference |
| --- | --- | --- |
| `Starter.Contracts` | The messages between the core and the modules, as plain records | nothing |
| `Starter.Messaging` | Sending and receiving messages: in process or over Service Bus | Contracts |
| `Starter.ServiceDefaults` | What every process needs: checking tokens, error responses, rate limits, health checks, telemetry | nothing |
| `Starter.Notifications` | In-app notifications: tables, message handler, endpoints | the three above |
| `Starter.Assistant` | Optional AI features: tables, message handlers, background worker, endpoints | the three above |
| `Starter.Notifications.Service`, `Starter.Assistant.Service` | A few lines each that run one module as its own process | that module |

A module does not reference the core or the other module, and the compiler enforces that. It gets its data
from messages only, and keeps it in its own tables. The modules are not layered inside: the larger one is
about a thousand lines, and folders are enough for that.

## A request from start to finish

Assigning a work item (`PUT /api/v1/work-items/{id}/assignee`):

```mermaid
sequenceDiagram
    participant UI as Angular
    participant C as WorkItemsController
    participant S as WorkItemService
    participant D as WorkItem (domain)
    participant U as UnitOfWork / DbContext
    participant O as OutboxProcessor
    participant H as Notifications module

    UI->>C: PUT assignee<br/>{ assigneeId, rowVersion }
    Note over C: [ApiController] validates<br/>the body (400 on failure)
    C->>S: AssignAsync
    S->>S: load item and project,<br/>check AccessRules (403),<br/>compare row version (409)
    S->>D: AssignTo(assignee)
    D-->>D: raise WorkItemAssigned
    S->>U: SaveChangesAsync
    Note over U: interceptors set audit columns<br/>and turn the event into<br/>an OutboxMessage row
    U-->>S: one transaction: UPDATE WorkItems<br/>+ INSERT OutboxMessages
    S-->>UI: 200 WorkItemDetailsDto (with permissions for this user)
    O->>U: claim pending rows<br/>(UPDLOCK, READPAST)
    O->>H: work-item-assigned.v1,<br/>through the transport
    H->>H: INSERT Notifications + INSERT ProcessedMessages<br/>(one transaction, its own DbContext)
    O->>U: mark the row processed,<br/>or record the failure
```

Failures map to RFC 9457 problem details in `ApiExceptionHandler`. The core and each module contribute
their own exceptions to it (`IExceptionMapper`):

| Exception | Status | Example `code` |
| --- | --- | --- |
| Model validation | 400 | `bad_request`, with the fields in `errors` |
| `AuthenticationFailedException` | 401 | `authentication_failed` |
| `ForbiddenAccessException` | 403 | `forbidden` |
| `NotFoundException` | 404 | `not_found` |
| `ConflictException` | 409 | `project.key_taken` |
| `ConcurrencyConflictException` | 409 | `concurrency_conflict` |
| `DomainException` | 422 | `work_item.invalid_status_transition` |
| Too large, or not readable for the web server | 413 or 400 | `bad_request` |
| Too many requests | 429 | `rate_limited` |
| AI model not available | 503 | `ai_unavailable` |
| Took longer than 30 seconds | 504 | `gateway_timeout` |
| anything else | 500 | `internal_error`, details only in logs |

Errors that ASP.NET Core writes itself, for example for a missing token, get the name of their status as `code`.
Every error includes `traceId`, which also appears in the structured logs. What else the API follows, such as
versions, lists and limits, is described in [api.md](api.md).

## Application services

Each feature has an interface and one implementation (`IWorkItemService`, `WorkItemService`).
There is no mediator, no command objects and no generic handler pipeline; a controller calls a
service method and the service reads like the workflow it implements. The reasoning and the
point at which a pipeline would start to pay off are in
[ADR 0002](decisions/0002-service-based-application-logic.md).

Validation happens in two places with different jobs:

- **Request shape** (required fields, lengths, formats) uses DataAnnotations on the request
  records and is enforced automatically by `[ApiController]`, before any service code runs.
- **Business invariants** live in the domain model and throw `DomainException`. They hold no
  matter which caller invokes the domain, including the seeder and background handlers.

## Authorization

Two levels, deliberately separated:

1. **Role policies** at the controller (`Administrators`, `ProjectCreators`), plus a fallback
   policy that makes every endpoint require authentication unless marked `[AllowAnonymous]`.
2. **Resource rules** in `Application/Common/Security/AccessRules.cs`, which need the loaded
   project or work item (is the caller the owner, the reporter or the assignee?).

The same `AccessRules` methods produce the `permissions` object on `WorkItemDetailsDto` and
`canManage` on project details. The client shows or hides controls from those flags and never
re-implements the rules. Details in [authentication.md](authentication.md).

## Dependency injection and lifetimes

| Lifetime | Services | Reason |
| --- | --- | --- |
| Singleton | `TimeProvider`, `IAppCache`, `IPasswordHasher`, `IAccessTokenIssuer`, message transport and subscribers, `ServiceBusClient` and sender, the AI clients | Stateless or thread-safe and expensive to create |
| Scoped | the three `DbContext` classes, repositories, `IUnitOfWork`, application services, message handlers, `ICurrentUser`, EF interceptors | One unit of work per request or message; a `DbContext` is not thread-safe |
| Hosted | `OutboxProcessor`, `ContentSyncService`, `ServiceBusConsumerService`, `EmbeddingWorker` | Background work |

Singletons that need scoped services (`OutboxProcessor`, `MessageSubscriber`) create a scope per
batch or message through `IServiceScopeFactory`. Injecting the `DbContext` directly into them
would be a captive dependency: one context shared across threads for the life of the process.

`TimeProvider` is injected everywhere the current time matters, which is what makes lockout,
token expiry and back-off logic testable with `FakeTimeProvider`.

## Front end

```
client/src/app/
  core/            singletons: AuthService, interceptor, guards, lookup and inbox services
  shared/          presentational components, pipe, directive, API models, load-state helpers
  features/        authentication, dashboard, projects, work-items, profile, users (lazy routes),
                   assistant (two components on the project and work item screens)
  layout/          application shell: sidebar, toolbar, notifications and user menus
```

- Every route below the shell is lazy loaded; the initial bundle is roughly 120 kB compressed.
- Server data flows through RxJS (`switchMap` cancels superseded requests) and is exposed to
  templates as signals with `toSignal`. Local UI state is plain signals. See
  [ADR 0007](decisions/0007-signals-and-rxjs.md).
- A single `LoadState<T>` union (`loading | loaded | error`) drives loading, empty and error
  states, so a template can never show stale data next to an error.
- On the work item list the URL query string is the only source of filter state, so filtered
  views can be bookmarked, shared and linked from the dashboard.
- The app is zoneless; change detection is driven by signals and `OnPush` components.

## Running in Azure

Not deployed by this repository, but the pieces map directly:

| Container or setting | Azure service |
| --- | --- |
| API image, and the two service images if you use them | Azure Container Apps or App Service for Containers |
| Web image (nginx) | Same, or Azure Static Web Apps with `/api` routed to the API |
| SQL Server | Azure SQL Database, which also has the vector type (apply migrations from the pipeline with a bundle or idempotent script) |
| Redis | Azure Cache for Redis |
| Service Bus emulator | Azure Service Bus Standard (the Basic tier has no topics) |
| Ollama | Any server with an OpenAI-compatible API, see [assistant.md](assistant.md) |
| User secrets and `.env` | Key Vault references in app settings; managed identity where supported |
| `/health/live` and `/health/ready` | Container Apps liveness and readiness probes |

Settings use standard `Section__Key` environment variables, so no code changes are needed.

## Scaling out

The API holds no session state, so several copies can run behind a load balancer. How to try that on one
computer, and what was measured, is in [api.md](api.md#several-copies-behind-a-load-balancer). These parts need
more than "start it twice":

- **Cache and rate limits**: both are shared through Redis. Set `ConnectionStrings:Redis`, and `Caching:Provider`
  to `Redis`. Without it, each copy has its own.
- **Outbox**: rows are claimed with `UPDLOCK, READPAST`, so several dispatchers do not pick the
  same batch; the subscribers recognise anything that arrives twice.
- **Work for one copy only**: migrations, demo data, the full sync for the assistant and making vectors take a
  lock in SQL Server first (`sp_getapplock`). The others wait for it or leave the work to the copy that has it.
- **Migrations**: run before new copies serve traffic, with the pipeline or the image's `--migrate`
  mode, which the [Kubernetes manifests](kubernetes.md) use.

The reasons are in [ADR 0012](decisions/0012-several-copies-of-the-api.md).
