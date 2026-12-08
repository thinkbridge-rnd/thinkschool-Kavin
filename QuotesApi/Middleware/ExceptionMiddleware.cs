using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Models;

namespace QuotesApi.Middleware;

public class ExceptionMiddleware
{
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
                _ => (
                    StatusCodes.Status500InternalServerError, "Internal Server Error",
                    "An unexpected error occurred.")
            };

            if (status == StatusCodes.Status500InternalServerError)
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

            await context.Response.WriteAsJsonAsync(
                problem,
                options: null,
                contentType: "application/problem+json",
                cancellationToken: context.RequestAborted);
        }
    }
}
