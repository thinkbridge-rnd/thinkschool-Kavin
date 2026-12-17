using Microsoft.EntityFrameworkCore;
using QuotesApi.Models;

namespace ChangeTrackerExercise;

// The two benchmarked queries. They differ only in the tracking call; the ORDER BY makes the
// result order deterministic so the two lists can be compared element by element.
public static class QueryVariants
{
    public static Task<List<Quote>> TrackedAsync(ExerciseDbContext context, CancellationToken ct = default) =>
        context.Quotes.AsTracking().OrderBy(q => q.Id).ToListAsync(ct);

    public static Task<List<Quote>> NoTrackingAsync(ExerciseDbContext context, CancellationToken ct = default) =>
        context.Quotes.AsNoTracking().OrderBy(q => q.Id).ToListAsync(ct);
}
