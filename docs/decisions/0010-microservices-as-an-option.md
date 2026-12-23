# 0010. Offer microservices as an option, from the same code

Status: accepted, extends [ADR 0004](0004-modular-monolith.md)

## Context

ADR 0004 chose one process and named the outbox events as the place where a service could be split off
later. This starter should also show what such a split takes. Keeping a second code base for that is not an
option: the two would drift apart.

## Decision

- Notifications and the assistant become modules: projects with their own tables, migrations, message
  handlers and endpoints. They do not reference the core, and the core does not use their tables.
- The API contains both modules by default. Two small programs can run them as services instead. Only
  settings differ.
- Sign-in, users, projects, work items and comments stay together.
- Services learn about changes only through events on a Service Bus topic. An event carries everything a
  receiver needs.
- nginx sends each path to the right service, so the browser sees one address and the client is the same.

## Alternatives considered

- **One service per feature.** Archiving a project cancels its work items in one transaction. Split over two
  services, that becomes several steps with code to undo the earlier ones when a later one fails. Nothing
  here is worth that.
- **Services that ask each other over HTTP.** Fewer copies of data, but a service then fails when the one it
  asks is down, and every request waits for the slowest.
- **One shared database.** No copies at all. But then no service can change its tables without checking all
  the others, which gives up the main advantage and keeps the costs.
- **A gateway product** (YARP, Kong). Useful for checking tokens, limits and retries in one place. nginx is
  already there and needs only a few lines.
- **RabbitMQ.** Simpler to run locally than the Service Bus emulator. Service Bus was already supported, and
  the emulator uses the same code as Azure.

## Consequences

- The normal version is as simple to run as before.
- Its boundaries are stricter too: the compiler stops a module from using the core's classes.
- Some code exists only because of the split: the topic, the full sync of the assistant's copy, and the key
  pair from [ADR 0011](0011-asymmetric-token-signing.md).
- Both versions have to be tested. CI starts both and runs the same smoke test against each.

## When to revisit

If nobody needs the services, delete the two `*.Service` projects and their Compose and Kubernetes files. The
modules can stay as they are. To split off more, start with a part that others only need to hear about, not
one they have to change together with.
