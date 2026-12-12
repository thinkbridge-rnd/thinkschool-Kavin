using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Middleware;
using Xunit;

namespace Quotes.Tests.Unit.Middleware;

// SQL Server's SqlException cannot be built in a unit test; its classification (1205 and
// -2) is tested against real SqlExceptions in Quotes.Tests.SqlServer.
public sealed class DatabaseFailureClassifierTests
{
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;
    private const int SqliteConstraint = 19;

    private static SqliteException Sqlite(int code) => new($"SQLite Error {code}.", code);

    [Fact]
    public void Classify_DirectSqliteBusy_IsTransient()
    {
        var failure = DatabaseFailureClassifier.Classify(Sqlite(SqliteBusy), isRead: false);

        failure.Should().Be(new DatabaseFailure(DatabaseFailureKind.Transient, "sqlite", SqliteBusy));
    }

    [Fact]
    public void Classify_SqliteBusyWrappedInDbUpdateException_IsTransient()
    {
        var wrapped = new DbUpdateException("save failed", Sqlite(SqliteBusy));

        var failure = DatabaseFailureClassifier.Classify(wrapped, isRead: false);

        failure.Should().NotBeNull();
        failure!.Kind.Should().Be(DatabaseFailureKind.Transient);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Classify_SqliteBusy_IsTransientForReadsAndWrites(bool isRead)
    {
        DatabaseFailureClassifier.Classify(Sqlite(SqliteBusy), isRead)!.Kind
            .Should().Be(DatabaseFailureKind.Transient);
    }

    [Theory]
    [InlineData(SqliteLocked)]      // not verified, so deliberately not classified
    [InlineData(SqliteConstraint)]  // a data error, not an availability error
    [InlineData(1)]                 // generic error
    public void Classify_OtherSqliteErrors_AreNotClassified(int code)
    {
        DatabaseFailureClassifier.Classify(Sqlite(code), isRead: false).Should().BeNull();
        DatabaseFailureClassifier.Classify(new DbUpdateException("x", Sqlite(code)), isRead: false).Should().BeNull();
    }

    [Fact]
    public void Classify_DbUpdateExceptionWithoutProviderCause_IsNotClassified()
    {
        // Not every DbUpdateException is transient.
        DatabaseFailureClassifier.Classify(new DbUpdateException("save failed"), isRead: false).Should().BeNull();
    }

    [Fact]
    public void Classify_OrdinaryException_IsNotClassified()
    {
        DatabaseFailureClassifier.Classify(new InvalidOperationException("bug"), isRead: false).Should().BeNull();
    }

    [Fact]
    public void Classify_CancellationWrappingSqliteBusy_IsNotClassified()
    {
        // Cancellation is never a database failure, even if a busy error is in its chain.
        var cancelled = new OperationCanceledException("cancelled", Sqlite(SqliteBusy));

        DatabaseFailureClassifier.Classify(cancelled, isRead: false).Should().BeNull();
    }

    [Fact]
    public void Classify_BusyErrorBeyondTheDepthLimit_IsNotClassified()
    {
        Exception chain = Sqlite(SqliteBusy);
        for (var i = 0; i < 10; i++)
            chain = new InvalidOperationException("wrapper", chain);

        DatabaseFailureClassifier.Classify(chain, isRead: false).Should().BeNull();
    }

    [Fact]
    public void Classify_NullException_Throws()
    {
        var act = () => DatabaseFailureClassifier.Classify(null!, isRead: false);

        act.Should().Throw<ArgumentNullException>();
    }
}
