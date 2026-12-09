using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Quotes.Tests.Integration;

// Holds the first two SaveChanges calls until both have arrived, then lets both write,
// so two requests reach the database at the same moment. Also compiled into
// Quotes.Tests.SqlServer (linked file).
internal sealed class ConcurrentSaveGate : SaveChangesInterceptor
{
    private readonly TaskCompletionSource _bothReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _armed;
    private int _arrivals;

    public void Arm() => _armed = true;

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        // Both requests must reach SaveChanges before either can write.
        if (_armed)
        {
            if (Interlocked.Increment(ref _arrivals) == 2)
                _bothReady.SetResult();

            await _bothReady.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
        }

        return result;
    }
}
