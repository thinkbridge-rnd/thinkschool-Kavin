using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Quotes.Tests.Integration;

// Counts the database commands that EF Core sends, so a test can assert how many round
// trips a request makes. This is deterministic, unlike a wall-clock threshold. Only the
// command text is kept (EF Core passes values as parameters), never parameter values.
internal sealed class DatabaseCommandCounter : DbCommandInterceptor
{
    private readonly Lock _lock = new();
    private readonly List<string> _commands = [];

    public int Count
    {
        get { lock (_lock) return _commands.Count; }
    }

    public IReadOnlyList<string> Commands
    {
        get { lock (_lock) return _commands.ToArray(); }
    }

    // Call after test setup (seeding, login) so only the request under test is counted.
    public void Reset()
    {
        lock (_lock)
            _commands.Clear();
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Record(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Record(command);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Record(command);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Record(command);
        return ValueTask.FromResult(result);
    }

    private void Record(DbCommand command)
    {
        lock (_lock)
            _commands.Add(command.CommandText);
    }
}
