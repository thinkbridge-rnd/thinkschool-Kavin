using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Quotes.Tests.Integration;

// Records, per database command, whether the provider ACCEPTED it (the reader came back) or
// the command itself FAILED. A SQLITE_BUSY that arrives later, while the reader is being
// completed (where an autocommit statement commits), is in neither list for that command:
// so "executed, and no command failure" followed by an error response pins the failure to
// the completion/commit phase rather than to starting the statement.
internal sealed class CommandOutcomeRecorder : DbCommandInterceptor
{
    private readonly ConcurrentQueue<string> _executed = new();
    private readonly ConcurrentQueue<string> _failed = new();

    public IReadOnlyList<string> Executed => _executed.ToArray();

    public IReadOnlyList<string> Failed => _failed.ToArray();

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        _executed.Enqueue(command.CommandText);
        return result;
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        _executed.Enqueue(command.CommandText);
        return ValueTask.FromResult(result);
    }

    public override void CommandFailed(DbCommand command, CommandErrorEventData eventData) =>
        _failed.Enqueue(command.CommandText);

    public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        _failed.Enqueue(command.CommandText);
        return Task.CompletedTask;
    }
}
