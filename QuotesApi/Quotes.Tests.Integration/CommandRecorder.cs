using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Quotes.Tests.Integration;

// Records the SQL text of every command a DbContext executes, so a test can prove how
// many round trips a request made and that a query only reads.
internal sealed class CommandRecorder : DbCommandInterceptor
{
    private readonly List<string> _commands = [];
    private readonly Lock _lock = new();

    public IReadOnlyList<string> Commands
    {
        get { lock (_lock) return [.. _commands]; }
    }

    public void Clear()
    {
        lock (_lock) _commands.Clear();
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        lock (_lock) _commands.Add(command.CommandText);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        lock (_lock) _commands.Add(command.CommandText);
        return ValueTask.FromResult(result);
    }
}
