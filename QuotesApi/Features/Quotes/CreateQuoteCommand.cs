using MediatR;
using QuotesApi.Models;
using QuotesApi.Services;

namespace QuotesApi.Features.Quotes;

// Write side. OwnerId is resolved from validated claims by the endpoint; it is never
// taken from the request body.
public sealed record CreateQuoteCommand(string? Author, string? Text, string OwnerId)
    : IRequest<Result<Quote>>;

// The handler only adapts the command to the existing creation workflow. Validation stays in
// Quote.Create and persistence in QuoteCreationService, so the rules exist in one place.
public sealed class CreateQuoteCommandHandler(QuoteCreationService creation)
    : IRequestHandler<CreateQuoteCommand, Result<Quote>>
{
    public Task<Result<Quote>> Handle(CreateQuoteCommand command, CancellationToken ct) =>
        creation.CreateAsync(new CreateQuoteRequest(command.Author, command.Text), command.OwnerId, ct);
}
