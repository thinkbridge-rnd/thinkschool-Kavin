using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Quotes.Tests.Integration;

// While armed, every database command fails with the given exception BEFORE it reaches the
// database, so nothing is written. Deterministic: no timing, no real lock. Arm it after
// startup and login (migrations and the test user's login must not be hit).
internal sealed class DatabaseFailureInjector : DbCommandInterceptor
{
    private Func<Exception>? _failure;

    // Dispose the returned scope (a using declaration) so a failing test cannot leave the
    // injector armed. Disarm can still be called earlier to let the next request through.
    public IDisposable Arm(Func<Exception> failure)
    {
        Volatile.Write(ref _failure, failure);
        return new Scope(this);
    }

    public void Disarm() => Volatile.Write(ref _failure, null);

    private sealed class Scope(DatabaseFailureInjector injector) : IDisposable
    {
        public void Dispose() => injector.Disarm();
    }

    private void ThrowIfArmed()
    {
        var failure = Volatile.Read(ref _failure);
        if (failure is not null)
            throw failure();
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        ThrowIfArmed();
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        ThrowIfArmed();
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        ThrowIfArmed();
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ThrowIfArmed();
        return ValueTask.FromResult(result);
    }
}
