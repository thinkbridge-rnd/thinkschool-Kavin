# Day 12 Piece 1 — Read Models + CQRS-lite

## Objective
Split the quote feature into a **command path** (write) and a **query path** (read) with MediatR.
Writes use the existing rich `Quote` domain model; reads use a flat DTO shaped for a "quote summary" screen.
Same database for both. No event sourcing, no messaging, no extra services.

## Implementation summary
| Path | HTTP | MediatR request | Handler | Data access |
|------|------|-----------------|---------|-------------|
| Command | `POST /api/quotes` (policy `can-edit-quotes`) | `CreateQuoteCommand(Author, Text, OwnerId)` | `CreateQuoteCommandHandler` | `QuoteCreationService.CreateAsync` (existing: `Quote.Create` domain rules, then `IQuoteRepository.CreateAsync`) |
| Query | `GET /api/quotes/summaries?page&size` | `GetQuoteSummariesQuery(Page, Size)` | `GetQuoteSummariesQueryHandler` | `QuoteDbContext` directly, `AsNoTracking` + `Select` into `QuoteSummaryDto` |

- The endpoint still resolves the owner from validated claims (`IOwnerResolver`); the command carries it, the body cannot.
- Validation lives only in `Quote.Create`; the command handler delegates to the existing `QuoteCreationService` and repeats nothing. The 400 response shape is unchanged.
- Existing endpoints (`GET /api/quotes`, `GET /{id}`, `DELETE`) are untouched, except that `GET /api/quotes` and the new endpoint share one pagination check (`IsValidPagination`).
- No pipeline behaviors, no extra interfaces. Handlers are registered with `AddMediatR` in `InfrastructureExtensions`.

## Architecture decisions
- **Write model:** normalized `Quotes` table + `Quote` entity with invariants (trimmed, required, max lengths, owner, soft delete).
- **Read model:** `QuoteSummaryDto(Id, Author, Preview, IsPreviewTruncated, CharacterCount, CollectionCount, OwnerType)`. The derived values are computed by the database in one `SELECT`.
- **Read handler skips the repository:** it needs a screen-specific shape, not a `Quote`. A repository method per screen would be an unnecessary abstraction.
- **MediatR 12.5.0, not 13+:** 12.5.0 is Apache-2.0 (checked in the NuGet nuspec). 13.0.0 and later switched to a commercial licence file (`LICENSE.md`). 12.5.0 targets `net6.0` and `netstandard2.0` and works on .NET 10. Dependencies: `MediatR.Contracts` 2.0.1 and `Microsoft.Extensions.DependencyInjection.Abstractions` 8.0.0.
- **Deterministic paging:** `ORDER BY Id` (unique).

## Key source files
- `QuotesApi/Features/Quotes/CreateQuoteCommand.cs` — command + handler
- `QuotesApi/Features/Quotes/GetQuoteSummariesQuery.cs` — query, DTO, handler
- `QuotesApi/Extensions/QuoteEndpointExtensions.cs` — endpoints now call `ISender`
- `QuotesApi/Extensions/InfrastructureExtensions.cs` — `AddMediatR`
- Tests: `Quotes.Tests.Integration/CqrsLiteTests.cs` (SQLite), `Quotes.Tests.SqlServer/SqlServerCqrsLiteTests.cs` (SQL Server 2022), `Quotes.Tests.Integration/CommandRecorder.cs` (records executed SQL)

Query projection (from source, GetQuoteSummariesQueryHandler.Project):
```csharp
public static IQueryable<QuoteSummaryDto> Project(QuoteDbContext db, int page, int size)
{
    var pageOfQuotes = db.Quotes
        .AsNoTracking()
        .OrderBy(q => q.Id) // deterministic: Id is unique, so paging never skips or repeats a row
        .Skip((page - 1) * size)
        .Take(size);

    // Step 1 is the only provider-specific part: which collation the text is read under.
    var rows = db.Database.IsSqlServer()
        ? pageOfQuotes.Select(q => new
        {
            q.Id, q.Author, q.OwnerId, Text = EF.Functions.Collate(q.Text, SupplementaryCollation)
        })
        : pageOfQuotes.Select(q => new { q.Id, q.Author, q.OwnerId, q.Text });

    return rows            .Select(r => new QuoteSummaryDto(
            r.Id,
            r.Author,
            r.Text.Substring(0, PreviewLength),
            // Appending "." keeps trailing spaces: SQL Server LEN ignores them otherwise.
            (r.Text + ".").Length - 1 > PreviewLength,
            (r.Text + ".").Length - 1,
            // One correlated subquery in the same SELECT, not one query per quote.
            db.Collections.Count(c => c.Items.Any(i => i.QuoteId == r.Id)),
            r.OwnerId == null ? "unknown"
                : r.OwnerId.StartsWith(OwnerResolver.InternalPrefix) ? "internal"
                : r.OwnerId.StartsWith(OwnerResolver.EntraPrefix) ? "entra"
                : "unknown"));
}
```

