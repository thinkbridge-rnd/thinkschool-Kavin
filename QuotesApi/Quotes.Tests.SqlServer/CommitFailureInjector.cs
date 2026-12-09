using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Quotes.Tests.SqlServer;

// When armed, the next explicit transaction fails at COMMIT, after its statements have
// already run on the server. Shows that the work is rolled back, not half-committed.
internal sealed class CommitFailureInjector : DbTransactionInterceptor
{
    private int _armed;

    public void Arm() => Volatile.Write(ref _armed, 1);

    public override ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _armed, 0) == 1)
            throw new InvalidOperationException("Simulated failure before COMMIT.");

        return ValueTask.FromResult(result);
    }
}
