namespace QuotesApi.Messaging;

public sealed class ConsumerOptions
{
    public const string SectionName = "Messaging:Consumers";

    // Processors inside this one process. Application replicas multiply this number.
    public int ProcessorCountPerSubscription { get; set; } = 2;

    public int MaxConcurrentCalls { get; set; } = 1;

    // One attempt is cancelled after this long and the message abandoned.
    public TimeSpan ProcessingTimeout { get; set; } = TimeSpan.FromSeconds(30);

    // The SDK keeps renewing the message lock up to this long while the handler runs.
    public TimeSpan MaxAutoLockRenewalDuration { get; set; } = TimeSpan.FromMinutes(5);

    public bool IsValid() =>
        ProcessorCountPerSubscription is >= 1 and <= 10 &&
        MaxConcurrentCalls is >= 1 and <= 32 &&
        ProcessingTimeout > TimeSpan.Zero &&
        ProcessingTimeout < MaxAutoLockRenewalDuration &&
        MaxAutoLockRenewalDuration <= TimeSpan.FromHours(1);
}
