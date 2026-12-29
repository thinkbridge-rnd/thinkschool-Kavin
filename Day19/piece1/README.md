# Day 19, piece 1: Azure Service Bus topic, competing consumers and DLQ

Scope: verified locally against the Azure Service Bus Emulator. Nothing has been deployed to
Azure, no Azure infrastructure (Bicep) has been written for Service Bus, and the broker checks do
not run in CI. The [CI run for commit 2e21bee](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/52472459438) passed (build, tests and coverage gate). **Azure deployment is intentionally postponed** to a later phase.

## Prerequisites

- .NET 10 SDK
- Docker Desktop with Linux containers, and a few GB of free disk space
- Ports 5672 and 5300 free (emulator), 5171 free (API)
- PowerShell; all commands below run from the repository root

## Architecture and event flow

```text
POST /api/quotes → save quote → publish QuoteCreatedEvent
                                        │
                              topic: quote-events
                     ┌──────────────────┴──────────────────┐
             subscription: audit                  subscription: notify
             audit-1 | audit-2                    notify-1 | notify-2
             AuditLogHandler                      AuthorQuoteCountHandler
             AuditLogEntries                      AuthorQuoteCounts
```

- **Publisher:** `QuoteCreationService` saves the quote, then publishes. `EventId` is the
  Service Bus `MessageId`. The event holds `EventId`, `OccurredAt`, `QuoteId`, `OwnerId`,
  `Author` and `SchemaVersion`; the quote text is left out.
- **Fan-out:** each subscription receives its own copy of every message.
- **Competing consumers:** `QuoteEventConsumer` (one background service) runs two
  `ServiceBusProcessor` instances per subscription. The two on one subscription share its
  messages. All four live in one process; this is not the same as running replicas.

## Emulator setup

Needs Docker Desktop. Files are in `Day19/piece1/emulator/`: `docker-compose.yaml`,
`Config.json` (topic, both subscriptions, `MaxDeliveryCount` 3, `LockDuration` 1 minute) and
a `.env` file that is not committed. Create it from the example, then put your own strong
password in it:

```powershell
Copy-Item Day19/piece1/emulator/.env.example Day19/piece1/emulator/.env
```

