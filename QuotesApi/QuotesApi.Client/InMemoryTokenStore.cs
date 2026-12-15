namespace QuotesApi.Client;

// Holds the current session in memory only; nothing is written to disk. Every change
// swaps one immutable reference, so a pair is stored or cleared atomically.
public sealed class InMemoryTokenStore
{
    private TokenPair? _current;

    public TokenPair? Current => Volatile.Read(ref _current);

    // A new login replaces whatever session was there.
    public void Set(TokenPair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        Interlocked.Exchange(ref _current, pair);
    }

    // Stores `next` only if `expected` is still the current pair. A refresh that finishes
    // after a newer login must not overwrite that login.
    public bool Replace(TokenPair expected, TokenPair next) =>
        ReferenceEquals(Interlocked.CompareExchange(ref _current, next, expected), expected);

    public void Clear() => Interlocked.Exchange(ref _current, null);

    // Clears only the session that was rejected, not a newer one.
    public bool ClearIf(TokenPair expected) =>
        ReferenceEquals(Interlocked.CompareExchange(ref _current, null, expected), expected);
}
