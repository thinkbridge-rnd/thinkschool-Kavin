using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using BenchmarkDotNet.Jobs;
using Microsoft.EntityFrameworkCore;

namespace QueryProjectionExercise;

// Both benchmarks create and dispose a fresh context per call and run the same filter, ORDER BY
// and AsNoTracking against the same database, so the only difference is the column list (and
// materializing Quote versus the DTO). Seeding happens before BenchmarkDotNet starts
// (Program "bench"); GlobalSetup only verifies the data and that both return the same values.
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Throughput, warmupCount: 5, iterationCount: 20)]
public class QuoteBenchmarks
{
    [GlobalSetup]
    public async Task VerifyDataAndEquivalence()
    {
        await using var wholeContext = ExerciseDatabase.CreateContext(ExerciseDatabase.BenchmarkName);
        await using var projectedContext = ExerciseDatabase.CreateContext(ExerciseDatabase.BenchmarkName);

        var whole = (await QuoteQueries.WholeEntity(wholeContext, QuoteQueries.AuthorPrefix).ToListAsync())
            .Select(QuoteQueries.ToSummary).ToList();
        var projected = await QuoteQueries.Projected(projectedContext, QuoteQueries.AuthorPrefix).ToListAsync();

        if (whole.Count != QuoteQueries.MatchingQuoteCount || !whole.SequenceEqual(projected))
            throw new InvalidOperationException($"Queries differ: whole={whole.Count} rows, projected={projected.Count} rows.");

        Console.WriteLine($"// Verified: whole-entity and projected queries return the same {whole.Count} records.");
    }

    [Benchmark(Baseline = true, Description = "Whole Quote entity (5 columns)")]
    public async Task<int> WholeEntity()
    {
        await using var context = ExerciseDatabase.CreateContext(ExerciseDatabase.BenchmarkName);
        return (await QuoteQueries.WholeEntity(context, QuoteQueries.AuthorPrefix).ToListAsync()).Count;
    }

    [Benchmark(Description = "DTO projection (3 columns)")]
    public async Task<int> Projected()
    {
        await using var context = ExerciseDatabase.CreateContext(ExerciseDatabase.BenchmarkName);
        return (await QuoteQueries.Projected(context, QuoteQueries.AuthorPrefix).ToListAsync()).Count;
    }
}
