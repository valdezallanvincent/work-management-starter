# Messaging

## What it is for

Two parts of the application react to changes that somebody else made:

| Module | Reacts to | By |
| --- | --- | --- |
| Notifications | a work item is assigned | telling the assignee |
| Assistant (when AI is on) | work items, comments and names change | keeping its searchable copy current |

Both work in the background, with messages:

- The request that assigns work does not wait for the notification, and does not fail when it cannot be made.
- A new reaction is a new handler. The code that assigns work does not change.
- A module can move to a process of its own, see [microservices.md](microservices.md).

## Flow

```mermaid
sequenceDiagram
    participant S as WorkItemService
    participant DB as SQL Server
    participant P as OutboxProcessor
    participant T as Transport
    participant M as Module

    S->>DB: one transaction:<br/>UPDATE WorkItems +<br/>INSERT OutboxMessages
    loop every PollingInterval
        P->>DB: claim pending rows<br/>(UPDLOCK, READPAST)
        P->>DB: read the current data<br/>and build the message
        alt InProcess
            P->>T: SendAsync
            T->>M: call the handler
        else AzureServiceBus
            P->>T: publish to the topic
            Note over T,M: each module receives from<br/>its own subscription
            T->>M: call the handler
        end
        M->>DB: one transaction: what the handler did + ProcessedMessages
        P->>DB: mark the row processed,<br/>or record the failure
    end
```

## The pieces

**Domain event.** `WorkItem.AssignTo` raises `WorkItemAssigned`. The domain does not know about messaging.

**Outbox** (`DomainEventOutboxInterceptor`). While saving, events become rows in `OutboxMessages`, in the
same transaction as the change itself. Either both are saved or neither is. Without this there would always
be a moment in which the program can stop between saving the change and sending the message, or the other
way around. The row holds the event: what happened, to which record and when.

**Processor** (`OutboxProcessor`, runs in the background). It picks up waiting rows, builds the message and
hands it to the transport. `UPDLOCK, READPAST` lets several API instances do this without taking the same
rows.

**Message** (`Starter.Contracts`). It carries everything a receiver needs, because a separate service cannot
look anything up in the API's tables. Texts are read at the moment of sending, so a retry never sends an old
one. Its name has a version, such as `work-item-assigned.v1`, and is separate from the class name.

**Subscriber** (`MessageSubscriber`). Each module registers the messages it wants, in one of two ways:

| | `HandleOnce` | `HandleRepeatable` |
| --- | --- | --- |
| For | handlers that add something, like a notification | handlers that overwrite a copy |
| A repeated message | is recognised and skipped | is handled again, with the same result |
| How | the message id is saved in `ProcessedMessages`, in the same transaction as the handler's changes | nothing extra |

If the same message arrives twice at the same moment, both copies pass the check, but only one can insert
the id. The other fails on the primary key and its notification is rolled back. Delivery is therefore "at
least once", and the effect happens once.

Two different messages can also meet on the same row, for example two changes of one work item. One of them
then fails to save. The subscriber handles it again at once, now with the data that the other one saved.

## Transports

| | `InProcess` (default) | `AzureServiceBus` |
| --- | --- | --- |
| Needs | nothing beyond SQL Server | a Service Bus topic, or the local emulator |
| Handlers run in | the API | whichever process contains the module |
| Waiting messages are in | the outbox table | the outbox until sent, then the topic |
| A handler fails | the outbox tries again | the topic delivers it again |
| Tries | `Messaging:MaxAttempts` (5), with growing pauses: 5 s, 10 s, 20 s, 40 s | `MaxDeliveryCount` of the subscription (5), with the same pauses |
| Given up | `DeadLetteredAtUtc` is set on the row | the message moves to the dead-letter queue of the subscription |

With Service Bus there is one topic, `starter-events`, and one subscription per module. Each subscription
has a filter with the names of the messages its module handles, so a module receives only those. A test
checks that the filters in `docker/servicebus/Config.json` match the code.

### What you can rely on, and what not

- **A saved change never loses its message.** Nothing waits only in memory.
- **While Service Bus is away, messages wait in the outbox** for as long as it takes. This is not counted as
  a failed try, because the message is not to blame.
- **Messages can arrive twice.** The program can stop after sending a message and before writing that down.
- **Messages can arrive in the wrong order.** Notifications do not care. For the assistant's copies, each
  message carries the version of the record, and older ones are ignored.
- **A message that cannot be read is given up at once**, because trying again would not help.
- **Given-up messages need a person.** In the outbox, clear `DeadLetteredAtUtc` and set `NextAttemptAtUtc`
  to try again. For Service Bus, use Service Bus Explorer. The assistant repairs itself with the next full
  sync, see [assistant.md](assistant.md#keeping-the-copy-right).
- **Old rows stay.** `OutboxMessages` and `ProcessedMessages` are never cleaned up. A system that runs for
  years needs a job that deletes old rows. Keep processed ids at least as long as a repeat can arrive.
- **In the default setup, handlers share the API's process.** A handler that needs a lot of processor time
  competes with requests.

## Running with Service Bus locally

The microservices version does this by itself. To use Service Bus with the single process, set these two in
`.env`:

```
MESSAGING_TRANSPORT=AzureServiceBus
SERVICEBUS_CONNECTION_STRING=Endpoint=sb://servicebus;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;
```

```bash
docker compose --profile servicebus up --build
```

The emulator needs about half a minute to start. Until then the API logs connection errors, and messages wait
in the outbox.

[Microsoft's emulator](https://learn.microsoft.com/azure/service-bus-messaging/overview-emulator) needs no
Azure account. The key in its connection string is the same for everyone and published, so it is not a
secret. The connection string of a real namespace is one and belongs in Key Vault. In Azure, a managed
identity is better than a connection string.

## Adding a message

1. Raise a domain event from the entity method that causes it, and give it a name in `OutboxEvents`. Saving
   an event without a name fails, so none can be forgotten.
2. Add the message to `Starter.Contracts`, with everything a receiver needs.
3. Build it in `MessageFactory`.
4. Write an `IMessageHandler<T>` in the module and register it with `HandleOnce` or `HandleRepeatable`. A
   handler only prepares changes. The subscriber saves them.
5. Add the name to the module's subscription in `docker/servicebus/Config.json`. The test fails without it.

A handler that calls another system, for example to send an email, must be safe to run twice by itself. The
database can roll back a notification but cannot unsend an email.
