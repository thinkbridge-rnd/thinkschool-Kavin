using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace KeyGate.Tests.Integration;

// Lets a test simulate a database outage: while Enabled, opening a connection fails with a
// provider exception, exactly where a real outage would show up.
internal sealed class DatabaseFailureSwitch
{
    private volatile bool _enabled;

    public bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }
}

internal sealed class FailingConnectionInterceptor(DatabaseFailureSwitch failure) : DbConnectionInterceptor
{
    private const int SqliteCantOpen = 14;

    public override InterceptionResult ConnectionOpening(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        ThrowIfDown();
        return base.ConnectionOpening(connection, eventData, result);
    }

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDown();
        return base.ConnectionOpeningAsync(connection, eventData, result, cancellationToken);
    }

    private void ThrowIfDown()
    {
        if (failure.Enabled)
        {
            throw new SqliteException("Simulated database outage.", SqliteCantOpen);
        }
    }
}
