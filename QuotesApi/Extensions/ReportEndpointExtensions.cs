using System.Security.Claims;
using QuotesApi.Authorization;
using QuotesApi.BackgroundJobs;

namespace QuotesApi.Extensions;

// Day 18: slow work runs outside the HTTP request.
//   POST /api/reports/quotes   queue a report, answer 202 Accepted with a job ID
//   GET  /api/reports/{jobId}  read the job's state (only its owner can)
// Both need the same permission as other writes (can-edit-quotes).
public static class ReportEndpointExtensions
{
    // Tells a client when to try again after a full queue.
    private const int RetryAfterSeconds = 5;

    public static WebApplication MapReportEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/reports").RequireAuthorization(AuthorizationPolicies.CanEditQuotes);

        group.MapPost("/quotes", QueueReport);
        group.MapGet("/{jobId:guid}", GetReport);

        return app;
    }

    private static IResult QueueReport(
        ClaimsPrincipal user,
        IOwnerResolver owners,
        IReportJobStore store,
        IReportJobQueue queue,
        HttpContext http)
    {
        // The owner comes from validated claims only, never from the request.
        var ownerId = owners.GetOwnerId(user);
        if (ownerId is null)
            return Results.Forbid();

        // Order matters: the record must exist before the worker can see the job ID.
        // If the queue then refuses the job, the record is removed again (no orphan).
        var job = store.Create(ownerId);
        var result = queue.TryEnqueue(job.Id);
        if (result != EnqueueResult.Accepted)
        {
            store.Remove(job.Id);
            http.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: result == EnqueueResult.QueueFull ? "The report queue is full." : "The service is shutting down.",
                detail: "The report was not queued. Try again later.");
        }

        var statusUrl = $"/api/reports/{job.Id}";
        return Results.Accepted(statusUrl, new ReportJobAccepted(job.Id, job.Status.ToString(), statusUrl));
    }

    private static IResult GetReport(Guid jobId, ClaimsPrincipal user, IOwnerResolver owners, IReportJobStore store)
    {
        var ownerId = owners.GetOwnerId(user);
        var job = store.Get(jobId);

        // 404 for both "no such job" and "someone else's job": a 403 would confirm that the ID exists.
        if (ownerId is null || job is null || !string.Equals(job.OwnerId, ownerId, StringComparison.Ordinal))
            return Results.NotFound();

        return Results.Ok(new ReportJobResponse(
            job.Id, job.Status.ToString(), job.CreatedAt, job.StartedAt, job.CompletedAt, job.Report, job.Error));
    }

    // The owner is not part of either response.
    public sealed record ReportJobAccepted(Guid JobId, string Status, string StatusUrl);

    public sealed record ReportJobResponse(
        Guid JobId,
        string Status,
        DateTimeOffset CreatedAt,
        DateTimeOffset? StartedAt,
        DateTimeOffset? CompletedAt,
        QuoteReport? Report,
        string? Error);
}
