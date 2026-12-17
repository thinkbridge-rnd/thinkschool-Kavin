using Microsoft.EntityFrameworkCore;
using QuotesApi.Models;

namespace QueryProjectionExercise;

// Maps the application's Quote entity as is (5 columns: Id, Author, Text, IsDeleted, OwnerId).
// The soft-delete query filter of the application context is not applied: every query in the
// exercise states its own filter, so the generated SQL shows exactly what the query asked for.
public sealed class ExerciseDbContext : DbContext
{
    public ExerciseDbContext(DbContextOptions<ExerciseDbContext> options) : base(options)
    {
    }

    public DbSet<Quote> Quotes => Set<Quote>();
}
