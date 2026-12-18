# Day 10 Piece 1: EF Core change tracker and AsNoTracking

## Objective

Show what the EF Core change tracker does (entity states, identity resolution, what `SaveChangesAsync` persists) and measure what it costs to load 10,000 `Quote` rows with `AsTracking()` versus `AsNoTracking()`.

## Implementation summary

Standalone exercise, nothing in `QuotesApi/` changed.

- `ChangeTrackerExercise/` is a console app. It reuses the real `Quote` entity from `QuotesApi` and EF Core 10.0.16 (SQL Server provider). Commands: `demo` and `bench`.
- `ChangeTrackerExercise.Tests/` has 11 xUnit tests against real SQL Server.
- Isolated databases only: `ThinkschoolDay10Piece1_Benchmark` (10,000 quotes), `..._Demo` and `..._Test_<guid>`. `ExerciseDatabase` refuses any name without the `ThinkschoolDay10Piece1` prefix, so the application database cannot be touched. The server comes from `DAY10_SQL_CONNECTION` (never committed); the database name is set in code.
- Reused the existing Docker SQL Server (`thinkschool-sql`, `mssql/server:2022-latest`, host port 1435).
- Seed: quote *i* (1..10,000) has `Author "Author {i%100:D3}"`, `Text "Seed quote number {i:D5}"`, owner `seed:day10`. Ids are 1..10,000 because the database is recreated.
- The schema is created with `EnsureCreated` (scratch databases), not the application migrations.
- `QuoteNote` is an exercise-only entity. `Quote` has no navigation properties, so a note table is the smallest way to return the same `Quote` on several rows.
- `Quote` has private setters; the only public way to modify an existing quote is `Delete()` (soft delete, `IsDeleted = true`). It is the "modification" used in all demos.

## The two query variants (`QueryVariants.cs`)

```csharp
public static Task<List<Quote>> TrackedAsync(ExerciseDbContext context, CancellationToken ct = default) =>
    context.Quotes.AsTracking().OrderBy(q => q.Id).ToListAsync(ct);

public static Task<List<Quote>> NoTrackingAsync(ExerciseDbContext context, CancellationToken ct = default) =>
    context.Quotes.AsNoTracking().OrderBy(q => q.Id).ToListAsync(ct);
```

`ORDER BY Id` on both keeps the order deterministic so results can be compared element by element. The soft-delete query filter of the application context is not applied (separate `ExerciseDbContext`), so both queries see exactly the same rows.

## Entity states (actual output, `evidence/demo-output.txt`)

```
EntityStateReport { BeforeAdd = Detached, AfterAdd = Added, AfterSave = Unchanged, AfterModify = Modified,
                    AfterRemove = Deleted, AfterDeleteSave = Detached, NoTrackingLoaded = Detached }
```

`AfterModify` is read after `ChangeTracker.DetectChanges()`, which compares the entity with its snapshot. After a delete is saved the entry is removed, so the state is `Detached` again.

## Identity resolution (`ReferenceEquals`)

Query: notes of quote 1 (3 notes) with `Include(n => n.Quote)`, so the same `Quote` appears on 3 rows.

| Query mode | `ReferenceEquals(notes[0].Quote, notes[1].Quote)` | Same instance across two queries | ChangeTracker entries |
|---|---|---|---|
| Tracking | **True** | True | 4 (3 notes + 1 quote) |
| `AsNoTracking()` | **False** | n/a | 0 |
| `AsNoTrackingWithIdentityResolution()` | **True** | False (resolution is per query) | 0 |

Actual output: `IdentityReport { TrackingSameInstance = True, NoTrackingSameInstance = False, IdentityResolutionSameInstance = True, NoteCount = 3, TrackingEntries = 4, NoTrackingEntries = 0, IdentityResolutionEntries = 0, TrackingAcrossQueriesSameInstance = True, IdentityResolutionAcrossQueriesSameInstance = False }`

## Persistence

```
PersistenceReport { TrackedSaveRows = 1, TrackedPersisted = True, DetachedSaveRows = 0, DetachedPersisted = False,
                    UpdateSaveRows = 1, UpdatePersisted = True }
```

