namespace QuotesApi.Messaging.Outbox;

public sealed class OutboxOptions
{
    public const string SectionName = "Messaging:Outbox";

    // How long the relay sleeps between passes.
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    public int BatchSize { get; set; } = 20;

    // How long a claimed row is owned. It must exceed PublishTimeout, otherwise a slow but
    // healthy publish could be claimed a second time by another relay.
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(1);

    public TimeSpan PublishTimeout { get; set; } = TimeSpan.FromSeconds(10);

    // After this many failed publishes the row is left for an operator (poison message).
    public int MaxAttempts { get; set; } = 10;

    // A failed row waits this long, times the attempt number, before the next try.
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(5);

    public bool IsValid() =>
        PollInterval > TimeSpan.Zero &&
        BatchSize is >= 1 and <= 500 &&
        PublishTimeout > TimeSpan.Zero &&
        LeaseDuration > PublishTimeout &&
        MaxAttempts is >= 1 and <= 100 &&
        RetryDelay >= TimeSpan.Zero;
}
