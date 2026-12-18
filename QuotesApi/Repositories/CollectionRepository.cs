using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Models;

namespace QuotesApi.Repositories;

public sealed class CollectionRepository : ICollectionRepository
{
    // The two errors that mean "this primary key already exists": SQLITE_CONSTRAINT_PRIMARYKEY
    // and SQL Server error 2627 (violation of a PRIMARY KEY or UNIQUE constraint).
    private const int SqlitePrimaryKeyConstraint = 1555;
    private const int SqlServerPrimaryKeyViolation = 2627;

    private readonly QuoteDbContext _context;
    private readonly ILogger<CollectionRepository> _logger;

    public CollectionRepository(QuoteDbContext context, ILogger<CollectionRepository> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task<Collection?> GetByIdAsync(int id, CancellationToken ct)
    {
        var collection = await _context.Collections.SingleOrDefaultAsync(c => c.Id == id, ct).ConfigureAwait(false);
        _logger.LogDebug("Looked up collection {CollectionId}. Found: {Found}", id, collection is not null);
        return collection;
    }

    public async Task AddAsync(Collection collection, CancellationToken ct)
    {
        var entry = _context.Collections.Add(collection);
        entry.Property<Guid>(QuoteDbContext.CollectionVersion).CurrentValue = Guid.NewGuid();
        await _context.SaveChangesAsync(ct).ConfigureAwait(false);
        _logger.LogInformation("Created collection {CollectionId}", collection.Id);
    }

    public async Task UpdateAsync(Collection collection, CancellationToken ct)
    {
        var entry = _context.Entry(collection);
        if (entry.State == EntityState.Detached)
            throw new InvalidOperationException("Load the collection in this repository scope before updating it.");

        // Change the root's version even when only its items changed.
        entry.Property<Guid>(QuoteDbContext.CollectionVersion).CurrentValue = Guid.NewGuid();
        try
        {
            await _context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (
            IsPrimaryKeyViolation(ex.InnerException)
            && ex.Entries.Any(failedEntry => failedEntry.Entity is CollectionItem && failedEntry.State == EntityState.Added))
        {
            // The database can check the item key before EF Core checks the root version:
            // another request added the same quote first. Any other database error,
            // including other constraint violations and deadlocks, is not caught here.
            throw new DbUpdateConcurrencyException("Another request added the same quote to the collection.", ex);
        }

        _logger.LogInformation("Updated collection {CollectionId}", collection.Id);
    }

    private static bool IsPrimaryKeyViolation(Exception? exception) => exception switch
    {
        SqliteException sqlite => sqlite.SqliteExtendedErrorCode == SqlitePrimaryKeyConstraint,
        SqlException sqlServer => sqlServer.Number == SqlServerPrimaryKeyViolation,
        _ => false
    };

    public async Task<bool> DeleteAsync(int id, CancellationToken ct)
    {
        var collection = await GetByIdAsync(id, ct).ConfigureAwait(false);
        if (collection is null)
            return false;

        _context.Collections.Remove(collection);
        await _context.SaveChangesAsync(ct).ConfigureAwait(false);
        _logger.LogInformation("Deleted collection {CollectionId}", id);
        return true;
    }
}