- Tracked entity modified, `SaveChangesAsync` returns 1 and a fresh context sees the change.
- `AsNoTracking()` entity modified: `SaveChangesAsync` returns 0 and the database is unchanged. No error is raised, which is the danger.
- The same detached entity passed to `Update()` is tracked as `Modified` and persisted (all mapped columns are written).

## Benchmark

BenchmarkDotNet 0.15.8, `[MemoryDiagnoser]`, `[SimpleJob(Throughput, warmupCount: 5, iterationCount: 20)]`.

- Each call creates and disposes a fresh `ExerciseDbContext`, same database, same query apart from the tracking call.
- Seeding runs in `Program` before BenchmarkDotNet starts, so it is never measured.
- `[GlobalSetup]` verifies, and throws if not true, that both queries return identical 10,000 records (Id, Author, Text, IsDeleted, OwnerId) and that ChangeTracker entries are 10,000 (tracking) and 0 (no tracking). Both benchmark processes printed: `Verified: both queries return the same 10000 rows; ChangeTracker entries tracked=10000, no-tracking=0.`
- Release build, run through `dotnet run` (no debugger; `bench` refuses to run if one is attached).

### Results (three independent runs, raw files in `evidence/`)

| Run | Variant | Mean | StdDev | Allocated | 
|---|---|---|---|---|
| 1 | `AsTracking().ToListAsync()` | 49.11 ms | 1.71 ms | 15,035,355 B (14.34 MB) |
| 1 | `AsNoTracking().ToListAsync()` | 33.49 ms | 1.59 ms | 6,988,091 B (6.66 MB) |
| 2 | `AsTracking().ToListAsync()` | 51.51 ms | 5.31 ms | 15,034,939 B (14.34 MB) |
| 2 | `AsNoTracking().ToListAsync()` | 33.14 ms | 2.22 ms | 6,987,974 B (6.66 MB) |
| 3 (manual) | `AsTracking().ToListAsync()` | 44.26 ms | 0.990 ms | 15,034,424 B (14.34 MB) |
| 3 (manual) | `AsNoTracking().ToListAsync()` | 26.76 ms | 0.542 ms | 6,986,404 B (6.66 MB) |

Percentage differences, `(tracking - no-tracking) / tracking`, from the unrounded JSON values (`evidence/summary-calculation-run*.txt`):

| Run | Time improvement | Allocation reduction |
|---|---|---|
| 1 | 31.8% (ratio 0.68) | 53.5% |
| 2 | 35.7% (ratio 0.65) | 53.5% |
| 3 (manual) | 39.55% (ratio 0.60) | 53.53% |

Allocation is stable across runs (53.5%); the time gain ranged from 31.8% to 39.55%, and tracking run 2 had a wider error (StdDev 5.3 ms). Read the time gain as roughly one third to 40%, not as an exact number.

Run 3 was started manually by the author in a separate shell with BenchmarkDotNet's `--artifacts` pointed at a temp folder; the files were copied to `evidence/benchmark-artifacts-run3-manual/` and the log was sanitized (user and repository paths replaced by `<USER_HOME>`, `<REPO>`, `<TEMP>`). Run 3 was done manually and I only retrieved and summarised its artifacts. Its exact values are in `evidence/summary-calculation-run3-manual.txt`: allocation reduction is **53.53%** from the raw bytes (the 53.56% from the rounded 14.34 MB / 6.66 MB display is only an approximation). The manual run also reported: both queries returned the identical 10,000 records, tracker entries 10,000 vs 0, 11/11 exercise tests passed, Release build succeeded, and the three demonstrations passed (these checks are the author's report; the artifacts contain the `Verified:` line for the records and entry counts).

BenchmarkDotNet notes from run 3: `Summary -> The exporter CsvExporter is already present in configuration. There may be unexpected results.` (the `--exporters csv` argument duplicates a default exporter; the CSV was still produced), and 3 outliers were removed from the no-tracking measurements (28.89 ms..31.85 ms) by BenchmarkDotNet's default outlier filter. Run 3's gain is the largest, which fits the spread of run-to-run timing noise rather than a change in the code. Tracking also triggered more GC (Gen0 1900 vs 1000, Gen2 400 vs 187.5 per 1000 operations in run 1).

### Environment

