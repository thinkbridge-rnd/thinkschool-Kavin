using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Models;

namespace QuotesApi.Repositories;

public class QuoteRepository : IQuoteRepository
{
    private readonly QuoteDbContext _context;
    private readonly ILogger<QuoteRepository> _logger;

    public QuoteRepository(
        QuoteDbContext context,
        ILogger<QuoteRepository> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task<List<Quote>> GetAllAsync(
        int page, int size, CancellationToken ct)
    {
        // EXPERIMENT (Day 5 Piece 1): an intentionally introduced N+1 regression, not an
        // existing production defect. It must never reach main. One query reads the page's
        // IDs, then one more query loads each quote. Same results, order and soft-delete
        // filtering as before; only the number of database round trips changes.
        var ids = await _context.Quotes
            .AsNoTracking()
            .OrderBy(q => q.Id)
            .Skip((page - 1) * size)
            .Take(size)
            .Select(q => q.Id)
            .ToListAsync(ct);

        var quotes = new List<Quote>(ids.Count);
        foreach (var id in ids)
        {
            var quote = await GetByIdAsync(id, ct);
            if (quote is not null)
                quotes.Add(quote);
        }

        return quotes;
    }

    public async Task<Quote?> GetByIdAsync(
        int id, CancellationToken ct)
    {
        return await _context.Quotes
            .AsNoTracking()
            .FirstOrDefaultAsync(q => q.Id == id, ct);
    }

    public async Task<Quote> CreateAsync(
        Quote quote, CancellationToken ct)
    {
        _context.Quotes.Add(quote);
        await _context.SaveChangesAsync(ct);

        _logger.LogInformation(
            "Created quote {QuoteId}", quote.Id);

        return quote;
    }

    public async Task<bool> DeleteAsync(
        int id, CancellationToken ct)
    {
        // The global query filter hides deleted quotes, so a quote that is
        // already deleted is not found here and the caller returns 404.
        var quote = await _context.Quotes
            .FirstOrDefaultAsync(q => q.Id == id, ct);

        if (quote == null)
            return false;

        // Soft delete: the row stays in the database with IsDeleted = true.
        quote.Delete();
        await _context.SaveChangesAsync(ct);

        _logger.LogInformation(
            "Soft-deleted quote {QuoteId}", id);

        return true;
    }
}