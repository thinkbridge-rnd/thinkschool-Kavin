namespace KeyGate.SharedKernel;

// KeyGate must not reference QuotesApi, so it has its own copy of this small interface.
// Tests replace it with a controllable fake instead of reading real time.
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