## Generated SQL (SQL Server 2022, captured by `CommandRecorder` in `Summaries_OnSqlServer_RunOneSelect...`)
One command for three quotes, so no N+1. The soft-delete filter and the `_SC` collation are in the SQL; only an 80-code-point preview is transferred.
```sql
SELECT [q].[Id], [q].[Author], SUBSTRING([q].[Text] COLLATE Latin1_General_100_CI_AS_SC, 0 + 1, 80), CASE
     WHEN CAST(LEN([q].[Text] COLLATE Latin1_General_100_CI_AS_SC + N'.') AS int) - 1 > 80 THEN CAST(1 AS bit)
     ELSE CAST(0 AS bit)
 END, CAST(LEN([q].[Text] COLLATE Latin1_General_100_CI_AS_SC + N'.') AS int) - 1, (
     SELECT COUNT(*)
     FROM [Collections] AS [c]
     WHERE EXISTS (
         SELECT 1
         FROM [CollectionItems] AS [c0]
         WHERE [c].[Id] = [c0].[CollectionId] AND [c0].[QuoteId] = [q].[Id])), CASE
     WHEN [q].[OwnerId] IS NULL THEN N'unknown'
     WHEN [q].[OwnerId] LIKE N'internal:%' THEN N'internal'
     WHEN [q].[OwnerId] LIKE N'entra:%' THEN N'entra'
     ELSE N'unknown'
 END
 FROM [Quotes] AS [q]
 WHERE [q].[IsDeleted] = CAST(0 AS bit)
 ORDER BY [q].[Id]
 OFFSET @p ROWS FETCH NEXT @p1 ROWS ONLY
```

## Evidence
Two kinds, kept apart:
- **Captured by commands** (`evidence/automated-run.txt`): build, the four test runs, coverage, the SQL generated on SQL Server 2022 (printed by a test) and a `LEN`/`SUBSTRING` check.
- **Reported manually by Kavin** (`evidence/manual-verification-report.txt`): a live run against the API and SQL Server 2022. No raw transcript was captured, so this is reported, not independently verified.

Reported live results: empty list 200; login ok; valid create 201 with trimmed input; invalid author 400; no token 401; invalid paging 400; Ada `characterCount` 18; Kavin `characterCount` 263 with an 80-character preview and `isPreviewTruncated` true; delete 204 and the row kept with `IsDeleted=1` but absent from summaries; data survived an API restart; one SQL command per summaries request (27 ms SQL, 252.285 ms HTTP); collection item add 200 (count 0 to 1), remove 204 (back to 0).
The earlier evidence files (from the old baseline, other data) were removed.

## Test results (all local; no GitHub CI run was done)
Command: `dotnet test QuotesApi.slnx -c Release --no-build --collect:"XPlat Code Coverage" --blame-hang-timeout 5m --blame-hang-dump-type none`

| Project | Passed | Failed | Before this piece | New |
|---------|--------|--------|-------------------|-----|
| Tests.Domain | 29 | 0 | 29 | 0 |
| Quotes.Tests.Unit | 345 | 0 | 345 | 0 |
| Quotes.Tests.Integration (SQLite) | 511 | 0 | 484 | 27 |
| Quotes.Tests.SqlServer (Docker, SQL Server 2022) | 41 | 0 | 33 | 8 |
| **Total** | **926** | **0** | 891 | 35 |

"Before" counts are `dotnet test --list-tests` on a clean checkout of main `ce7ae2f` (891). This piece was re-integrated onto that main; the earlier 599/624 figures came from an old base and are superseded. Release build: 0 errors, 0 warnings.
Coverage (Cobertura, line-union of the four projects, as the CI gate merges them): `QuotesApi` 98.4% (3692/3752 lines; gate minimum 70%); `Features.Quotes` 43/43 lines.