Read the [emulator licence](https://github.com/Azure/azure-service-bus-emulator-installer/blob/main/EMULATOR_EULA.txt)
and the [SQL Server licence](https://go.microsoft.com/fwlink/?LinkId=746388). Set
`ACCEPT_EULA=Y` only if you accept them. Then, from the repository root:

```powershell
docker compose -f Day19/piece1/emulator/docker-compose.yaml up -d
curl.exe http://localhost:5300/health
```

Stop it with `docker compose -f Day19/piece1/emulator/docker-compose.yaml down`.

The `mssql` container in this file is the emulator's own store. It publishes no port and is
not the application database.

## Local configuration (User Secrets)

Run from the repository root. Take the emulator connection string from Microsoft's
[emulator documentation](https://learn.microsoft.com/en-us/azure/service-bus-messaging/test-locally-with-service-bus-emulator).

```powershell
dotnet user-secrets set "Messaging:Enabled" "true" --project QuotesApi
dotnet user-secrets set "Messaging:ConnectionString" "<emulator connection string>" --project QuotesApi
dotnet user-secrets set "SeedUser:Email" "<test email>" --project QuotesApi
dotnet user-secrets set "SeedUser:Password" "<test password>" --project QuotesApi
```

`dotnet user-secrets set` echoes the value it saves, so do not share that output.

**JWT signing key.** This generates a random 32-byte key and stores it without displaying it
(`Out-Null` hides the echo). Run it once; a new key invalidates existing access tokens.

```powershell
$bytes = New-Object byte[] 32
$rng = [Security.Cryptography.RandomNumberGenerator]::Create()
$rng.GetBytes($bytes); $rng.Dispose()
dotnet user-secrets set "Jwt:SigningKey" ([Convert]::ToBase64String($bytes)) --project QuotesApi | Out-Null
Remove-Variable bytes
```

The database is SQLite by default. For SQL Server also set `Database:Provider` to
`SqlServer` and `ConnectionStrings:DefaultConnection` (the database must be named).

| Setting (`Messaging:Consumers:`) | Default |
|---|---|
| `ProcessorCountPerSubscription` | 2 |
| `MaxConcurrentCalls` | 1 |
| `ProcessingTimeout` | `00:00:30` |
| `MaxAutoLockRenewalDuration` | `00:05:00` |

`Messaging:Enabled` is `false` by default: a no-op publisher is used and no consumers run.
When it is `true`, missing or malformed settings stop the application at startup.
`Messaging:FullyQualifiedNamespace` with `DefaultAzureCredential` is the intended Azure
setting; it has not been exercised.

## Create a quote and publish an event

```powershell
dotnet run --project QuotesApi --launch-profile http
```

In a second window:

```powershell
$body = @{ email = "<test email>"; password = "<test password>" } | ConvertTo-Json
$login = Invoke-RestMethod -Method Post -Uri http://localhost:5171/api/auth/login -ContentType application/json -Body $body
Invoke-RestMethod -Method Post -Uri http://localhost:5171/api/quotes -ContentType application/json -Headers @{ Authorization = "Bearer $($login.access_token)" } -Body (@{ author = "Ada"; text = "Small steps count." } | ConvertTo-Json)
```

Expect one `Completed` log line from an `audit` processor and one from a `notify` processor.

## Demo tool: duplicates, poison messages and DLQs

`Day19/piece1/demo/` sends test messages and peeks the dead-letter queues. It reads the
connection string from `DAY19_SERVICEBUS_CONNECTION`, accepts only a local emulator, and
never prints it. The emulator and the API (messaging enabled) must be running; the API is
the consumer and its log shows the outcomes.

```powershell
$env:DAY19_SERVICEBUS_CONNECTION = "<emulator connection string>"
```

**Duplicate replay.** Sends one event twice with the same new `MessageId`:

```powershell
dotnet run --project Day19/piece1/demo -- duplicate
```

Per subscription, expect one `Completed` and one `CompletedDuplicate`. To replay an ID that
was already processed, add it: `-- duplicate <messageId>`. The replay carries a new sample
body under that ID; consumers deduplicate on the ID. The first form adds one audit row and
one count for the author `Day19 Demo` to your local database.

**Poison message.** The command prints the new `MessageId`:

```powershell
dotnet run --project Day19/piece1/demo -- poison
```

Per subscription, expect `Abandoned` on deliveries 1 and 2 and `DeadLettered` on delivery 3.

**Inspect both DLQs.** Peeking removes nothing. With an ID, the exit code is 1 if either
queue does not hold it:

```powershell
dotnet run --project Day19/piece1/demo -- dlq <messageId>
```

## Idempotency and transaction boundaries

`ProcessedMessages` has the primary key `(ConsumerName, MessageId)`, so both subscriptions
process the same message once each.

There are two separate transactions:

1. **API:** the quote is saved. The publish happens afterwards, outside that transaction.
2. **Consumer, per delivery:** `IdempotentMessageProcessor` checks the key, inserts the
   marker, runs the handler and commits. The marker and the business effect are saved
   together or not at all. The message is completed only after the commit.

If the save fails with a `DbUpdateException`, the processor reports a duplicate only when
the marker now exists; otherwise the error is retried. A redelivery after a commit is
skipped and completed.

## Retry, invalid events and the dead-letter queue

PeekLock with `AutoCompleteMessages = false`:

| Result | Action |
|---|---|
| Processed, or already processed | Complete |
| Invalid event, `DeliveryCount` below 3 | Abandon |
| Invalid event, `DeliveryCount` 3 or more | DeadLetter, reason `InvalidEvent` |
| Database or infrastructure failure, or processing timeout | Abandon; the broker dead-letters after `MaxDeliveryCount` |
| Application shutting down | No settlement; the lock expires and the message is redelivered |

An event is invalid if it has no usable `MessageId`, is not valid JSON, lacks a required
field or has an unknown `SchemaVersion`. Each subscription has its own dead-letter queue.
A failed settlement is logged and not retried.

## Local runtime verification

From a local run on 29 December 2026 against the emulator, **using SQLite** as the
application database. Times are UTC. These are selected rows; the full log is a local file that is not committed.

| Time | Processor | MessageId | Delivery | Outcome |
|---|---|---|---|---|
| 06:17:04 | audit-2 | `465ada79` | 1 | Completed |
| 06:17:04 | notify-2 | `465ada79` | 1 | Completed |
| 06:32:21 | audit-1 | `465ada79` | 1 | CompletedDuplicate |
| 06:32:22 | notify-1 | `465ada79` | 1 | CompletedDuplicate |
| 06:37:54 | audit-2 | `e697217d` | 1 | Abandoned |
| 06:37:54 | notify-2 | `e697217d` | 1 | Abandoned |
| 06:37:54 | notify-1 | `e697217d` | 2 | Abandoned |
| 06:37:54 | audit-1 | `e697217d` | 2 | Abandoned |
| 06:37:54 | audit-2 | `e697217d` | 3 | DeadLettered |
| 06:37:54 | notify-2 | `e697217d` | 3 | DeadLettered |
| 06:43:33 | notify-1 | `1bc52160` | 1 | Completed |
| 06:43:34 | audit-1 | `1bc52160` | 1 | Completed |
| 06:46:14 | notify-2 | `c369d704` | 1 | Completed |
| 06:46:14 | audit-2 | `c369d704` | 1 | Completed |

This shows fan-out, both processors of each subscription taking work, duplicates skipped by
both consumers, dead-lettering on the third delivery, and valid messages processed after
the poison message.

A peek of both dead-letter queues returned the same result for `audit` and `notify`:

```text
MessageId: e697217d-12a0-4a83-8062-6902ba2ea8ee
DeadLetterReason: InvalidEvent
```

The `POST /api/quotes` request for `465ada79` is in the log (201). The log does not show
how the replayed, poison and later messages of that run were sent. That run predates the
demo tool above, and its DLQ peek used a temporary project that is not committed.

### Demo tool run, after a clean emulator restart

The emulator was taken down and brought up again, both dead-letter queues were empty, and
the running API reconnected. SQLite was the application database.

| Command | MessageId | Result, per subscription |
|---|---|---|
| `duplicate` | `ce7b67be` | one `Completed`, one `CompletedDuplicate`; one audit row |
| `poison` | `a15291bc` | `Abandoned`, `Abandoned`, `DeadLettered` on delivery 3 |
| `dlq a15291bc-5bee-48e9-8520-af93b0928af6` | | present in `audit` and `notify`, `InvalidEvent` |

The emulator's peek reports `Deliveries: 2` for a message the application dead-lettered on
delivery 3.

## Automated tests

```powershell
dotnet test QuotesApi/Quotes.Tests.Unit
dotnet test QuotesApi/Tests.Domain
dotnet test QuotesApi/Quotes.Tests.Integration
dotnet test QuotesApi/Quotes.Tests.SqlServer
```

Automated tests use fakes and SQLite or SQL Server containers; none of them connects to a
broker.

## Known limitations

- **Dual write:** a publishing failure or a crash between the save and the publish loses the
  event. Publishing has a 5-second timeout; failures are logged and the API still returns
  201. A timed-out send may still have reached the broker. The future fix is a
  Transactional Outbox: write the event to an outbox table in the same transaction as the
  quote, and publish it from a background worker that reuses the stored `EventId`.
- **Emulator only:** this is not Azure-hosted testing. Managed identity, roles and Azure
  behaviour are untested.
- The runtime run used SQLite, not SQL Server. SQLite serialises writers, so it says little
  about concurrent database writes.
- Abandoned messages are redelivered without backoff, so a long database outage can
  dead-letter valid messages.
- Two first quotes by a new author can collide on insert, using one delivery attempt.
- Author counts ignore letter case under a default SQL Server collation, but not on SQLite.
- `ProcessedMessages` rows are never cleaned up.
- The application's delivery limit (3) is a constant and must match the broker's.
- Concurrent duplicate delivery has no automated test, and the processor tests use SQLite.
- Graceful shutdown of the consumers has not been observed against the broker.
