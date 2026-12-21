# Observability

## What is always on

- Structured logs (JSON outside Development). Every error response carries a `traceId` that also
  appears in the logs.
- `/health/live` and `/health/ready`, described in [architecture.md](architecture.md).

## Traces and metrics

OpenTelemetry is off by default so the starter runs without a collector. Set
`OpenTelemetry:Enabled` to `true` and point the standard `OTEL_EXPORTER_OTLP_ENDPOINT` variable at
any OTLP receiver. The setup is in `src/Starter.Api/Configuration/TelemetrySetup.cs`.

| Signal | Source |
| --- | --- |
| Traces | incoming requests, outgoing HTTP, SQL queries, message handling |
| Metrics | ASP.NET Core, HTTP client, .NET runtime |

To look at them locally, set `OTEL_ENABLED=true` in `.env` and start the .NET Aspire dashboard,
which works on its own without the rest of Aspire:

```bash
docker compose --profile observability up --build
```

Then open http://localhost:18888. The dashboard has no login in this setup and keeps data in
memory, so it is for development only.

## Choices

**SqlClient instrumentation instead of the EF Core one.** EF Core sends its queries through
SqlClient, so the spans cover the same calls. The EF Core package was still a preview when this
was added.

**Noise is filtered at the source.** Health probes are not traced, and SQL spans that belong to
no request or message are dropped. Without that, the outbox poll would add a one-query trace
every two seconds.

**Messages have their own trace.** The outbox stores the trace id of the originating request, not
the full trace context. The consumer span carries that id as `messaging.message.conversation_id`,
so a request and its notification can be found from each other but do not appear as one timeline.
Storing the full `traceparent` in the outbox row would allow a real span link.
