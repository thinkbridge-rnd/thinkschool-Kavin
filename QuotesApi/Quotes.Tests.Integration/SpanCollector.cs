using System.Collections.Concurrent;
using System.Diagnostics;
using OpenTelemetry;

namespace Quotes.Tests.Integration;

// Keeps every span that ends in memory. Added to a test host's TracerProvider, so it sees
// exactly what an exporter would. ActivitySource listeners are process-wide, so spans from
// other test hosts arrive too: tests always select their own spans by trace id.
internal sealed class SpanCollector : BaseProcessor<Activity>
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    private readonly ConcurrentQueue<Activity> _ended = new();
    private TaskCompletionSource _changed = NewSignal();

    public override void OnEnd(Activity activity)
    {
        _ended.Enqueue(activity);
        Interlocked.Exchange(ref _changed, NewSignal()).TrySetResult();
    }

    public IReadOnlyList<Activity> ForTrace(ActivityTraceId traceId) =>
        _ended.Where(span => span.TraceId == traceId).ToArray();

    // The server span ends last in this process, so once it has ended the request's whole
    // tree is here. Bounded: a missing span fails the test instead of hanging it.
    public Task<IReadOnlyList<Activity>> WaitForServerSpanAsync(ActivityTraceId traceId, CancellationToken ct) =>
        WaitForAsync(traceId, spans => spans.Any(span => span.Kind == ActivityKind.Server), ct);

    public async Task<IReadOnlyList<Activity>> WaitForAsync(
        ActivityTraceId traceId, Func<IReadOnlyList<Activity>, bool> isComplete, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(WaitTimeout);

        while (true)
        {
            // Read the signal before checking, so a span that ends in between is not missed.
            var changed = Volatile.Read(ref _changed);
            var spans = ForTrace(traceId);
            if (isComplete(spans))
                return spans;

            try
            {
                await changed.Task.WaitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"Trace {traceId} was not complete after {WaitTimeout.TotalSeconds:0} s; it has {spans.Count} span(s).");
            }
        }
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
