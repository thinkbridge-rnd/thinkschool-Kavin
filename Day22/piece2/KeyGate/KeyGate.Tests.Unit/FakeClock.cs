using KeyGate.SharedKernel;

namespace KeyGate.Tests.Unit;

internal sealed class FakeClock : IClock
{
    // Tests move the clock while background work may read it.
    private readonly Lock _lock = new();
    private DateTimeOffset _utcNow;

    public FakeClock(DateTimeOffset utcNow)
    {
        _utcNow = utcNow;
    }

    public DateTimeOffset UtcNow
    {
        get { lock (_lock) return _utcNow; }
    }

    public void Advance(TimeSpan by)
    {
        lock (_lock) _utcNow += by;
    }
}
