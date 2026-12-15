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
        return await _context.Quotes
            .AsNoTracking()
            .OrderBy(q => q.Id)
            .Skip((page - 1) * size)
            .Take(size)
            .ToListAsync(ct);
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
        var quote = await _context.Quotes
            .FirstOrDefaultAsync(q => q.Id == id, ct);

        if (quote == null)
            return false;

        _context.Quotes.Remove(quote);
        await _context.SaveChangesAsync(ct);

        _logger.LogInformation(
            "Deleted quote {QuoteId}", id);

        return true;
    }
}