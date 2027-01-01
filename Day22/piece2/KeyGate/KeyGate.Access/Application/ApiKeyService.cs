using KeyGate.Access.Domain;
using KeyGate.SharedKernel;

namespace KeyGate.Access.Application;

// Use cases of the Access module. The developer id passed in must come from the authenticated
// identity, never from a request body; the ApiClient aggregate checks it against the owner.
internal sealed class ApiKeyService(IApiClientRepository repository, IClock clock)
{
    public async Task<AccessResult<ClientSummary>> RegisterClientAsync(
        Guid developerId, string? name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > ApiClient.MaxNameLength)
        {
            return AccessResult<ClientSummary>.Fail(AccessFailure.InvalidInput);
        }

        var client = ApiClient.Register(developerId, name, clock.UtcNow);
        await repository.AddAsync(client, cancellationToken);

        return AccessResult<ClientSummary>.Ok(new ClientSummary(client.Id, client.Name, client.Version));
    }

    public async Task<AccessResult<IssuedApiKey>> CreateKeyAsync(
        Guid developerId, Guid clientId, DateTimeOffset? expiresAtUtc, CancellationToken cancellationToken)
    {
        var client = await repository.FindByIdAsync(clientId, cancellationToken);
        if (client is null)
        {
            return AccessResult<IssuedApiKey>.Fail(AccessFailure.NotFound);
        }

        IssuedApiKey issued;
        try
        {
            issued = client.AddKey(developerId, clock.UtcNow, expiresAtUtc);
        }
        catch (AccessDomainException ex)
        {
            return AccessResult<IssuedApiKey>.Fail(ToFailure(ex.Code));
        }

        try
        {
            await repository.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return AccessResult<IssuedApiKey>.Fail(AccessFailure.ConcurrencyConflict);
        }

        return AccessResult<IssuedApiKey>.Ok(issued);
    }

    // Returns null on success. Revoking an already revoked key also succeeds (idempotent).
    public async Task<AccessFailure?> RevokeKeyAsync(
        Guid developerId, Guid clientId, Guid keyId, CancellationToken cancellationToken)
    {
        var client = await repository.FindByIdAsync(clientId, cancellationToken);
        if (client is null)
        {
            return AccessFailure.NotFound;
        }

        try
        {
            client.RevokeKey(developerId, keyId, clock.UtcNow);
        }
        catch (AccessDomainException ex)
        {
            return ToFailure(ex.Code);
        }

        try
        {
            await repository.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return AccessFailure.ConcurrencyConflict;
        }

        return null;
    }

    // Returns null for every kind of invalid key (unknown, expired, revoked) so the caller
    // cannot learn which one it was. A database failure is not caught here: it must reach the
    // caller as an error, never as "valid" or as "invalid".
    public async Task<ValidatedKey?> ValidateKeyAsync(string? rawKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(rawKey))
        {
            return null;
        }

        var keyHash = ApiKeySecret.Hash(rawKey);
        var client = await repository.FindByKeyHashAsync(keyHash, cancellationToken);
        var key = client?.Keys.FirstOrDefault(candidate => candidate.KeyHash == keyHash);

        return client is not null && key is not null && key.IsActiveAt(clock.UtcNow)
            ? new ValidatedKey(client.Id, key.Id, key.ExpiresAtUtc)
            : null;
    }

    private static AccessFailure ToFailure(AccessErrorCode code) => code switch
    {
        AccessErrorCode.ApiKeyLimitReached => AccessFailure.KeyLimitReached,
        AccessErrorCode.InvalidExpiry => AccessFailure.InvalidInput,
        // A non-owner must not learn that the client or key exists.
        AccessErrorCode.NotOwner or AccessErrorCode.ApiKeyNotFound => AccessFailure.NotFound,
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "Unmapped access error code."),
    };
}
