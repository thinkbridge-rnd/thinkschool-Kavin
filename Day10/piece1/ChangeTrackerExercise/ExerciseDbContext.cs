using Microsoft.EntityFrameworkCore;
using QuotesApi.Models;

namespace ChangeTrackerExercise;

// Maps the application's Quote entity as is. The soft-delete query filter is not applied:
// the exercise compares tracking modes, so every query must see exactly the same rows.
public sealed class ExerciseDbContext : DbContext
{
    public ExerciseDbContext(DbContextOptions<ExerciseDbContext> options) : base(options)
    {
    }

    public DbSet<Quote> Quotes => Set<Quote>();
    public DbSet<QuoteNote> Notes => Set<QuoteNote>();
}

// Exercise-only entity. Quote has no navigation properties, so a query that returns the same
// Quote several times (identity resolution demo) needs a table that points at it.
public sealed class QuoteNote
{
    public int Id { get; set; }
    public int QuoteId { get; set; }
    public string Body { get; set; } = string.Empty;
    public Quote Quote { get; set; } = null!;
}
