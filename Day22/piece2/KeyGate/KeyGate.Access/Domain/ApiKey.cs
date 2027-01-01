namespace KeyGate.Access.Domain;

// An entity inside the ApiClient aggregate: it changes only through ApiClient, so the
// aggregate can keep its version and its three-active-key rule consistent.
internal sealed class ApiKey
{
    internal ApiKey(Guid id, string keyHash, DateTimeOffset createdAtUtc, DateTimeOffset? expiresAtUtc)
    {
        Id = id;
        KeyHash = keyHash;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = expiresAtUtc;
    }

    public Guid Id { get; }

    // SHA-256 of the raw key, lowercase hex. The raw key is never stored.
    public string KeyHash { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public DateTimeOffset? ExpiresAtUtc { get; }

    // Set once by Revoke and never cleared: revocation is permanent.
    public DateTimeOffset? RevokedAtUtc { get; private set; }

    public bool IsRevoked => RevokedAtUtc is not null;

    // A key whose expiry instant has been reached is already expired.
    public bool IsExpiredAt(DateTimeOffset now) => ExpiresAtUtc is { } expiresAt && expiresAt <= now;

    public bool IsActiveAt(DateTimeOffset now) => !IsRevoked && !IsExpiredAt(now);

    // Returns false when the key was already revoked, so a repeated revoke changes nothing.
    internal bool Revoke(DateTimeOffset now)
    {
        if (IsRevoked)
        {
            return false;
        }

        RevokedAtUtc = now;
        return true;
    }
}
