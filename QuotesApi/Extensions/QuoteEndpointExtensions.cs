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

            return Results.Ok(quotes);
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

            return Results.Ok(quote);
        });

        // POST create a quote
        group.MapPost("/", async (
            CreateQuoteRequest request,
            IQuoteRepository repository,
            CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();

            if (string.IsNullOrWhiteSpace(request.Author))
                errors["author"] = new[] { "Author is required." };

            if (string.IsNullOrWhiteSpace(request.Text))
                errors["text"] = new[] { "Text is required." };

            if (errors.Count > 0)
                return Results.ValidationProblem(errors);

            var quote = new Quote
            {
                Author = request.Author!.Trim(),
                Text = request.Text!.Trim()
            };

            await repository.CreateAsync(quote, ct);

            return Results.Created(
                $"/api/quotes/{quote.Id}", quote);
        });

        // DELETE quote by ID
        group.MapDelete("/{id:int}", async (
            int id,
            IQuoteRepository repository,
            CancellationToken ct) =>
        {
            var deleted = await repository.DeleteAsync(id, ct);

            if (!deleted)
                return Results.NotFound();

            return Results.NoContent();
        });

        return app;
    }
}