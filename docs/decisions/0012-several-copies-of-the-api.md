# 0012. Run several copies of the API, with shared limits

Status: accepted, extends [ADR 0005](0005-distributed-caching.md)

## Context

One copy of the API is enough for an application of this size. A second one keeps it running when the first
one stops or is updated. The Kubernetes manifests already asked for two, but nobody had looked closely at what
happens then. Some things were counted or done once per copy: the rate limits, sending all content to the
assistant, and preparing an empty database, where copies that started together got in each other's way.

## Decision

- Docker Compose can start any number of copies with one setting, `API_COPIES`. nginx sends each request to the
  copy with the fewest open requests, and leaves out one that does not answer.
- The counts for the rate limits are in Redis when there is one. Without it, each copy counts for itself.
- Work that only one copy should do takes a lock in SQL Server first (`sp_getapplock`).
- CI starts three copies, stops one, and runs the same smoke test.

## Alternatives considered

- **Taking turns** (round robin) instead of the fewest open requests. Just as good when all requests take
  equally long. Here a list takes milliseconds and an answer of the AI model takes seconds.
- **Always the same copy for a user** (sticky sessions). Needed when a copy remembers something about the user.
  None does, and a user would lose more when their copy stops.
- **Another load balancer** (Traefik, HAProxy, YARP). Traefik notices new copies by itself. nginx is already
  there, and looks the copies up only when it starts. It can also do that while it runs, but then it needs the
  address of a name server, which is different in Docker and in Kubernetes.
- **Rate limits in nginx.** They stop a request before it reaches the application. But nginx knows only
  addresses, not users, and behind an Ingress or in an office many people share one.
- **A library for limits in Redis.** It would bring better ways of counting. What is needed here fits in two
  short classes, which also show what happens without Redis.
- **Refusing requests while Redis is away.** The limits would always hold, but Redis could then stop the whole
  application.

## Consequences

- When a copy stops, users notice nothing, as long as another one is running.
- Every request makes one more call to Redis.
- Limits are counted per minute from a client's first request. Around the end of a minute, up to twice as many
  requests can come close together.
- nginx runs once in Docker Compose. The production setup for Kubernetes runs it twice.

## When to revisit

When a limit has to be exact at every moment, count in a sliding window. When copies come and go by themselves,
use a platform that keeps track of them, such as Kubernetes.
