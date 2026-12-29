using Azure.Messaging.ServiceBus;

namespace QuotesApi.Messaging;

// The sender is created once and reused; the DI container owns and disposes it.
public sealed class ServiceBusQuoteEventPublisher(ServiceBusSender sender) : IQuoteEventPublisher
{
    public Task PublishAsync(QuoteCreatedEvent quoteEvent, CancellationToken ct)
    {
        var message = new ServiceBusMessage(QuoteEventSerializer.Serialize(quoteEvent))
        {
            // The consumers' deduplication key.
            MessageId = quoteEvent.EventId.ToString(),
            ContentType = "application/json",
            Subject = nameof(QuoteCreatedEvent)
        };

        return sender.SendMessageAsync(message, ct);
    }
}
