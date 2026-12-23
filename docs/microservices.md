# Running as microservices

By default the backend is one process. Two of its modules can also run as services of their own:

| Process | Contains | Database |
| --- | --- | --- |
| `api` | sign-in, users, projects, work items, comments, dashboard | `Starter` |
| `notifications` | in-app notifications | `StarterNotifications` |
| `assistant` | the optional AI features | `StarterAssistant` |

Both versions are built from the same code and pass the same smoke test. Use the single process unless you
have a reason not to: it is simpler to run, to debug and to change.

## Starting it

```bash
docker compose -f docker-compose.yml -f docker-compose.microservices.yml up --build
```

Then open http://localhost:8080, as usual. The first start also downloads the Service Bus emulator, about
300 MB. To stop it:

```bash
docker compose -f docker-compose.yml -f docker-compose.microservices.yml down
```

It is a separate Compose project with its own data, so nothing you did in the normal version is lost or
visible here. Both use the same ports, so stop one before you start the other.

For Kubernetes, see [kubernetes.md](kubernetes.md#microservices-version).

## How it fits together

```mermaid
flowchart LR
    Browser --> Web["web (nginx)"]
    Web -->|"/api/v1/notifications"| N["notifications"]
    Web -->|"/api/v1/assistant"| A["assistant"]
    Web -->|"everything else under /api"| Api["api"]
    Api --> D1[("Starter")]
    N --> D2[("StarterNotifications")]
    A --> D3[("StarterAssistant")]
    Api -->|"publishes events"| Bus[["Service Bus topic"]]
    Bus --> N
    Bus --> A
    N -.->|"public key"| Api
    A -.->|"public key"| Api
```

- **The browser sees one address.** nginx sends each path to the right service
  (`docker/microservices/routes.conf`), so the client is the same in both versions.
- **Services never call each other to do their work.** The API publishes what happened, and each service
  reads that when it can. The only direct request is for the API's public key, see below.
- **No service reads another one's tables.** An event contains everything the receiver needs. The one about
  an assignment, for example, includes the name of the person who assigned the work.
- **A service can check a sign-in but not create one.** The API signs access tokens with a private key that
  never leaves it. Services download the matching public key, see [authentication.md](authentication.md).

## Why these two

They are the parts that already worked through messages, and nobody has to wait for them. Splitting the
rest would cost more than it gives. Projects, work items and comments change together: archiving a project
cancels its open work items in one transaction. With two databases, that takes several steps that can each
fail, plus code to undo the earlier ones.

## How one codebase does both

Each module is a library with its own tables, migrations, message handlers and endpoints
(`Starter.Notifications`, `Starter.Assistant`). `Starter.Api` includes both libraries. The two service
projects are a few lines each and include one.

Modules only share the messages in `Starter.Contracts`. They do not reference each other or the core, so
the compiler prevents shortcuts that would work in one process and fail in two.

These settings make the difference. The Compose file and the Kubernetes files set them:

| Setting | Single process | Microservices |
| --- | --- | --- |
| `Modules:Notifications`, `Modules:Assistant` | `true` | `false` on the API |
| `Messaging:Transport` | `InProcess` | `AzureServiceBus` |
| `Jwt:KeysUrl` on the services | not used | address of the API's public key |

The API refuses to start with a module switched off and the in-process transport, because messages for that
module would be lost without a word.

## When a service is down

| Down | Effect |
| --- | --- |
| `notifications` | Assigning work still works. The bell says that notifications are not available. They arrive after the restart, because the topic keeps the messages for up to an hour |
| `assistant` | Only the AI features fail. It catches up after the restart |
| Service Bus | The API keeps working. Events wait in its outbox until Service Bus is back |
| `api` | Most of the application is down. Services that are already running keep answering, because they remember the public key |

A service that is down gives an error within seconds instead of a request that hangs.

## What it costs

- **More to run:** three processes, a message broker and three databases instead of one process and one
  database. On one computer that took about 350 MB of extra memory, half of it for the emulator.
- **More steps on the way:** a message passes through the outbox and the broker, and each can hold it up.
- **Copies instead of joins:** the assistant keeps its own copy of the texts, and has to handle messages
  that arrive late, twice or in the wrong order.
- **Harder to follow:** one action leaves traces in several logs. They share a correlation id.
- **Changing a message takes two steps:** the receiver has to understand the new form before the sender uses
  it. That is why message names carry a version, such as `work-item-assigned.v1`.

What you get for it: a service can be deployed, scaled or restarted alone, and a problem in one does not
take down the rest.

## Several copies of a service

Each service can run more than once. nginx spreads the requests, and Service Bus gives each message to one of
the copies:

```bash
docker compose -f docker-compose.yml -f docker-compose.microservices.yml up --build --scale api=2 --scale notifications=2 --scale assistant=2
```

This was tested with the smoke test and a real AI model. How it works is described in
[api.md](api.md#several-copies-behind-a-load-balancer).

The local Service Bus emulator accepts ten connections at a time. While Kubernetes replaces two copies of every
service, old and new ones together can need more. The services then log `ConnectionsQuotaExceeded` and try again.
In a test under load nothing was lost that way: all 5,434 comments arrived at the assistant. The real Service Bus
allows far more connections.

## Things to know

- All three databases are on one SQL Server here, to save memory. Nothing depends on that: each service only
  has its own connection string.
- Existing notifications stay in the API's database when you switch a real installation over. So do those from
  events that the old API handles while it is still running. Stop it first if none may be missing. If there are
  any from before the modules were split, the migration stops with a message instead of deleting them.
- The local setup uses Microsoft's Service Bus emulator, which is meant for development only. In Azure, use
  a Service Bus namespace in the Standard tier, with the topic and subscriptions from
  `docker/servicebus/Config.json`.

The reasons behind this are in [ADR 0010](decisions/0010-microservices-as-an-option.md).
