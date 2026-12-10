using System.Collections.Concurrent;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace Quotes.Tests.Integration;

// Keeps every Serilog event in memory so a test can check what the app wrote. The
// factory registers it in DI, where AddSerilogLogging's ReadFrom.Services finds it.
internal sealed class CapturingLogSink : ILogEventSink
{
    // ":l" renders string values without quotes, as Microsoft.Extensions.Logging did.
    private static readonly MessageTemplateTextFormatter MessageFormatter = new("{Message:l}");

    private readonly ConcurrentQueue<LogEvent> _events = new();

    public IReadOnlyList<LogEvent> Events => _events.ToArray();

    // Category is the SourceContext (the ILogger category). Text holds the rendered
    // message, every property as Key=Value and the exception, so a secret cannot hide
    // in a log property.
    public IReadOnlyList<(string Category, string Text)> Entries =>
        Events.Select(logEvent => (CategoryOf(logEvent), TextOf(logEvent))).ToArray();

    public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);

    public static string CategoryOf(LogEvent logEvent) =>
        logEvent.Properties.TryGetValue("SourceContext", out var value) && value is ScalarValue { Value: string category }
            ? category
            : string.Empty;

    // The raw value for scalars (no quotes or escaping), so a test can search for an
    // exact secret; structured values use Serilog's own rendering.
    public static string? ValueOf(LogEvent logEvent, string property) =>
        !logEvent.Properties.TryGetValue(property, out var value) ? null
        : value is ScalarValue scalar ? Convert.ToString(scalar.Value, System.Globalization.CultureInfo.InvariantCulture)
        : value.ToString();

    private static string TextOf(LogEvent logEvent)
    {
        using var message = new StringWriter();
        MessageFormatter.Format(logEvent, message);

        var values = string.Join(" ", logEvent.Properties.Keys.Select(key => $"{key}={ValueOf(logEvent, key)}"));
        return $"{message} {values} {logEvent.Exception}";
    }
}
