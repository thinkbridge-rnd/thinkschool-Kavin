using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using QueryProjectionExercise;
using Xunit;

namespace QueryProjectionExercise.Tests;

// Own database so these tests do not depend on the 10,000-row fixture: a tiny seed is enough
// to run a parameterized query and read the log.
public sealed class SensitiveDataLoggingTests : IAsyncLifetime
{
    private const string SecretLookingValue = "Author 04";
    private readonly string _db = $"{ExerciseDatabase.NamePrefix}_Test_{Guid.NewGuid():N}";

    public async ValueTask InitializeAsync() =>
        await ExerciseDatabase.RecreateAndSeedAsync(_db, 100, TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync() => await ExerciseDatabase.DropAsync(_db, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("development")] // the name must be chosen exactly: "Development"
    public async Task SensitiveDataLogging_OutsideDevelopment_IsDisabled(string? environment)
    {
        await using var context = ExerciseContextFactory.Create(_db, environment);

        ExerciseContextFactory.IsSensitiveDataLoggingEnabled(context).Should().BeFalse();
    }

    [Fact]
    public async Task SensitiveDataLogging_DevelopmentSelectedExplicitly_IsEnabled()
    {
        await using var context = ExerciseContextFactory.Create(_db, "Development");

        ExerciseContextFactory.IsSensitiveDataLoggingEnabled(context).Should().BeTrue();
    }

    [Fact]
    public async Task ParameterValuesInSqlLog_OutsideDevelopment_AreHidden()
    {
        var log = new SqlCapture();
        await using var context = ExerciseContextFactory.Create(_db, "Production", log);

        await QuoteQueries.Projected(context, SecretLookingValue).ToListAsync(TestContext.Current.CancellationToken);

        var message = log.Single();
        message.Should().Contain("'?'");
        message.Should().NotContain(SecretLookingValue);
    }

    [Fact]
    public async Task ParameterValuesInSqlLog_InDevelopment_AreShown()
    {
        var log = new SqlCapture();
        await using var context = ExerciseContextFactory.Create(_db, "Development", log);

        await QuoteQueries.Projected(context, SecretLookingValue).ToListAsync(TestContext.Current.CancellationToken);

        log.Single().Should().Contain(SecretLookingValue);
    }
}
