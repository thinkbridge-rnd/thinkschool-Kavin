namespace QuotesApi.BackgroundJobs;

public enum ReportJobStatus
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Cancelled
}

// One row per author. TotalTextLength is the sum of the quote text lengths.
public sealed record QuoteReportRow(string Author, int QuoteCount, long TotalTextLength);

public sealed record QuoteReport(
    DateTimeOffset GeneratedAt,
    int AuthorCount,
    int QuoteCount,
    IReadOnlyList<QuoteReportRow> Authors);

// An immutable snapshot of a job. The store replaces it on every change, so a reader never
// sees a half-updated job.
public sealed record ReportJob(
    Guid Id,
    string OwnerId,
    ReportJobStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt = null,
    DateTimeOffset? CompletedAt = null,
    QuoteReport? Report = null,
    string? Error = null)
{
    public bool IsFinished => Status is ReportJobStatus.Succeeded or ReportJobStatus.Failed or ReportJobStatus.Cancelled;
}
