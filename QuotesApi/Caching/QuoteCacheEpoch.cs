using System.Security.Cryptography;

namespace QuotesApi.Caching;

// Names one application lifetime inside every quote list cache key. It is created once when the
// process starts and never changes, so two instances sharing one Redis, or one instance before
// and after a restart, can never read each other's entries by accident (their generation
// counters all start at 0 and would otherwise produce identical keys for different data).
//
// This isolates namespaces; it does not invalidate across instances. Another instance's
// entries are neither read nor removed by this one (see the Day 21 README).
public sealed class QuoteCacheEpoch
{
    private const int RandomByteCount = 16; // 128 bits: collisions are not a practical concern
    private const int MaxLength = 64;

    private QuoteCacheEpoch(string value) => Value = value;

    // Lower-case hexadecimal: safe in a cache key and in a log line, never contains the key separator.
    public string Value { get; }

    public static QuoteCacheEpoch Create() =>
        new(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(RandomByteCount)));

    // For tests, which need two known, different lifetimes. Same character rules as a generated value.
    public static QuoteCacheEpoch From(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxLength || !value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'z')))
            throw new ArgumentException($"An epoch is 1-{MaxLength} characters of 0-9 and a-z.", nameof(value));
        return new QuoteCacheEpoch(value);
    }

    public override string ToString() => Value;
}
