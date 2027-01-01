namespace KeyGate.SharedKernel;

// Contract for events that cross a module boundary through the transactional outbox.
// EventId is the idempotency key: a consumer that sees it twice must act once.
public interface IIntegrationEvent
{
    Guid EventId { get; }

    DateTimeOffset OccurredAtUtc { get; }
}
