using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Models;

namespace QuotesApi.Middleware;

public class ExceptionMiddleware
{
    // A short, fixed hint for a busy database. Named so it is not a magic number.
    public const int RetryAfterSeconds = 5;

    public const string FailureKindTag = "quotes.db.failure.kind";
    public const string FailureCodeTag = "quotes.db.failure.code";

    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionMiddleware> _logger;

    public ExceptionMiddleware(
        RequestDelegate next,
        ILogger<ExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException)
            when (context.RequestAborted.IsCancellationRequested)
        {
            // The client disconnected, so nobody will read a response body.
            // This is normal client behaviour, not a server error.
            _logger.LogInformation("Request {Method} {Path} was cancelled by the client.",
                context.Request.Method, context.Request.Path);

            if (!context.Response.HasStarted)
                context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
        }
        catch (Exception ex)
        {
            // Only meaningful for the 503/500 database cases below. A timed-out read changed
            // nothing; a timed-out write has an unknown outcome (see DatabaseFailureClassifier).
            var databaseFailure = DatabaseFailureClassifier.Classify(
                ex, HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method));
            var classifiedTransient = databaseFailure is { Kind: DatabaseFailureKind.Transient };

            var (status, title, detail) = ex switch
            {
                BadHttpRequestException badRequest => (
                    badRequest.StatusCode, "Invalid request",
                    "The request could not be processed."),
                CollectionDomainException => (
                    StatusCodes.Status400BadRequest, "Collection rule violated", ex.Message),
                DbUpdateConcurrencyException => (
                    StatusCodes.Status409Conflict, "Conflict",
                    "The data changed while this request was being saved. Retry the request."),
                // Generic on purpose: no SQL, provider, path or error code reaches the client.
                _ when classifiedTransient => (
                    StatusCodes.Status503ServiceUnavailable, "Service Unavailable",
                    "The service is temporarily unable to process the request."),
                _ => (
                    StatusCodes.Status500InternalServerError, "Internal Server Error",
                    "An unexpected error occurred.")
            };

            // An earlier arm (400, 409, ...) may have won even though a database error sits in the
            // exception chain. Database-failure handling applies only to what fell through to
            // the 503 or 500 arms, so it never changes the log, tags or headers of those.
            if (status is not (StatusCodes.Status503ServiceUnavailable or StatusCodes.Status500InternalServerError))
                databaseFailure = null;

            var transientDatabaseFailure = databaseFailure is { Kind: DatabaseFailureKind.Transient };

            // Retry-After only when the endpoint is marked as verified retry-safe. Without the
            // marker (authentication endpoints, anything new) a 503 makes no promise.
            var advisesRetry = transientDatabaseFailure
                && context.GetEndpoint()?.Metadata.GetMetadata<DatabaseRetrySafeMetadata>() is not null;

            if (databaseFailure is not null)
                TagCurrentActivity(databaseFailure);

            if (transientDatabaseFailure)
            {
                // An expected, recoverable condition: provider and code are enough, and a stack
                // trace per event would only add noise. EF Core logs its own command-failure
                // event separately (Error level), so the failure is still visible there.
                _logger.LogWarning(
                    "Request {Method} {Path} failed with a transient database failure ({DatabaseProvider} error {DatabaseErrorCode}). Responded {StatusCode}; Retry-After advised: {RetryAfterAdvised}",
                    context.Request.Method, context.Request.Path,
                    databaseFailure!.Provider, databaseFailure.ErrorCode, status, advisesRetry);
            }
            else if (databaseFailure is { Kind: DatabaseFailureKind.UncertainWriteOutcome })
            {
                // Logged with the exception because the cause needs investigating. Never sent
                // to the client. A SQL Server test checks the logged text of a real command
                // timeout for SQL text, parameter values and the password; EF Core's own
                // command-failure event is the one that carries (redacted) SQL.
                _logger.LogError(ex,
                    "Database timeout on {Method} {Path} ({DatabaseProvider} error {DatabaseErrorCode}). The timeout does not show whether a change was committed: if it happened while saving, the change may or may not have been saved; if it happened during an earlier read, nothing was written. Responding HTTP 500 without Retry-After",
                    context.Request.Method, context.Request.Path,
                    databaseFailure.Provider, databaseFailure.ErrorCode);
            }
            else if (status == StatusCodes.Status500InternalServerError)
            {
                _logger.LogError(ex, "Unhandled exception for {Method} {Path}",
                    context.Request.Method, context.Request.Path);
            }
            else
            {
                _logger.LogWarning("Request {Method} {Path} failed with {StatusCode}: {Detail}",
                    context.Request.Method, context.Request.Path, status, detail);
            }

            if (context.Response.HasStarted)
                throw;

            context.Response.Clear();

            var problem = new ProblemDetails
            {
                Status = status,
                Title = title,
                Detail = detail,
                Instance = context.Request.Path.ToString()
            };

            context.Response.StatusCode = status;

            if (advisesRetry)
                context.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);

            await context.Response.WriteAsJsonAsync(
                problem,
                options: null,
                contentType: "application/problem+json",
                cancellationToken: context.RequestAborted);
        }
    }

    // Visible on the request's trace next to the 503/500 status. Kind and code only.
    private static void TagCurrentActivity(DatabaseFailure failure)
    {
        var activity = Activity.Current;
        activity?.SetTag(FailureKindTag, failure.Kind == DatabaseFailureKind.Transient ? "transient" : "uncertain_write_outcome");
        activity?.SetTag(FailureCodeTag, failure.ErrorCode);
    }
}
