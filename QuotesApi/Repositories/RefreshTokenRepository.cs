using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using QuotesApi.Data;
using QuotesApi.Models;

namespace QuotesApi.Repositories;

public sealed class RefreshTokenRepository : IRefreshTokenRepository
{
    private readonly QuoteDbContext _context;

    public RefreshTokenRepository(QuoteDbContext context)
    {
        _context = context;
    }

    // The provider's default isolation level; what that means differs:
    // - SQLite: Microsoft.Data.Sqlite starts the transaction with BEGIN IMMEDIATE
    //   (unless the level is ReadUncommitted), which takes the database's write lock
    //   now, before the token is read; a second writer waits (busy timeout) until this
    //   transaction commits or rolls back. RefreshTokenApiTests checks this.
    // - SQL Server: READ COMMITTED, which takes no lock up front, so two requests can
    //   read the same token. The RevokedAt concurrency token (QuoteDbContext) then
    //   decides: the second UPDATE waits for the first to commit, matches no row, and
    //   throws DbUpdateConcurrencyException; RefreshTokenService rolls back and retries,
    //   which runs reuse detection. Quotes.Tests.SqlServer checks this.
    public Task<IDbContextTransaction> BeginWriteTransactionAsync(CancellationToken ct) =>
        _context.Database.BeginTransactionAsync(ct);

    public Task<RefreshToken?> FindByTokenHashAsync(string tokenHash, CancellationToken ct) =>
        _context.RefreshTokens
            .Include(token => token.User)
            .SingleOrDefaultAsync(token => token.Token == tokenHash, ct);

    public Task<List<RefreshToken>> GetFamilyAsync(Guid familyId, CancellationToken ct) =>
        _context.RefreshTokens
            .Where(token => token.FamilyId == familyId)
            .ToListAsync(ct);

    public void Add(RefreshToken token) => _context.RefreshTokens.Add(token);

    public Task SaveChangesAsync(CancellationToken ct) => _context.SaveChangesAsync(ct);

    public void DiscardChanges() => _context.ChangeTracker.Clear();
}
