using Azure.Messaging.ServiceBus;

namespace QuotesApi.Messaging.Outbox;

public enum OutboxFailureKind
{
    // The broker or the network is the problem: the same message can succeed later.
    Transient,

    // This message can never be published, however often it is retried.
    Permanent
}

// Decides what a failed publish means and how long to wait before the next try.
public static class OutboxFailurePolicy
{
    // Backoff doubles per attempt; this keeps 2^n (and the TimeSpan arithmetic) from overflowing.
    private const int MaxBackoffExponent = 20;

    // Only failures that retrying cannot fix are permanent. Everything else, including
    // timeouts, an unreachable or busy broker, bad credentials and a missing topic, is
    // transient: an operator can fix those without the message being lost, and the row
    // keeps retrying at the capped delay until then.
    public static OutboxFailureKind Classify(Exception exception) => exception switch
    {
        InvalidEventException => OutboxFailureKind.Permanent,
        ServiceBusException { Reason: ServiceBusFailureReason.MessageSizeExceeded } => OutboxFailureKind.Permanent,
        _ => OutboxFailureKind.Transient
    };

    // attempt is 1 for the first failure: RetryDelay, 2 * RetryDelay, 4 * RetryDelay, ...
    // never more than MaxRetryDelay.
    public static TimeSpan Backoff(int attempt, OutboxOptions options)
    {
        var exponent = Math.Clamp(attempt - 1, 0, MaxBackoffExponent);
        var ticks = options.RetryDelay.Ticks * Math.Pow(2, exponent);
        return TimeSpan.FromTicks((long)Math.Min(ticks, options.MaxRetryDelay.Ticks));
    }
}
