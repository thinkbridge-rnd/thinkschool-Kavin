using KeyGate.Access.Domain;

namespace KeyGate.Access.Application;

// Persistence port of the Access module. It knows nothing about EF Core.
internal interface IApiClientRepository
{
    Task AddAsync(ApiClient client, CancellationToken cancellationToken);

    // Loads the client with its keys, tracked, so changes can be saved with SaveChangesAsync.
    Task<ApiClient?> FindByIdAsync(Guid clientId, CancellationToken cancellationToken);

    // Read-only lookup used to validate a presented key. Never cached: a revoked key must
    // stop working on the next request.
    Task<ApiClient?> FindByKeyHashAsync(string keyHash, CancellationToken cancellationToken);

    // Throws ConcurrencyConflictException when another request changed the client first.
    Task SaveChangesAsync(CancellationToken cancellationToken);
}
