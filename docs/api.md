# The API

What the API follows, how it runs in several copies, and how it is protected.

## Reading and trying it

With the application running, open http://localhost:8080/api/docs. This page (Swagger UI) lists every endpoint
with its fields and its limits. To call them from there:

1. Open `POST /api/v1/auth/login`, choose **Try it out**, and send a [demo account](../README.md#demo-accounts).
2. Copy the `accessToken` from the answer into **Authorize**.

The page is made from the code, so it cannot be out of date. The same description for programs is at
`/api/openapi/v1.json`. Both exist only in the Development environment, because a real installation should not
explain itself to strangers. In the [microservices version](microservices.md) the page shows only what the
`api` service answers itself.

## What it follows

| Topic | Choice |
| --- | --- |
| Addresses | Things, not actions: `/api/v1/projects`, `/api/v1/work-items/{id}/comments`. The few real actions have a name: `POST /projects/{id}/archive` |
| Methods | `GET` reads, `POST` creates or starts an action, `PUT` changes, `DELETE` removes |
| Version | Part of the address: `/api/v1`. Every answer names the supported versions in `api-supported-versions` |
| Format | JSON only, also when a caller asks for something else. Names in `camelCase`, choices as words (`"InProgress"`), times in UTC |
| Success | `200` with the result, `201` with the address of what was created, `204` when there is nothing to send |
| Lists | `page`, `pageSize` (100 at most), filters, `sortBy`. The answer includes the total number |
| Errors | `application/problem+json` (RFC 9457) for every error, also for those from nginx |

An error looks like this. `detail` is for people. `code` is for programs and does not change. `traceId` finds the
request in the logs. Only errors from nginx itself have none, because they never reached the API.

```json
{
  "type": "https://tools.ietf.org/html/rfc4918#section-11.2",
  "title": "Business rule violated",
  "status": 422,
  "detail": "Completed work items cannot be modified. Reopen the work item first.",
  "instance": "/api/v1/work-items/01a2a196-09ac-719a-add0-3d1b87f0b12e",
  "code": "work_item.closed",
  "traceId": "00-7d4a97d84a56d5656a09e68e4ea1c67b-905d4a8a2e39d6a1-02"
}
```

The status codes are explained at the top of the page above, and in
[architecture.md](architecture.md#a-request-from-start-to-finish).

**When two people change the same thing**, the second one gets `409` instead of overwriting the first. Every
work item and project has a `rowVersion`. A change has to send the version it is based on, see
[database.md](database.md#decisions).

## Several copies behind a load balancer

One copy of the API is the default. To run three, set this in `.env` and start the application as usual:

```
API_COPIES=3
```

```mermaid
flowchart LR
    Browser --> Web["nginx (load balancer)"]
    Web --> A1["API, copy 1"]
    Web --> A2["API, copy 2"]
    Web --> A3["API, copy 3"]
    A1 & A2 & A3 --> Sql[("SQL Server")]
    A1 & A2 & A3 --> Redis[("Redis")]
```

nginx is the web server that already delivers the pages. It sends each request to the copy with the fewest
open requests. When a copy does not answer, its request goes to another one, and it gets nothing for ten
seconds. A `POST` that a copy has already received is not sent again, because it could then happen twice.

To watch it, follow the log of nginx. `copy=` shows who answered:

```bash
docker compose logs -f web
```

Then stop a copy while you use the application:

```bash
docker stop starter-api-2
```

### Why any copy can answer

No copy keeps anything that another one needs:

| What | Where it is |
| --- | --- |
| Who is signed in | In the access token itself. Refresh tokens are in the database |
| Cached lists and the counts for the rate limits | Redis |
| Messages that wait to be sent | A table. Each one is taken by one copy |
| Preparing the database, demo data, copying texts for the assistant | One copy at a time does it, the others wait or skip it. A lock in SQL Server decides |

### What was measured

On one laptop, with three copies and a constant load of requests:

- 746 requests were spread 251, 246 and 249.
- One copy was stopped and another one killed. No request failed. Two of them waited for two seconds, which is
  how long nginx waits for a connection.

### What it does not do

- **nginx itself runs once** in Docker Compose. When it stops, everything is away. The production setup for
  Kubernetes runs it twice, and the cluster spreads the requests, see [kubernetes.md](kubernetes.md).
- **An update still interrupts the service** in Docker Compose, for a few seconds, because it replaces all
  copies at once. Kubernetes replaces them one after the other.
- **The database is still one.** More copies help when the API is the slow part, not when the database is.

## Rate limits

| Limit | Counted for each | Requests per minute | Setting |
| --- | --- | --- | --- |
| Signing in | IP address | 10 | `RateLimiting:AuthenticationPermitsPerMinute` |
| Questions to the assistant | user | 10 | `RateLimiting:AssistantPermitsPerMinute` |
| Everything together | user, or IP address before signing in | 300 | `RateLimiting:ApiPermitsPerMinute` |

Above the limit, the answer is `429`. Its `Retry-After` header says how many seconds to wait. The minute starts
with the first request of that client.

**All copies count together**, in Redis. Otherwise three copies would allow three times as much. The separate
services of the microservices version use the same counts. With two copies of every service, 300 of 400 quick
requests from one user were accepted.

**Without Redis, each copy counts for itself.** The limit is then higher than it should be, but nobody is
locked out and nobody waits. Redis is tried again after 30 seconds.

The price of this simple way of counting: somebody can use up one minute at its end and the next one at its
start, so 600 requests can arrive close together. A sliding window avoids that and needs more work in Redis.

## Other limits

| Limit | Value | Above it |
| --- | --- | --- |
| Size of a request | 1 MB | `413` |
| Time for a request | 30 seconds | `504`. The work in the database is cancelled |
| Time for an answer of the AI model | 60 seconds, `Ai:ChatTimeout` | `503` |
| Entries on one page of a list | 100 | `400` |

## Security

[OWASP](https://owasp.org/API-Security/editions/2023/en/0x11-t10/) keeps a list of the ten most serious risks
for APIs. This is what stands against each of them here:

| Risk | What the application does |
| --- | --- |
| 1. Someone else's records | The rules in `AccessRules.cs` look at the record itself: is this user its owner, reporter or assignee? |
| 2. Weak sign-in | Tokens signed with a key pair and valid for 15 minutes, refresh tokens that work once, a lock after five wrong passwords. See [authentication.md](authentication.md) |
| 3. Fields that nobody should see or set | Requests and answers have their own types. A `role` smuggled into a profile change is ignored, and a password hash has no field to leave through |
| 4. Using too much | The limits above |
| 5. Functions for others | Every endpoint needs a sign-in unless it says otherwise. Managing users needs the role Admin |
| 6. Abuse of a business process | There is no public sign-up. Questions to the AI model have a limit of their own |
| 7. Making the server call an address | The addresses that the API calls are settings. None comes from a request |
| 8. Wrong configuration | Bad settings stop the start with a clear message. Errors show no details. Security headers are set, other websites get no access, and the application's own containers run without root |
| 9. Forgotten endpoints | The description is made from the code, and the version is part of every address |
| 10. Trusting other APIs | The only one is the AI model. Its answer has a time limit, is shown as plain text, and is not shown at all without a valid source |

A test sends nonsense to every parameter and every field of every endpoint: text for numbers, far too long
text, impossible dates, broken JSON. Each time the answer has to be an error in the standard format, and never a
failure of the server. It found a real mistake: a very high page number used to end in a `500`.

## Left out on purpose

| What | Why | Add it when |
| --- | --- | --- |
| HTTPS | On your own computer nothing leaves the machine. In front of a real installation, the Ingress or a cloud service does it, see [kubernetes.md](kubernetes.md#production-overlay) | it runs anywhere else |
| `Idempotency-Key` | A `POST` that is sent twice creates two entries. Here people see that, and the forms block a second click | other programs send requests, or money is involved |
| `ETag` and `If-Match` | `rowVersion` does the same job in the body, where it is easy to see | something between client and server has to understand it |
| Keys for other programs | Only people use this API | another system needs to call it. Give it an identity of its own, not a person's password |
| Gateway product | nginx spreads and routes the requests, and each service checks tokens and limits itself | there are many services, or many teams |
| Protection against large attacks | A limit in the application cannot help when the line in front of it is full | it is public. Use the service of your cloud provider |

The reasons for the main choices are in [ADR 0012](decisions/0012-several-copies-of-the-api.md).
