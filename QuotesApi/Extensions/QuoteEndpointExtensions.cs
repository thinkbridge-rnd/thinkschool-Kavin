using QuotesApi.Authorization;
using QuotesApi.Models;
using QuotesApi.Repositories;

namespace QuotesApi.Extensions;

public static class QuoteEndpointExtensions
{
    public static WebApplication MapQuoteEndpoints(
        this WebApplication app)
    {
        var group = app.MapGroup("/api/quotes");

        // GET all quotes with pagination
        group.MapGet("/", async (
            IQuoteRepository repository,
            int? page,
            int? size,
            CancellationToken ct) =>
        {
            var requestedPage = page ?? 1;
            var requestedSize = size ?? 10;

            if (requestedPage < 1 || requestedSize < 1 || requestedSize > 100 ||
                (long)(requestedPage - 1) * requestedSize > int.MaxValue)
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["pagination"] = new[]
                        {
                            "Invalid page or size. Size must be between 1 and 100."
                        }
                    });
            }

            var quotes = await repository
                .GetAllAsync(requestedPage, requestedSize, ct);

            return Results.Ok(quotes.Select(QuoteResponse.From).ToList());
        });

        // GET quote by ID
        group.MapGet("/{id:int}", async (
            int id,
            IQuoteRepository repository,
            CancellationToken ct) =>
        {
            var quote = await repository.GetByIdAsync(id, ct);

            if (quote == null)
                return Results.NotFound();

            return Results.Ok(QuoteResponse.From(quote));
        });

        // POST create a quote (internal token, or Entra token with Quotes.Write)
        group.MapPost("/", async (
            CreateQuoteRequest request,
            IQuoteRepository repository,
            CancellationToken ct) =>
        {
            var result = Quote.Create(request.Author, request.Text);

            if (!result.IsSuccess)
            {
                // Same ValidationProblem shape as before: { "author": [...], "text": [...] }
                var errors = result.Errors
                    .GroupBy(error => error.Field)
                    .ToDictionary(
                        group => group.Key,
                        group => group.Select(error => error.Message).ToArray());

                return Results.ValidationProblem(errors);
            }

            var quote = result.Value;
            await repository.CreateAsync(quote, ct);

            return Results.Created(
                $"/api/quotes/{quote.Id}", QuoteResponse.From(quote));
        })
        .RequireAuthorization(AuthorizationPolicies.QuotesWrite);

        // DELETE quote by ID (internal token, or Entra token with Quotes.Write)
        group.MapDelete("/{id:int}", async (
            int id,
            IQuoteRepository repository,
            CancellationToken ct) =>
        {
            var deleted = await repository.DeleteAsync(id, ct);

            if (!deleted)
                return Results.NotFound();

            return Results.NoContent();
        })
        .RequireAuthorization(AuthorizationPolicies.QuotesWrite);

        return app;
    }
}