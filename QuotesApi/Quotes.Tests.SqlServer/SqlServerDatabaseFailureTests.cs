using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Quotes.Tests.Integration;
using QuotesApi.Middleware;
using QuotesApi.Models;
using Serilog.Events;
using Xunit;

namespace Quotes.Tests.SqlServer;

// Two kinds of test, named so that the name says what is proven:
//
//  * Injected*: a REAL SqlException (deadlock 1205 or timeout -2, raised by SQL Server on
//    another connection) is thrown from an interceptor before the request's own command
//    runs. This proves classification, the HTTP mapping, logging and trace tags for real
//    exception shapes. It does NOT prove anything about rollback: nothing was sent to the
//    database by the request.
//  * Real*: a lock held by a second connection makes the API's own command block until the
//    SqlClient command timeout. Those tests check the data afterwards.
//
// Neither kind exercises a failure during COMMIT, so commit-phase uncertainty is not tested
// here (see RELIABILITY.md).
public sealed class SqlServerDatabaseFailureTests(SqlServerContainerFixture sqlServer) : IAsyncDisposable
{
    private const int DeadlockVictim = 1205;
    private const int CommandTimeout = -2;
    private readonly SqlServerApiFactory _factory = new(sqlServer);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task InjectedDeadlock_OnQuoteCreate_Returns503WithRetryAfter_AndRecordsWarningAndTraceTags()
    {
        // Arrange
        using var client = await _factory.CreateAuthenticatedClientAsync("ada@example.test", Ct);
        var deadlock = await ProduceRealSqlErrorAsync(DeadlockVictim);
        using var capture = new FailureActivityCapture();
        client.DefaultRequestHeaders.Add("traceparent", capture.Traceparent);
        using var failure = _factory.DatabaseFailure.Arm(() => deadlock);

        // Act
        using var response = await client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Lost the deadlock."), Ct);
        var activity = await capture.NextAsync();

        // Assert: client contract
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        response.Headers.GetValues("Retry-After").Should().ContainSingle().Which.Should().Be(ExceptionMiddleware.RetryAfterSeconds.ToString());
        await AssertGenericBodyAsync(response);

        // Assert: Warning event with the exact structured code, no exception object
        var warning = MiddlewareEvents().Should().ContainSingle().Subject;
        warning.Level.Should().Be(LogEventLevel.Warning);
        warning.Exception.Should().BeNull();
        ErrorCodeOf(warning).Should().Be(DeadlockVictim);
        PropertyOf(warning, "DatabaseProvider").Should().Be("sqlserver");

        // Assert: trace tags
        activity.GetTagItem(ExceptionMiddleware.FailureKindTag).Should().Be("transient");
        activity.GetTagItem(ExceptionMiddleware.FailureCodeTag).Should().Be(DeadlockVictim);
    }

    [Fact]
    public async Task InjectedDeadlock_OnAuthenticationEndpoint_Returns503WithoutRetryAfter()
    {
        // Arrange: the user exists after the first login.
        using var client = await _factory.CreateAuthenticatedClientAsync("ada@example.test", Ct);
        var deadlock = await ProduceRealSqlErrorAsync(DeadlockVictim);
        using var failure = _factory.DatabaseFailure.Arm(() => deadlock);

        // Act
        using var anonymous = _factory.CreateClient();
        using var response = await anonymous.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest("ada@example.test", "irrelevant-password"), Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        response.Headers.Contains("Retry-After").Should().BeFalse();
    }

