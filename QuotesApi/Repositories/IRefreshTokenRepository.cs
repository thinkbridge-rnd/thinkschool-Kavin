using Microsoft.EntityFrameworkCore.Storage;
using QuotesApi.Models;

namespace QuotesApi.Repositories;

public interface IRefreshTokenRepository
{
    // Starts a transaction that holds SQLite's write lock from the start, so
    // reads inside it cannot be overtaken by another writer.
    Task<IDbContextTransaction> BeginWriteTransactionAsync(CancellationToken ct);

    // Tracked, with User loaded.
    Task<RefreshToken?> FindByTokenHashAsync(string tokenHash, CancellationToken ct);

    // Tracked.
    Task<List<RefreshToken>> GetFamilyAsync(Guid familyId, CancellationToken ct);

    void Add(RefreshToken token);

    Task SaveChangesAsync(CancellationToken ct);

    // Forgets every tracked entity, so the next read sees fresh database state.
    void DiscardChanges();
}
