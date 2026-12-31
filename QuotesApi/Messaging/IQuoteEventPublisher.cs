namespace QuotesApi.Messaging;

public interface IQuoteEventPublisher
{
    Task PublishAsync(QuoteCreatedEvent quoteEvent, CancellationToken ct);
}

// Used when messaging is switched off (the default, and in CI).
public sealed class NoOpQuoteEventPublisher : IQuoteEventPublisher
{
    public Task PublishAsync(QuoteCreatedEvent quoteEvent, CancellationToken ct) => Task.CompletedTask;
}
