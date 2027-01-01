using KeyGate.SharedKernel;

namespace KeyGate.Access.Domain;

// Aggregate root: an application that a developer registers to receive API keys.
// Every change to its keys goes through this class. Version increases on each real change,
// so two concurrent changes to the same client cannot both be saved (optimistic concurrency,
// enforced by the persistence layer in a later phase).
internal sealed class ApiClient : AggregateRoot
{
    public const int MaxActiveKeys = 3;
    public const int MaxNameLength = 100;

    private readonly List<ApiKey> _keys = [];

    private ApiClient(Guid id, Guid ownerId, string name, DateTimeOffset createdAtUtc)
    {
        Id = id;
        OwnerId = ownerId;
        Name = name;
        CreatedAtUtc = createdAtUtc;
    }

    public Guid OwnerId { get; }

    public string Name { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public IReadOnlyList<ApiKey> Keys => _keys;

    public static ApiClient Register(Guid ownerId, string name, DateTimeOffset now)
    {
        if (ownerId == Guid.Empty)
        {
            throw new ArgumentException("The owner id must not be empty.", nameof(ownerId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trimmedName = name.Trim();
        if (trimmedName.Length > MaxNameLength)
        {
            throw new ArgumentException($"The name must be at most {MaxNameLength} characters.", nameof(name));
        }

        return new ApiClient(Guid.NewGuid(), ownerId, trimmedName, now);
    }

    // Expired and revoked keys do not count: only keys that are usable right now use a slot.
    public int CountActiveKeys(DateTimeOffset now) => _keys.Count(key => key.IsActiveAt(now));

    public IssuedApiKey AddKey(Guid actingDeveloperId, DateTimeOffset now, DateTimeOffset? expiresAtUtc = null)
    {
        EnsureOwnedBy(actingDeveloperId);

        if (expiresAtUtc is { } expiresAt && expiresAt <= now)
        {
            throw new AccessDomainException(
                AccessErrorCode.InvalidExpiry,
                "The expiry time must be in the future.");
        }

        if (CountActiveKeys(now) >= MaxActiveKeys)
        {
            throw new AccessDomainException(
                AccessErrorCode.ApiKeyLimitReached,
                $"A client can have at most {MaxActiveKeys} active API keys.");
        }

        var rawKey = ApiKeySecret.Generate();
        var key = new ApiKey(Guid.NewGuid(), ApiKeySecret.Hash(rawKey), now, expiresAtUtc);
        _keys.Add(key);
        IncrementVersion();

        return new IssuedApiKey(key.Id, rawKey, expiresAtUtc);
    }

    // Revoking a key that is already revoked is a no-op (safe to retry) and keeps the version.
    public void RevokeKey(Guid actingDeveloperId, Guid keyId, DateTimeOffset now)
    {
        EnsureOwnedBy(actingDeveloperId);

        var key = _keys.Find(candidate => candidate.Id == keyId)
            ?? throw new AccessDomainException(
                AccessErrorCode.ApiKeyNotFound,
                "The API key does not belong to this client.");

        if (key.Revoke(now))
        {
            IncrementVersion();
        }
    }

    // The caller passes the developer id taken from a trusted source (the authenticated
    // identity), never from a request body. The aggregate still checks it, so no management
    // operation can skip the ownership rule.
    private void EnsureOwnedBy(Guid developerId)
    {
        if (developerId != OwnerId)
        {
            throw new AccessDomainException(
                AccessErrorCode.NotOwner,
                "Only the owner can manage this client.");
        }
    }
}
