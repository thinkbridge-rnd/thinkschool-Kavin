using System.Collections.Concurrent;
using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Logs;

namespace Quotes.Tests.Integration;

// Keeps a copy of every log record that reaches the host's OpenTelemetry logging pipeline,
// next to the Azure Monitor exporter, so a test sees exactly what would be exported.
internal sealed class LogRecordCollector : BaseProcessor<LogRecord>
{
    private readonly ConcurrentQueue<Entry> _entries = new();

    public IReadOnlyList<Entry> Entries => _entries.ToArray();

    // LogRecord objects are pooled and reused after export, so only copies are kept.
    public override void OnEnd(LogRecord data) =>
        _entries.Enqueue(new Entry(data.TraceId, data.SpanId, data.CategoryName ?? string.Empty,
            data.FormattedMessage ?? data.Body ?? string.Empty));

    public sealed record Entry(ActivityTraceId TraceId, ActivitySpanId SpanId, string Category, string Text);
}
