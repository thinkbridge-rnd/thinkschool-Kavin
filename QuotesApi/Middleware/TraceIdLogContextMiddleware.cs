using System.Diagnostics;
using QuotesApi.Extensions;
using Serilog.Context;

namespace QuotesApi.Middleware;

// Adds the request's trace id to every log event written while the request runs.
// The id is for correlating logs only: a client can choose it (traceparent header),
// so it must never be used for security or authorization decisions.
public sealed class TraceIdLogContextMiddleware
{
    private readonly RequestDelegate _next;

    public TraceIdLogContextMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // ASP.NET Core starts an Activity for each request, so this matches the @tr
        // field Serilog records. TraceIdentifier covers the case where no Activity exists.
        var traceId = Activity.Current?.TraceId.ToHexString() ?? context.TraceIdentifier;

        // LogContext is AsyncLocal: the property flows through every await in this
        // request only, and disposing the scope removes it when the request ends.
        using (LogContext.PushProperty(LoggingExtensions.TraceIdProperty, traceId))
        {
            await _next(context);
        }
    }
}
