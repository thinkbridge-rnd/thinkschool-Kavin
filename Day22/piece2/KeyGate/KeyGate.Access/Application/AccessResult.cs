namespace KeyGate.Access.Application;

internal enum AccessFailure
{
    // Unknown client or key, or a client owned by someone else. The two cases look the same
    // to the caller so that client ids cannot be probed.
    NotFound,
    KeyLimitReached,
    InvalidInput,
    ConcurrencyConflict,
}

internal readonly record struct AccessResult<T>(T? Value, AccessFailure? Failure)
{
    public bool Succeeded => Failure is null;

    public static AccessResult<T> Ok(T value) => new(value, null);

    public static AccessResult<T> Fail(AccessFailure failure) => new(default, failure);
}

internal sealed record ClientSummary(Guid Id, string Name, long Version);

internal sealed record ValidatedKey(Guid ClientId, Guid KeyId, DateTimeOffset? ExpiresAtUtc);