- AMD Ryzen 5 7430U, 6 cores / 12 threads, Windows 11 (10.0.26300), .NET SDK 10.0.404, runtime 10.0.16, X64 RyuJIT.
- SQL Server 2022 in Docker Desktop on the same machine (`localhost`), so network latency is about zero; over a real network both variants would be slower and the relative gain smaller.
- Rows are small (short strings, 5 columns). Wider rows or more rows change the numbers.

## Reproduction

PowerShell, repository root. Set the connection string without a database; do not commit it.

```powershell
docker start thinkschool-sql      # or any SQL Server 2022 instance
$env:DAY10_SQL_CONNECTION = "Server=127.0.0.1,1435;User Id=sa;Password=<your SA password>;TrustServerCertificate=True;Encrypt=False"

dotnet build Day10/piece1/ChangeTrackerExercise.Tests -c Release
dotnet test  Day10/piece1/ChangeTrackerExercise.Tests -c Release --no-build
dotnet run -c Release --project Day10/piece1/ChangeTrackerExercise -- demo
dotnet run -c Release --project Day10/piece1/ChangeTrackerExercise -- bench --artifacts Day10/piece1/evidence/benchmark-artifacts --exporters markdown csv json

# existing regression (unchanged by this piece)
dotnet build QuotesApi.slnx --configuration Release
dotnet test QuotesApi/Quotes.Tests.Unit/Quotes.Tests.Unit.csproj --configuration Release --no-build
dotnet test QuotesApi/Tests.Domain/Tests.Domain.csproj --configuration Release --no-build
dotnet test QuotesApi/Quotes.Tests.Integration/Quotes.Tests.Integration.csproj --configuration Release --no-build
```

`TrustServerCertificate=True` is for the local development container only.

## Test evidence

Local only, no CI run claimed.

| Suite | Result |
|---|---|
| `ChangeTrackerExercise.Tests` (new) | 11 passed, 0 failed (`evidence/exercise-tests.txt`) |
| `Quotes.Tests.Unit` | 345 passed |
| `Tests.Domain` | 29 passed |
| `Quotes.Tests.Integration` | 477 passed |
| Release build of `QuotesApi.slnx` | 0 errors, 0 warnings |

`Quotes.Tests.SqlServer` (Testcontainers) was built but not run, as in the local commands in `CLAUDE.md`.

The 11 tests cover: entity states, identity resolution (3 modes), per-query resolution, entry counts (tracking 10,000, no tracking 0), exact seed (10,000 rows, ids 1..10,000), tracked save persisted, detached save not persisted, `Update()` persisted, and result equivalence of the two queries.

Targeted mutation check (`evidence/mutation-check.txt`): replacing `AsNoTracking()` with `AsTracking()` in `QueryVariants` made 1 test fail (`NoTrackingQuery_TenThousandRows_TracksNothing`); the change was reverted and all 11 pass again.

## When not to use AsNoTracking

- You will modify the entities and call `SaveChangesAsync` (see Persistence: nothing is saved, silently).
- You need identity resolution across queries in one context, or the change tracker's relationship fix-up.
- You load a few rows by key for an update; the saving is negligible and tracking is the simpler code.
- Use `AsNoTrackingWithIdentityResolution()` when a read-only query returns the same entity many times and you need one shared instance (a small cost compared with full tracking).

## Limitations and failure scenarios

- Timing depends on the machine, Docker, SQL Server cache state and background load; three runs differed in time gain by up to about 8 points (31.8% to 39.55%). Allocation numbers are managed memory only (not SQL Server or native memory).
- Fresh-context-per-call overhead is included in both variants (and cancels out in the comparison, but lowers the relative gap versus a long-lived context).
- Only one shape was measured: 10,000 flat rows, no `Include`. Do not extrapolate to wide or navigation-heavy queries.
- The tests need a SQL Server and `DAY10_SQL_CONNECTION`; without it they fail with a clear message (not skipped). They are **not** in `QuotesApi.slnx`: CI has no server for them and its "every test project is run" check would fail. Adding them to CI needs a Testcontainers fixture; decision for review.
- The benchmark recreates `ThinkschoolDay10Piece1_Benchmark` on every run (drop and create); it never touches other databases.
- The `Quote` modification demo uses `Delete()` because `Quote` exposes no other public mutator.
- Benchmark artifact folders contain BenchmarkDotNet logs and HTML; they hold no connection string (checked: the SA password does not appear in `evidence/`).
