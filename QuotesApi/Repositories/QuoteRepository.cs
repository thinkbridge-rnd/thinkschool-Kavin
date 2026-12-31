using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Messaging;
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
        Quote quote, Func<Quote, QuoteCreatedEvent>? buildEvent, CancellationToken ct)
    {
        if (buildEvent is null)
        {
            _context.Quotes.Add(quote);
            await _context.SaveChangesAsync(ct);
            _logger.LogInformation("Created quote {QuoteId}", quote.Id);
            return quote;
        }

        // Two saves, one transaction: the Id is only known after the first. Disposing the
        // transaction without CommitAsync rolls both back, so a failure anywhere in here
        // leaves neither a quote nor an outbox row.
        await using var transaction = await _context.Database.BeginTransactionAsync(ct);

        _context.Quotes.Add(quote);
        await _context.SaveChangesAsync(ct);

        _context.OutboxMessages.Add(OutboxMessage.For(buildEvent(quote)));
        await _context.SaveChangesAsync(ct);

        await transaction.CommitAsync(ct);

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