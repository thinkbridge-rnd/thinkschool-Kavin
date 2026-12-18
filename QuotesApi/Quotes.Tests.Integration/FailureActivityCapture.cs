using System.Diagnostics;
using QuotesApi.Middleware;

namespace Quotes.Tests.Integration;

// Waits for the request activity of ONE request (selected by trace id, because activity
// listeners are process-wide and test hosts run in parallel) that the exception middleware
// tagged. A listener on the ASP.NET Core source makes the host create its request Activity
// even when telemetry export is off. Activities stop just after the response is sent, so the
// test awaits it with a bound instead of assuming it is already there.
//
// Send the request with the Traceparent header so the host's activity joins this trace.
internal sealed class FailureActivityCapture : IDisposable
{
    private readonly TaskCompletionSource<Activity> _tagged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ActivityListener _listener;
    private readonly ActivityTraceId _traceId = ActivityTraceId.CreateRandom();

    public FailureActivityCapture()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.TraceId == _traceId && activity.GetTagItem(ExceptionMiddleware.FailureKindTag) is not null)
                    _tagged.TrySetResult(activity);
            }
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public string Traceparent => $"00-{_traceId}-{ActivitySpanId.CreateRandom()}-01";

    public Task<Activity> NextAsync() => _tagged.Task.WaitAsync(TimeSpan.FromSeconds(10));

    public void Dispose() => _listener.Dispose();
}