    [Fact]
    public async Task InjectedCommandTimeout_OnRead_Returns503WithRetryAfter()
    {
        // Arrange: a timed-out read changed nothing, so it is transient.
        using var client = await _factory.CreateAuthenticatedClientAsync("ada@example.test", Ct);
        var timeout = await ProduceRealSqlErrorAsync(CommandTimeout);
        using var failure = _factory.DatabaseFailure.Arm(() => timeout);

        // Act
        using var response = await client.GetAsync("/api/quotes", Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        response.Headers.GetValues("Retry-After").Should().ContainSingle();
    }

    [Fact]
    public async Task InjectedCommandTimeout_OnWrite_StaysHttp500_AndRecordsErrorAndTraceTags()
    {
        // Arrange: a timeout on a write gives no retry promise.
        using var client = await _factory.CreateAuthenticatedClientAsync("ada@example.test", Ct);
        var timeout = await ProduceRealSqlErrorAsync(CommandTimeout);
        using var capture = new FailureActivityCapture();
        client.DefaultRequestHeaders.Add("traceparent", capture.Traceparent);
        using var failure = _factory.DatabaseFailure.Arm(() => timeout);

        // Act
        using var response = await client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Outcome unknown."), Ct);
        var activity = await capture.NextAsync();

        // Assert: client contract
        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Headers.Contains("Retry-After").Should().BeFalse();
        await AssertGenericBodyAsync(response);

        // Assert: Error event with the exception, the exact code and the trace tags
        AssertUncertainOutcomeLogged(sqlServer, _factory, "Outcome unknown.");
        activity.GetTagItem(ExceptionMiddleware.FailureKindTag).Should().Be("uncertain_write_outcome");
        activity.GetTagItem(ExceptionMiddleware.FailureCodeTag).Should().Be(CommandTimeout);
    }

    private IEnumerable<LogEvent> MiddlewareEvents() =>
        _factory.Logs.Events.Where(e => CapturingLogSink.CategoryOf(e) == typeof(ExceptionMiddleware).FullName);

    internal static int ErrorCodeOf(LogEvent logEvent) =>
        (int)((ScalarValue)logEvent.Properties["DatabaseErrorCode"]).Value!;

    internal static string? PropertyOf(LogEvent logEvent, string name) =>
        ((ScalarValue)logEvent.Properties[name]).Value as string;

    // The Error event of an uncertain outcome carries the exception for diagnosis. Its text
    // must hold no SQL, no submitted value and no credentials.
    internal static void AssertUncertainOutcomeLogged(
        SqlServerContainerFixture sqlServer, SqlServerApiFactory factory, string submittedText)
    {
        var events = factory.Logs.Events
            .Where(e => CapturingLogSink.CategoryOf(e) == typeof(ExceptionMiddleware).FullName)
            .ToList();
        var error = events.Should().ContainSingle().Subject;
        error.Level.Should().Be(LogEventLevel.Error);
        // EF Core wraps the provider exception when a save fails.
        error.Exception.Should().BeOfType<DbUpdateException>().Which.InnerException.Should().BeOfType<SqlException>();
        ErrorCodeOf(error).Should().Be(CommandTimeout);
        PropertyOf(error, "DatabaseProvider").Should().Be("sqlserver");

        var password = new SqlConnectionStringBuilder(sqlServer.ConnectionStringFor(factory.DatabaseName)).Password;
        password.Should().NotBeNullOrEmpty("the leak check below needs a real secret to look for");
        var text = $"{error.RenderMessage()} {error.Exception}";
        text.Should().NotContainAny("INSERT", "UPDATE", submittedText, password);
    }

    private static async Task AssertGenericBodyAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.Should().NotContainAny("deadlock", "Deadlock", "SqlException", "timeout", "Timeout", "Transaction");
    }

    // Makes SQL Server itself raise the error, so the SqlException is genuine. The scratch
    // tables live in this test's own database, which is dropped when the factory is disposed.
    private async Task<SqlException> ProduceRealSqlErrorAsync(int expectedNumber)
    {
        using var starter = _factory.CreateClient(); // starts the host, so the database exists
        var connectionString = sqlServer.ConnectionStringFor(_factory.DatabaseName);
        await ExecuteAsync(connectionString,
            "IF OBJECT_ID('FaultA') IS NULL CREATE TABLE FaultA(Id INT PRIMARY KEY, V INT);" +
            "IF OBJECT_ID('FaultB') IS NULL CREATE TABLE FaultB(Id INT PRIMARY KEY, V INT);" +
            "IF NOT EXISTS (SELECT 1 FROM FaultA) INSERT FaultA VALUES (1, 0);" +
            "IF NOT EXISTS (SELECT 1 FROM FaultB) INSERT FaultB VALUES (1, 0);");

        var error = expectedNumber == DeadlockVictim
            ? await ProduceDeadlockAsync(connectionString)
            : await ProduceTimeoutAsync(connectionString);

        error.Number.Should().Be(expectedNumber, "the test must throw the error it claims to");
        return error;
    }

    // Two transactions lock the tables in opposite order. SQL Server picks one as the victim.
    private static async Task<SqlException> ProduceDeadlockAsync(string connectionString)
    {
        using var barrier = new Barrier(2);
        async Task<SqlException?> Worker(string first, string second)
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(Ct);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(Ct);
            try
            {
                await ExecuteAsync(connection, transaction, $"UPDATE {first} SET V = V + 1");
                barrier.SignalAndWait(TimeSpan.FromSeconds(20), Ct)
                    .Should().BeTrue("both transactions must hold their first lock before either asks for the second");
                await ExecuteAsync(connection, transaction, $"UPDATE {second} SET V = V + 1");
                await transaction.CommitAsync(Ct);
                return null;
            }
            catch (SqlException ex) when (ex.Number == DeadlockVictim)
            {
                return ex;
            }
        }

