namespace QuotesApi.Messaging.Outbox;

public sealed class OutboxOptions
{
    public const string SectionName = "Messaging:Outbox";

    // A row waiting longer than this between tries is almost certainly a typo in the setting.
    public static readonly TimeSpan MaxAllowedRetryDelay = TimeSpan.FromDays(1);

    // How long the relay sleeps between passes.
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    public int BatchSize { get; set; } = 20;

    // How long a claimed row is owned. It must exceed PublishTimeout, otherwise a slow but
    // healthy publish could be claimed a second time by another relay.
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(1);

    public TimeSpan PublishTimeout { get; set; } = TimeSpan.FromSeconds(10);

    // Delay after the first failed publish. It doubles with every further failure of the
    // same row, up to MaxRetryDelay. There is no retry limit for transient failures: a long
    // broker outage must not use up a budget and strand the message.
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(5);

    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromMinutes(5);

    public bool IsValid() =>
        PollInterval > TimeSpan.Zero &&
        BatchSize is >= 1 and <= 500 &&
        PublishTimeout > TimeSpan.Zero &&
        LeaseDuration > PublishTimeout &&
        RetryDelay > TimeSpan.Zero && // zero would make a failing row retry on every pass
        MaxRetryDelay >= RetryDelay &&
        MaxRetryDelay <= MaxAllowedRetryDelay;
}
