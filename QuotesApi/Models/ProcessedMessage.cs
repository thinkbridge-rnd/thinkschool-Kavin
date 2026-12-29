namespace QuotesApi.Models;

// One row per (consumer, message). The primary key is what makes processing idempotent.
public sealed class ProcessedMessage
{
    public const int MaxConsumerNameLength = 50;
    public const int MaxMessageIdLength = 128; // Service Bus limit

    public required string ConsumerName { get; init; }
    public required string MessageId { get; init; }
    public required DateTime ProcessedAt { get; init; }
}
