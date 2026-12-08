using QuotesApi.Models;

namespace QuotesApi.Repositories;

public interface ICollectionRepository
{
    Task<Collection?> GetByIdAsync(int id, CancellationToken ct);
    Task AddAsync(Collection collection, CancellationToken ct);

    // Save changes to a collection loaded in the same scope.
    Task UpdateAsync(Collection collection, CancellationToken ct);

    Task<bool> DeleteAsync(int id, CancellationToken ct);
}
