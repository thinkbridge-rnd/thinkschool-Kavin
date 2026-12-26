# Azure SQL persistence plan (plan only: nothing created, nothing migrated)

## Why
The API keeps SQLite at `/tmp/quotes.db`. Every new revision, restart or scale event empties users, quotes and refresh tokens, and
`maxReplicas` must stay 1 because each replica would have its own file. Production is empty today, so no data needs moving.

## What already exists in the code (verified, not assumed)
- `Database:Provider=SqlServer` plus `ConnectionStrings:DefaultConnection` selects `SqlServerQuoteDbContext`
  (`QuotesApi/Extensions/InfrastructureExtensions.cs`). The connection string must name a non-system database.
- Separate SQL Server migrations exist and the CI job `sqlserver-integration` runs `Quotes.Tests.SqlServer` against SQL Server 2022.
- `Program.cs` calls `MigrateAsync` on startup, so the schema is created by the first start.
- No `EnableRetryOnFailure` (explicit transactions for refresh tokens), so transient SQL errors surface as failures.

## Proposed design
| Item | Choice | Reason |
|---|---|---|
| Service | Azure SQL Database, serverless, free offer if the subscription is eligible | Lowest cost. Eligibility and region must be checked in the portal first. |
| Region | Same as the apps (Central India) if offered, otherwise the nearest offered | Latency to the API |
| Auth from the API | Microsoft Entra authentication with the API's user-assigned identity (`Authentication=Active Directory Managed Identity` in the connection string) | No SQL password anywhere; matches the Managed Identity rule |
| Fallback auth | SQL login with the password stored only as a Container App secret (`secretref`) | Only if the identity route is blocked |
| Network | Server firewall: "Allow Azure services" is the cheap option; a tighter option needs VNet/private endpoint, which costs money. Decide explicitly. | Least privilege vs cost |
| Schema rights | The API identity needs DDL rights only while `MigrateAsync` runs at startup. Prefer a one-off migration with `dotnet ef migrations bundle`, then `db_datareader`/`db_datawriter` for the runtime identity | Least privilege |

## Risks to decide before approval
1. **Serverless auto-pause:** a paused database needs roughly a minute to resume on the first connection, which would bring back
   the cold-start problem this branch removes. Check whether the free offer allows disabling auto-pause or whether a pause-delay
   setting keeps it warm; if not, the first request after a quiet period will be slow again.
2. **Free allowance:** it is monthly and limited; behaviour when it runs out (pause until next month versus billing) is chosen at creation time.
3. **Provider registration:** `Microsoft.Sql` is `NotRegistered` on this subscription. Registering it is a subscription change and needs approval.
4. **Seed/test account:** `TestAccount__Password` seeding must stay idempotent so a restart does not duplicate the user.
5. **Rollback:** switch `Database:Provider` back to `Sqlite` and the connection string to `/tmp/quotes.db`; the app keeps working (empty).

## Steps (each needs approval; none executed)
1. Register `Microsoft.Sql`; create the server and database (free offer), with Entra admin set to the owner.
2. Create the contained database user for the API identity; grant the minimum roles.
3. Add `Database__Provider=SqlServer` and the connection string (secret or identity-based) to the API Container App, behind a new revision.
4. Verify `/health`, sign-in, create/list quote, restart the revision and confirm the data survives.
5. Raise nothing else: `maxReplicas` can stay 1 until load requires more.

## Data migration
Not needed (production holds no data). If data appears first, export from the SQLite file with a one-off script and import in a transaction; to be agreed before it is run.
