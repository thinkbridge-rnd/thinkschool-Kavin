namespace KeyGate.SharedKernel;

// Version is the optimistic-concurrency token: any change inside the aggregate boundary
// (for example adding an API key to a client) must increase it.
public abstract class AggregateRoot
{
    public Guid Id { get; protected set; }

    public long Version { get; protected set; }

    protected void IncrementVersion() => Version++;
}