        var results = await Task.WhenAll(Task.Run(() => Worker("FaultA", "FaultB"), Ct), Task.Run(() => Worker("FaultB", "FaultA"), Ct));
        return results.Single(result => result is not null)!;
    }

    // One connection holds an exclusive table lock; a write with a 1 s command timeout cannot proceed.
    private static async Task<SqlException> ProduceTimeoutAsync(string connectionString)
    {
        await using var holder = new SqlConnection(connectionString);
        await holder.OpenAsync(Ct);
        await using var transaction = (SqlTransaction)await holder.BeginTransactionAsync(Ct);
        await ExecuteAsync(holder, transaction, "SELECT COUNT(*) FROM FaultA WITH (TABLOCKX, HOLDLOCK)");

        await using var blockedWriter = new SqlConnection(connectionString);
        await blockedWriter.OpenAsync(Ct);
        await using var command = new SqlCommand("INSERT FaultA VALUES (2, 0)", blockedWriter) { CommandTimeout = 1 };
        var thrown = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync(Ct));
        await transaction.RollbackAsync(Ct);
        return thrown;
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await ExecuteAsync(connection, null, sql);
    }

    private static async Task ExecuteAsync(SqlConnection connection, SqlTransaction? transaction, string sql)
    {
        await using var command = new SqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();
}

// The API's own command blocks behind a lock held by another connection until the SqlClient
// command timeout (3 s here) ends it. The server's own wait (dm_exec_requests) is observed
// before the request is allowed to finish, so a test cannot pass without the command having
// really blocked.
public sealed class SqlServerRealTimeoutTests(SqlServerContainerFixture sqlServer) : IAsyncDisposable
{
    private const int CommandTimeout = -2;
    private readonly SqlServerApiFactory _factory = new(sqlServer) { CommandTimeoutSeconds = 3 };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string ConnectionString => sqlServer.ConnectionStringFor(_factory.DatabaseName);

    [Fact]
    public async Task RealCommandTimeout_OnRead_Returns503WithRetryAfter_ThenRecoversAfterTheLockIsReleased()
    {
        // Arrange: a quote exists. A schema-modification lock is used because the test
        // database reads with row versioning (is_read_committed_snapshot_on was 1 when
        // checked), so an exclusive row/table lock does not block a plain SELECT.
        using var client = await _factory.CreateAuthenticatedClientAsync("ada@example.test", Ct);
        using (var created = await client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Exists before the lock."), Ct))
            created.StatusCode.Should().Be(HttpStatusCode.Created);

        await using var tableLock = await TableLock.AcquireAsync(ConnectionString, "ALTER TABLE Quotes ADD LockProbe int NULL");

        // Act: the read starts, and is observed waiting on the lock before it is awaited.
        var pending = client.GetAsync("/api/quotes", Ct);
        await WaitUntilBlockedBySpidAsync(pending, tableLock.Spid);
        using var blocked = await pending;
        await tableLock.ReleaseAsync();
        using var recovered = await client.GetAsync("/api/quotes", Ct);

        // Assert
        blocked.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        blocked.Headers.GetValues("Retry-After").Should().ContainSingle();
        var warning = _factory.Logs.Events.Single(e => CapturingLogSink.CategoryOf(e) == typeof(ExceptionMiddleware).FullName);
        warning.Level.Should().Be(LogEventLevel.Warning);
        SqlServerDatabaseFailureTests.ErrorCodeOf(warning).Should().Be(CommandTimeout);
        recovered.StatusCode.Should().Be(HttpStatusCode.OK);
        (await recovered.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct))!
            .Should().ContainSingle().Which.Text.Should().Be("Exists before the lock.");
    }

    [Fact]
    public async Task RealCommandTimeout_OnWriteWaitingForALock_Returns500AndTheWriteIsNotSaved()
    {
        // Arrange
        using var client = await _factory.CreateAuthenticatedClientAsync("ada@example.test", Ct);
        await using var tableLock = await TableLock.AcquireAsync(ConnectionString, "SELECT COUNT(*) FROM Quotes WITH (TABLOCKX, HOLDLOCK)");
        const string text = "Waited for the lock and timed out.";
        using var capture = new FailureActivityCapture();
        client.DefaultRequestHeaders.Add("traceparent", capture.Traceparent);

        // Act: the INSERT is observed waiting on the lock, then times out.
        var pending = client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", text), Ct);
        await WaitUntilBlockedBySpidAsync(pending, tableLock.Spid);
        using var timedOut = await pending;
        var activity = await capture.NextAsync();
        await tableLock.ReleaseAsync();

        // Assert: conservative 500, no Retry-After, an Error event and trace tags for the uncertain outcome
        activity.GetTagItem(ExceptionMiddleware.FailureKindTag).Should().Be("uncertain_write_outcome");
        activity.GetTagItem(ExceptionMiddleware.FailureCodeTag).Should().Be(CommandTimeout);
        timedOut.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        timedOut.Headers.Contains("Retry-After").Should().BeFalse();
        SqlServerDatabaseFailureTests.AssertUncertainOutcomeLogged(sqlServer, _factory, text);

        // Assert: after the lock is gone the abandoned INSERT did not run (no late write),
        // and the service works again. This covers a timeout while WAITING for a lock; it
        // says nothing about a timeout during COMMIT.
        (await _factory.WithDbContextAsync(db => db.Quotes.CountAsync(Ct))).Should().Be(0);
        using var recovered = await client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Saved after recovery."), Ct);
        recovered.StatusCode.Should().Be(HttpStatusCode.Created);
        (await _factory.WithDbContextAsync(db => db.Quotes.SingleAsync(Ct))).Text.Should().Be("Saved after recovery.");
    }

