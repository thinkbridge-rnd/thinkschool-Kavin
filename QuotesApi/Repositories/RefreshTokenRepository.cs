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

    // Microsoft.Data.Sqlite starts a transaction with BEGIN IMMEDIATE unless the
    // isolation level is ReadUncommitted. IMMEDIATE takes the database's write
    // lock now, before the token is read; a second writer waits (busy timeout)
    // until this transaction commits or rolls back. RefreshTokenApiTests checks this.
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
