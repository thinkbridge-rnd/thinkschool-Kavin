using KeyGate.Access.Application;
using KeyGate.Access.Domain;
using Microsoft.EntityFrameworkCore;

namespace KeyGate.Access.Infrastructure.Persistence;

internal sealed class ApiClientRepository(AccessDbContext db) : IApiClientRepository
{
    public async Task AddAsync(ApiClient client, CancellationToken cancellationToken)
    {
        db.ApiClients.Add(client);
        await SaveChangesAsync(cancellationToken);
    }

    public Task<ApiClient?> FindByIdAsync(Guid clientId, CancellationToken cancellationToken) =>
        db.ApiClients
            .Include(client => client.Keys)
            .SingleOrDefaultAsync(client => client.Id == clientId, cancellationToken);

    // No tracking and no cache: every validation reads the current state from the database.
    // The hash comparison happens in SQL on a string column, so no date comparison is sent to
    // the provider (SQLite cannot compare DateTimeOffset values in SQL); expiry is checked by
    // the domain on the loaded key.
    public Task<ApiClient?> FindByKeyHashAsync(string keyHash, CancellationToken cancellationToken) =>
        db.ApiClients
            .AsNoTracking()
            .Include(client => client.Keys)
            .Where(client => client.Keys.Any(key => key.KeyHash == keyHash))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException(ex);
        }
    }
}
