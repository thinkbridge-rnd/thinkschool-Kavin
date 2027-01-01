using System.Data.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KeyGate.Access.Endpoints;

// Turns a database failure into 503. For key validation this is the fail-closed rule: when the
// database cannot answer, the key is neither accepted nor reported as invalid.
internal sealed class DatabaseUnavailableFilter(ILogger<DatabaseUnavailableFilter> logger) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (Exception ex) when (IsDatabaseFailure(ex))
        {
            // Only the exception is logged. Request headers (which carry the API key) are not.
            logger.LogError(ex, "The Access database is unavailable.");
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return Results.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "The service is temporarily unavailable.");
        }
    }

    // A write failure reaches us as DbUpdateException wrapping the provider exception.
    private static bool IsDatabaseFailure(Exception ex) =>
        ex is DbException || (ex is DbUpdateException { InnerException: DbException });
}
