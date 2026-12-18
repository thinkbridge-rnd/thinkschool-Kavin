# WHY — Day 11 Piece 1

**Why N+1 matters:** 100 authors cost 101 round trips, and each one rescans the table. Cost grows with the
number of authors, not with the amount of data the caller needs. It also hides well: each query looks cheap
in code review and in a small dev database.

**Why the missing index matters:** without an index on `Author`, "give me one author's quotes" means "read
every row". 973 rows wanted, 100,000 read, 4,997 pages each time. The plan (Clustered Index Scan + Filter)
shows it, and so do the logical reads.

**Why measure first:** the two causes multiply (100 queries x full scan). Only the plans, logical reads and
command count show which factor is which, so the next piece can fix and re-measure each one on its own.

**Why a separate database and a flag:** the endpoint is slow on purpose. The isolated `QuotesProfiling`
database leaves earlier work alone, and the endpoint cannot be reached unless profiling is switched on
(and never in Production).

**What would break this baseline:** a different machine or Docker memory limit (absolute times), a warm vs
cold buffer cache, re-seeding with different data, adding an index to `QuotesProfiling` (the scan
disappears), or running k6 with the API in `-LogSql` mode (logging overhead).
