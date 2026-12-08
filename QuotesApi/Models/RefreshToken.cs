namespace QuotesApi.Models;

// One refresh token in a login session's chain. Only the SHA-256 hash of the
// token is stored: Token and ReplacedByToken hold hashes, never raw tokens.
public sealed class RefreshToken
{
    public int Id { get; private set; }

    // SHA-256 hash of the raw token (see TokenService.HashRefreshToken).
    public string Token { get; private set; } = string.Empty;

    public int UserId { get; private set; }
    public User User { get; private set; } = null!;

    // Shared by every token rotated from the same login. Reuse detection revokes
    // the whole family, which ends that one session and no other.
    public Guid FamilyId { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }

    // Hash of the token that replaced this one. Set only by rotation.
    public string? ReplacedByToken { get; private set; }

    // EF Core uses this constructor when loading a token.
    private RefreshToken()
    {
    }

    private RefreshToken(int userId, string tokenHash, Guid familyId, DateTimeOffset expiresAt)
    {
        if (string.IsNullOrWhiteSpace(tokenHash))
            throw new ArgumentException("Token hash is required.", nameof(tokenHash));

        UserId = userId;
        Token = tokenHash;
        FamilyId = familyId;
        ExpiresAt = expiresAt;
    }

    // The first token of a new login session.
    public static RefreshToken StartFamily(int userId, string tokenHash, DateTimeOffset expiresAt) =>
        new(userId, tokenHash, Guid.NewGuid(), expiresAt);

    public bool IsRevoked => RevokedAt is not null;

    // A replaced token must never be presented again: if it is, someone holds a stale copy.
    public bool WasReplaced => ReplacedByToken is not null;

    // Expiry is exclusive, the same rule as JwtLifetimeValidator.
    public bool IsExpired(DateTimeOffset now) => ExpiresAt <= now;

    public bool IsActive(DateTimeOffset now) => !IsRevoked && !IsExpired(now);

    // Revokes this token and returns its successor in the same family.
    public RefreshToken Rotate(string newTokenHash, DateTimeOffset now, DateTimeOffset newExpiresAt)
    {
        if (!IsActive(now))
            throw new InvalidOperationException("Only an active refresh token can be rotated.");

        var next = new RefreshToken(UserId, newTokenHash, FamilyId, newExpiresAt);
        RevokedAt = now;
        ReplacedByToken = newTokenHash;
        return next;
    }

    // Returns true if this call revoked the token. A token that is already revoked
    // keeps its original RevokedAt and ReplacedByToken, so the chain stays intact.
    public bool Revoke(DateTimeOffset now)
    {
        if (IsRevoked)
            return false;

        RevokedAt = now;
        return true;
    }
}
