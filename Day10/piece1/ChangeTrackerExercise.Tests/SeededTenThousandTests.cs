using ChangeTrackerExercise;
using FluentAssertions;
using Xunit;

namespace ChangeTrackerExercise.Tests;

// Read-only tests over one shared database seeded with the exact benchmark data set.
public sealed class SeededTenThousandFixture : IAsyncLifetime
{
    public string Database { get; } = $"{ExerciseDatabase.NamePrefix}_Test_{Guid.NewGuid():N}";

    public async ValueTask InitializeAsync() =>
        await ExerciseDatabase.RecreateAndSeedAsync(Database, ExerciseDatabase.BenchmarkQuoteCount, TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync() => await ExerciseDatabase.DropAsync(Database, TestContext.Current.CancellationToken);
}

public sealed class SeededTenThousandTests : IClassFixture<SeededTenThousandFixture>
{
    private readonly string _db;

    public SeededTenThousandTests(SeededTenThousandFixture fixture) => _db = fixture.Database;

    [Fact]
    public async Task Seed_BenchmarkDataSet_HasExactlyTenThousandDeterministicQuotes()
    {
        await using var context = ExerciseDatabase.CreateContext(_db);

        var quotes = await QueryVariants.NoTrackingAsync(context, TestContext.Current.CancellationToken);

        quotes.Should().HaveCount(10_000);
        quotes.Select(q => q.Id).Should().Equal(Enumerable.Range(1, 10_000));
        quotes[0].Author.Should().Be("Author 001");
        quotes[0].Text.Should().Be("Seed quote number 00001");
        quotes[9_999].Text.Should().Be("Seed quote number 10000");
    }

    [Fact]
    public async Task TrackedQuery_TenThousandRows_TracksEveryEntity()
    {
        await using var context = ExerciseDatabase.CreateContext(_db);

        var quotes = await QueryVariants.TrackedAsync(context, TestContext.Current.CancellationToken);

        quotes.Should().HaveCount(10_000);
        context.ChangeTracker.Entries().Should().HaveCount(10_000);
    }

    [Fact]
    public async Task NoTrackingQuery_TenThousandRows_TracksNothing()
    {
        await using var context = ExerciseDatabase.CreateContext(_db);

        var quotes = await QueryVariants.NoTrackingAsync(context, TestContext.Current.CancellationToken);

        quotes.Should().HaveCount(10_000);
        context.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task Queries_TrackedAndNoTracking_ReturnIdenticalRecords()
    {
        await using var trackedContext = ExerciseDatabase.CreateContext(_db);
        await using var untrackedContext = ExerciseDatabase.CreateContext(_db);

        var tracked = await QueryVariants.TrackedAsync(trackedContext, TestContext.Current.CancellationToken);
        var untracked = await QueryVariants.NoTrackingAsync(untrackedContext, TestContext.Current.CancellationToken);

        tracked.Should().BeEquivalentTo(untracked, options => options.WithStrictOrdering());
        tracked.Should().NotIntersectWith(untracked);   // equal data, but different instances
    }
}