    private Task WaitUntilBlockedBySpidAsync(Task request, int blockerSpid) =>
        BlockedRequestWatcher.WaitUntilBlockedAsync(ConnectionString, blockerSpid, request, BlockedRequestWatcher.DefaultDeadline, Ct);

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    // A transaction on its own connection that takes a lock and holds it until released or disposed.
    private sealed class TableLock : IAsyncDisposable
    {
        private readonly SqlConnection _connection;
        private SqlTransaction? _transaction;

        private TableLock(SqlConnection connection, SqlTransaction transaction, int spid)
        {
            _connection = connection;
            _transaction = transaction;
            Spid = spid;
        }

        public int Spid { get; }

        public static async Task<TableLock> AcquireAsync(string connectionString, string lockingSql)
        {
            var connection = new SqlConnection(connectionString);
            try
            {
                await connection.OpenAsync(Ct);
                var transaction = (SqlTransaction)await connection.BeginTransactionAsync(Ct);
                await using (var command = new SqlCommand(lockingSql, connection, transaction))
                    await command.ExecuteNonQueryAsync(Ct);
                await using var spidCommand = new SqlCommand("SELECT @@SPID", connection, transaction);
                var spid = Convert.ToInt32(await spidCommand.ExecuteScalarAsync(Ct));
                return new TableLock(connection, transaction, spid);
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
        }

        // Rolling back also undoes the schema probe, so nothing persists.
        public async Task ReleaseAsync()
        {
            if (_transaction is null)
                return;
            await _transaction.RollbackAsync(Ct);
            await _transaction.DisposeAsync();
            _transaction = null;
        }

        public async ValueTask DisposeAsync()
        {
            if (_transaction is not null)
                await _transaction.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}

// The synchronisation helper itself: it must fail within its deadline, not hang.
public sealed class BlockedRequestWatcherTests(SqlServerContainerFixture sqlServer) : IAsyncDisposable
{
    private readonly SqlServerApiFactory _factory = new(sqlServer);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WaitUntilBlocked_WhenNothingIsBlocked_FailsWithinTheDeadline()
    {
        // Arrange: the database exists; no session blocks anything.
        using var starter = _factory.CreateClient();
        var neverCompletes = new TaskCompletionSource().Task;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();

        // Act
        var thrown = await Assert.ThrowsAsync<Xunit.Sdk.XunitException>(() => BlockedRequestWatcher.WaitUntilBlockedAsync(
            sqlServer.ConnectionStringFor(_factory.DatabaseName), blockerSpid: 1, neverCompletes, TimeSpan.FromSeconds(1), Ct));

        // Assert: the message names the deadline, and the wait ended near it (generous upper bound).
        thrown.Message.Should().Contain("within 1 s");
        elapsed.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(8));
    }

    [Fact]
    public async Task WaitUntilBlocked_WhenTheRequestAlreadyFinished_FailsImmediately()
    {
        using var starter = _factory.CreateClient();

        var thrown = await Assert.ThrowsAsync<Xunit.Sdk.XunitException>(() => BlockedRequestWatcher.WaitUntilBlockedAsync(
            sqlServer.ConnectionStringFor(_factory.DatabaseName), blockerSpid: 1, Task.CompletedTask, TimeSpan.FromSeconds(30), Ct));

        thrown.Message.Should().Contain("without waiting");
    }

    [Fact]
    public async Task WaitUntilBlocked_WhenTheTestIsCancelled_PropagatesCancellationInsteadOfADeadlineFailure()
    {
        using var starter = _factory.CreateClient();
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BlockedRequestWatcher.WaitUntilBlockedAsync(
            sqlServer.ConnectionStringFor(_factory.DatabaseName), blockerSpid: 1, new TaskCompletionSource().Task, TimeSpan.FromSeconds(30), cancelled.Token));
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();
}