## Requirement-to-evidence checklist
| Requirement | Result | Evidence |
|-------------|--------|----------|
| Separate command and query paths via MediatR | PASS | `CreateQuoteCommand`/`GetQuoteSummariesQuery` + handlers; endpoints use `ISender` |
| Normalized, validated write model | PASS | `Quote.Create` rules reused; tests `CreateQuote_InvalidAuthorOrText...`, `CreateQuote_TooLong...` |
| Denormalized read model for a screen | PASS | `QuoteSummaryDto`; `Summaries_ReturnsDenormalizedFieldsAndDerivedValues` |
| No event sourcing | PASS | None added |
| Command persists valid data | PASS | `CreateQuote_ValidCommand_Persists...` (SQLite), `CreateQuote_ThroughCommandHandler_...` (SQL Server) |
| Invalid author/text rejected, nothing saved | PASS | 400 tests on both providers |
| Authorization, ownership | PASS | 401 without token; owner from claims, body `ownerId` ignored (`CreateQuote_BodyOwnerField_IsIgnored`); existing delete ownership tests still pass |
| Soft delete | PASS | `Summaries_SoftDeletedQuote_IsNotListed`; manual run (reported): row kept with `IsDeleted=1` |
| Read-model fields and derived values | PASS | preview, truncation, character count, collection count, owner type asserted |
| Query does not modify data or track entities | PASS | table snapshot equal before/after; `ChangeTracker.Entries()` empty; SQL has no INSERT/UPDATE |
| Generated SQL, server-side projection, no N+1 | PASS | SQL above; `Assert.Single(recorder.Commands)` on both providers |
| Empty results, cancellation | PASS | `Summaries_NoQuotes_ReturnsEmptyArray`; cancelled-token tests for command and query |
| Deterministic ordering, cancellation tokens | PASS | `OrderBy(Id)`; paging test; token passed to `ToListAsync`/`SaveChangesAsync` |
| API tests on SQL Server 2022 | PASS | 6 Testcontainers tests + manual run against SQL Server 2022 (reported) |
| Existing tests, coverage, build | PASS | 926 passed, 0 failed, 0 skipped; Release build 0 errors, 0 warnings |
| MediatR compatibility and licence | PASS | 12.5.0 Apache-2.0; no vulnerability reported for MediatR |
| No commit/push | PASS | Nothing committed |

## What I learned
- CQRS-lite is only a split of *code paths*. The database stays the same.
- Writes need rules (the domain model); reads need shape (a DTO). Mixing them forces the domain entity to carry display fields, or the screen to load whole entities.
- Putting derived values (counts, preview) in the SQL `SELECT` lets the database do it in one round trip.

## Trade-offs
- Two ways to access quotes now exist (repository for writes, `DbContext` for reads). The read handler knows the table shape.
- The read model is computed on every request. There is no cache and no pre-built table; that was not needed.
- `GET /api/quotes/summaries` is public, like the other GET endpoints.

## Known limitations and what could break this
- `AsNoTracking()` is technically redundant on a `Select` into a DTO (EF does not track DTOs). The "tracks nothing" test therefore proves the current query tracks nothing but would not fail if `AsNoTracking()` were removed. It is kept as a guard if the projection ever returns an entity.
- **Character semantics (defined and tested on both providers):** a character is a Unicode code point. An emoji or other supplementary character counts once, `Preview` is the first 80 code points and never ends in half a surrogate pair, and trailing spaces count. `UnicodeSummaryCases` runs the same 9 cases (ASCII 80/81, emoji at the 80 boundary, 85 supplementary characters, Tamil, trailing spaces) on SQLite and on SQL Server 2022 with identical expectations. SQL Server needs the `Latin1_General_100_CI_AS_SC` collation for this (SQL Server 2012 or later); SQLite counts code points natively. A mutation check (collation removed) made the SQL Server Unicode test fail with count 82 instead of 81.
- Not grapheme-aware: a Tamil consonant and its vowel sign or virama are separate code points, so the preview can cut between them, and an emoji with a skin-tone or ZWJ sequence counts as several. This is a display limit, not corruption.
- The domain limit `Quote.MaxTextLength` (1000) counts UTF-16 units, while `CharacterCount` counts code points, so the count can be lower than `Text.Length` for supplementary text.
- **Pagination:** `PaginationRules.IsValid` is shared by the endpoints and the query handler. A direct `ISender.Send` with invalid or overflowing values throws `ArgumentOutOfRangeException` before any SQL runs; HTTP returns 400. Both are tested (`page=2147483647&size=100`).
- The handler now has a provider branch (`IsSqlServer()`) in step 1 of the projection. A third provider would need its own check.
- `NU1903`: main already pins `Microsoft.Bcl.Cryptography 10.0.16`; restore on this branch reports no warnings.
- `GET /api/quotes/summaries` is not marked `MarkDatabaseRetrySafe`: the allowlist test (`RetrySafeMarker_IsOnExactlyTheVerifiedEndpoints...`) is a reviewed contract. Adding it is a deliberate follow-up.
- Mutation check done only for the collation (see above); no broad mutation testing.
