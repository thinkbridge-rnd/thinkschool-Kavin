using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;

namespace QuotesApi.Middleware;

public enum DatabaseFailureKind
{
    // The database was temporarily unable to serve the request: busy, or a deadlock victim.
    Transient,

    // A timeout on a non-read request. If it happened while saving, the server may or may
    // not have committed; if it happened during an earlier read, nothing was written. The
    // exception cannot tell which, so nothing is said about retrying. Stays HTTP 500.
    UncertainWriteOutcome
}

// Provider is for logs only and is never sent to the client.
public sealed record DatabaseFailure(DatabaseFailureKind Kind, string Provider, int ErrorCode);

// Recognises only the database failures whose meaning has been verified. Anything else
// returns null and keeps the existing behaviour (HTTP 500, logged as an error).
//
// Verified by experiment (see RELIABILITY.md):
//   - SQLite SQLITE_BUSY (5): the statement did not run; no row was written.
//   - SQL Server 1205 (deadlock victim): the server rolled back the victim's whole
//     transaction (@@TRANCOUNT was 0 afterwards).
//   - SQL Server -2 (command timeout): on a write the commit outcome is unknown.
//     -2 says only that the client gave up waiting; it does not say whether the server
//     committed. A connection-open or pre-login timeout may also be reported as -2 (not
//     verified here; one unreachable-host test gave 258). On a write that stays HTTP 500,
//     so the conservative direction is kept; on a read it is a harmless 503.
//   - Only the first error's Number is checked (SqlException.Number), which is enough
//     for these three cases.
// SQLITE_LOCKED (6) is deliberately not listed: it was not verified.
//
// An error code says what happened to one transaction, not to a whole request. Whether a
// client may retry is decided separately, per endpoint, by DatabaseRetrySafeMetadata.
public static class DatabaseFailureClassifier
{
    private const int SqliteBusy = 5;
    private const int SqlServerDeadlockVictim = 1205;
    private const int SqlServerCommandTimeout = -2;

    // EF Core wraps provider exceptions (for example in DbUpdateException); this bounds the walk.
    private const int MaxInnerExceptionDepth = 8;

    // isRead: a timed-out read changed nothing, so it is transient. A timed-out write is not.
    public static DatabaseFailure? Classify(Exception exception, bool isRead)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var current = exception;
        for (var depth = 0; current is not null && depth < MaxInnerExceptionDepth; depth++)
        {
            switch (current)
            {
                // Cancellation is handled before classification and is never a database failure.
                case OperationCanceledException:
                    return null;
                case SqliteException { SqliteErrorCode: SqliteBusy } sqlite:
                    return new DatabaseFailure(DatabaseFailureKind.Transient, "sqlite", sqlite.SqliteErrorCode);
                case SqlException { Number: SqlServerDeadlockVictim } deadlock:
                    return new DatabaseFailure(DatabaseFailureKind.Transient, "sqlserver", deadlock.Number);
                case SqlException { Number: SqlServerCommandTimeout } timeout:
                    return new DatabaseFailure(
                        isRead ? DatabaseFailureKind.Transient : DatabaseFailureKind.UncertainWriteOutcome,
                        "sqlserver",
                        timeout.Number);
            }

            current = current.InnerException;
        }

        return null;
    }
}
