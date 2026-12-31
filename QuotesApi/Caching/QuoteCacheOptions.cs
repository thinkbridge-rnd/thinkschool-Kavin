namespace QuotesApi.Caching;

// Settings for the quote list cache (section "Caching"). The Redis connection string is not
// here on purpose: it is a secret and is read directly from "Redis:ConnectionString".
public sealed class QuoteCacheOptions
{
    public const string SectionName = "Caching";
    public const int MaxAllowedCachedPage = 1000;
    public static readonly TimeSpan MaxAllowedInvalidationTimeout = TimeSpan.FromSeconds(5);

    // How long one process keeps an entry in memory (L1). It is the staleness bound on a
    // replica that did not perform the write, because HybridCache has no L1 backplane.
    public TimeSpan LocalExpiration { get; set; } = TimeSpan.FromSeconds(10);

    // How long an entry lives in total, including the shared distributed layer (L2). It is also
    // how long this process stops reading L2 after a failed invalidation (see QuoteListCache).
    public TimeSpan Expiration { get; set; } = TimeSpan.FromSeconds(60);

    // Pages above this are read straight from the database. Without a limit an anonymous
    // caller could fill memory and Redis by asking for page 1, 2, 3, ... of every size.
    public int MaxCachedPage { get; set; } = 20;

    // Upper bound for the WHOLE distributed invalidation after a write (all keys together), so
    // a Redis outage cannot hold a committed write back. A healthy invalidation of every key
    // takes a few milliseconds (measured in the Day 21 report); this leaves a wide margin for a
    // slow-but-working Redis, and anything longer is treated as a failure (L2 is then distrusted).
    public TimeSpan InvalidationTimeout { get; set; } = TimeSpan.FromMilliseconds(250);

    public bool IsValid() =>
        LocalExpiration > TimeSpan.Zero &&
        Expiration >= LocalExpiration &&
        MaxCachedPage is >= 1 and <= MaxAllowedCachedPage &&
        InvalidationTimeout > TimeSpan.Zero && InvalidationTimeout <= MaxAllowedInvalidationTimeout;
}
