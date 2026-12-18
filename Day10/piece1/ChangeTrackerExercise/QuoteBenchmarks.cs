using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using BenchmarkDotNet.Jobs;

namespace ChangeTrackerExercise;

// Both benchmarks create and dispose a fresh context per call and read the same database with
// the same ORDER BY, so the only difference is change tracking. Seeding happens before
// BenchmarkDotNet starts (Program "bench"); GlobalSetup only verifies the data.
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Throughput, warmupCount: 5, iterationCount: 20)]
public class QuoteBenchmarks
{
    [GlobalSetup]
    public async Task VerifyDataAndEquivalence()
    {
        await using var tracked = ExerciseDatabase.CreateContext(ExerciseDatabase.BenchmarkName);
        await using var untracked = ExerciseDatabase.CreateContext(ExerciseDatabase.BenchmarkName);

        var withTracking = await QueryVariants.TrackedAsync(tracked);
        var withoutTracking = await QueryVariants.NoTrackingAsync(untracked);

        if (withTracking.Count != ExerciseDatabase.BenchmarkQuoteCount || withoutTracking.Count != ExerciseDatabase.BenchmarkQuoteCount)
            throw new InvalidOperationException($"Expected {ExerciseDatabase.BenchmarkQuoteCount} rows; got {withTracking.Count} and {withoutTracking.Count}.");

        for (var i = 0; i < withTracking.Count; i++)
        {
            var a = withTracking[i];
            var b = withoutTracking[i];
            if (a.Id != b.Id || a.Author != b.Author || a.Text != b.Text || a.IsDeleted != b.IsDeleted || a.OwnerId != b.OwnerId)
                throw new InvalidOperationException($"The two queries differ at index {i}.");
        }

        var trackedEntries = tracked.ChangeTracker.Entries().Count();
        var untrackedEntries = untracked.ChangeTracker.Entries().Count();
        if (trackedEntries != ExerciseDatabase.BenchmarkQuoteCount || untrackedEntries != 0)
            throw new InvalidOperationException($"Unexpected ChangeTracker counts: tracked={trackedEntries}, no-tracking={untrackedEntries}.");

        Console.WriteLine($"// Verified: both queries return the same {withTracking.Count} rows; ChangeTracker entries tracked={trackedEntries}, no-tracking={untrackedEntries}.");
    }

    [Benchmark(Baseline = true, Description = "AsTracking().ToListAsync()")]
    public async Task<int> Tracking()
    {
        await using var context = ExerciseDatabase.CreateContext(ExerciseDatabase.BenchmarkName);
        return (await QueryVariants.TrackedAsync(context)).Count;
    }

    [Benchmark(Description = "AsNoTracking().ToListAsync()")]
    public async Task<int> NoTracking()
    {
        await using var context = ExerciseDatabase.CreateContext(ExerciseDatabase.BenchmarkName);
        return (await QueryVariants.NoTrackingAsync(context)).Count;
    }
}
