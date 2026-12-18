using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using QuotesApi.Middleware;
using Xunit;

namespace Quotes.Tests.Unit.Middleware;

// ExceptionMiddleware only: the exception is thrown by a stub endpoint, so each case is
// exact. End-to-end behaviour on the real endpoints is in Quotes.Tests.Integration.
public sealed class ExceptionMiddlewareDatabaseFailureTests
{
    private readonly ListLogger _logger = new();

    // The message carries a path and provider text on purpose: none of it may reach the client.
    private static SqliteException Busy() => new("SQLite Error 5: database is locked. C:\\secret\\path\\quotes.db", 5);

    private async Task<(DefaultHttpContext Context, string Body)> RunAsync(
        Exception toThrow, bool markedRetrySafe, string method = "POST", bool noEndpoint = false, bool aborted = false)
    {
        using var cts = new CancellationTokenSource();
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = "/api/quotes";
        context.Response.Body = new MemoryStream();
        context.RequestAborted = cts.Token;
        if (!noEndpoint)
        {
            var metadata = markedRetrySafe
                ? new EndpointMetadataCollection(DatabaseRetrySafeMetadata.Instance)
                : EndpointMetadataCollection.Empty;
            context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, metadata, "stub"));
        }

        if (aborted)
            cts.Cancel();

        var middleware = new ExceptionMiddleware(_ => throw toThrow, _logger);
        await middleware.InvokeAsync(context);

        context.Response.Body.Position = 0;
        return (context, await new StreamReader(context.Response.Body, Encoding.UTF8).ReadToEndAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Invoke_TransientFailureOnMarkedEndpoint_Returns503WithRetryAfter()
    {
        var (context, body) = await RunAsync(new DbUpdateException("save", Busy()), markedRetrySafe: true);

        context.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        context.Response.Headers.RetryAfter.ToString().Should().Be(ExceptionMiddleware.RetryAfterSeconds.ToString());
        context.Response.ContentType.Should().StartWith("application/problem+json");
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(503);
        problem.RootElement.GetProperty("title").GetString().Should().Be("Service Unavailable");
    }

    [Fact]
    public async Task Invoke_TransientFailureOnMarkedEndpoint_ResponseLeaksNothingFromTheException()
    {
        var (_, body) = await RunAsync(new DbUpdateException("save", Busy()), markedRetrySafe: true);

        body.Should().NotContainAny("sqlite", "SQLite", "locked", "secret", "quotes.db", "Error 5");
    }

    [Fact]
    public async Task Invoke_TransientFailureOnUnmarkedEndpoint_Returns503WithoutRetryAfter()
    {
        var (context, _) = await RunAsync(new DbUpdateException("save", Busy()), markedRetrySafe: false);

        context.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        context.Response.Headers.ContainsKey("Retry-After").Should().BeFalse();
    }

    [Fact]
    public async Task Invoke_TransientFailureWithNoEndpoint_DefaultsToNoRetryAfter()
    {
        var (context, _) = await RunAsync(Busy(), markedRetrySafe: false, noEndpoint: true);

        context.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        context.Response.Headers.ContainsKey("Retry-After").Should().BeFalse();
    }

    [Fact]
    public async Task Invoke_TransientFailure_LogsAWarningWithoutTheExceptionObject()
    {
        await RunAsync(Busy(), markedRetrySafe: true);

        var entry = _logger.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Exception.Should().BeNull();
        // The structured properties, not substrings of the rendered text.
        entry.Properties["DatabaseErrorCode"].Should().Be(5);
        entry.Properties["DatabaseProvider"].Should().Be("sqlite");
        entry.Properties["StatusCode"].Should().Be(StatusCodes.Status503ServiceUnavailable);
        entry.Properties["RetryAfterAdvised"].Should().Be(true);
        entry.Message.Should().NotContain("secret");
    }

    [Fact]
    public async Task Invoke_TransientFailureOnUnmarkedEndpoint_LogsThatNoRetryWasAdvised()
    {
        await RunAsync(Busy(), markedRetrySafe: false);

        _logger.Entries.Should().ContainSingle().Which.Properties["RetryAfterAdvised"].Should().Be(false);
    }

    [Fact]
    public async Task Invoke_TransientFailure_TagsTheCurrentActivityWithKindAndCode()
    {
        using var source = new ActivitySource("test.exception-middleware");
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == source.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        using var activity = source.StartActivity("request");

        await RunAsync(new DbUpdateException("save", Busy()), markedRetrySafe: true);

        activity.Should().NotBeNull();
        activity!.GetTagItem(ExceptionMiddleware.FailureKindTag).Should().Be("transient");
        activity.GetTagItem(ExceptionMiddleware.FailureCodeTag).Should().Be(5);
    }

    [Theory]
    [InlineData("unexpected")]
    [InlineData("conflict")]
    public async Task Invoke_NotAClassifiedFailure_LeavesTheActivityUntagged(string kind)
    {
        using var source = new ActivitySource("test.exception-middleware");
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == source.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        using var activity = source.StartActivity("request");
        // A 409 wins over a busy error in its chain, so it must not be tagged as a database failure.
        Exception toThrow = kind == "conflict" ? new DbUpdateConcurrencyException("c", Busy()) : new InvalidOperationException("bug");

        await RunAsync(toThrow, markedRetrySafe: true);

        activity!.GetTagItem(ExceptionMiddleware.FailureKindTag).Should().BeNull();
        activity.GetTagItem(ExceptionMiddleware.FailureCodeTag).Should().BeNull();
    }

    [Fact]
    public async Task Invoke_UnexpectedException_StaysHttp500AndLogsAnError()
    {
        var (context, body) = await RunAsync(new InvalidOperationException("bug"), markedRetrySafe: true);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        context.Response.Headers.ContainsKey("Retry-After").Should().BeFalse();
        body.Should().NotContain("bug");
        var entry = _logger.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Error);
        entry.Exception.Should().BeOfType<InvalidOperationException>();
    }

    [Fact]
    public async Task Invoke_UnclassifiedDatabaseError_StaysHttp500AndLogsAnError()
    {
        // A constraint violation is a data problem, not an availability problem.
        var unclassified = new DbUpdateException("save", new SqliteException("constraint", 19));

        var (context, _) = await RunAsync(unclassified, markedRetrySafe: true);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        context.Response.Headers.ContainsKey("Retry-After").Should().BeFalse();
        _logger.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Error);
    }

    [Fact]
    public async Task Invoke_ConcurrencyConflictWrappingBusy_StaysHttp409()
    {
        // The existing 409 mapping keeps precedence over database failure classification.
        var (context, _) = await RunAsync(new DbUpdateConcurrencyException("conflict", Busy()), markedRetrySafe: true);

        context.Response.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        context.Response.Headers.ContainsKey("Retry-After").Should().BeFalse();
    }

    [Fact]
    public async Task Invoke_ClientCancellation_StaysHttp499WithNoBodyAndNoRetryAfter()
    {
        var (context, body) = await RunAsync(new OperationCanceledException(), markedRetrySafe: true, aborted: true);

        context.Response.StatusCode.Should().Be(StatusCodes.Status499ClientClosedRequest);
        body.Should().BeEmpty();
        context.Response.Headers.ContainsKey("Retry-After").Should().BeFalse();
        _logger.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Information);
    }

    private sealed class ListLogger : ILogger<ExceptionMiddleware>
    {
        public List<(LogLevel Level, string Message, Exception? Exception, Dictionary<string, object?> Properties)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception), exception,
                state is IEnumerable<KeyValuePair<string, object?>> pairs
                    ? pairs.ToDictionary(pair => pair.Key, pair => pair.Value)
                    : []));
    }
}
