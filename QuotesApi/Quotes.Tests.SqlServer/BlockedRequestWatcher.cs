using Microsoft.Data.SqlClient;
using Xunit.Sdk;

namespace Quotes.Tests.SqlServer;

// Test synchronisation: waits until SQL Server itself reports a request waiting on a lock
// held by a given session, so a test cannot pass unless a command really blocked.
//
// One deadline covers everything: opening the monitor connection, each poll and each delay.
// A linked token is passed to every await and each poll also has an explicit command
// timeout, so a hung server or a stuck connection fails the test within the deadline
// instead of hanging it. The monitor connection is disposed on every path.
internal static class BlockedRequestWatcher
{
    public static readonly TimeSpan DefaultDeadline = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);
    private const int PollCommandTimeoutSeconds = 5;

    public static async Task WaitUntilBlockedAsync(
        string connectionString, int blockerSpid, Task request, TimeSpan deadline, CancellationToken testToken)
    {
        using var deadlineSource = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        deadlineSource.CancelAfter(deadline);
        var token = deadlineSource.Token;

        try
        {
            await using var monitor = new SqlConnection(connectionString);
            await monitor.OpenAsync(token);
            while (true)
            {
                if (request.IsCompleted)
                    throw new XunitException("The request finished without waiting on the lock.");

                await using var command = new SqlCommand(
                    "SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id = @spid", monitor)
                { CommandTimeout = PollCommandTimeoutSeconds };
                command.Parameters.AddWithValue("@spid", blockerSpid);
                if ((int)(await command.ExecuteScalarAsync(token))! > 0)
                    return;

                await Task.Delay(PollInterval, token);
            }
        }
        catch (OperationCanceledException) when (deadlineSource.IsCancellationRequested && !testToken.IsCancellationRequested)
        {
            throw new XunitException($"No request was seen waiting on the lock within {deadline.TotalSeconds:0.#} s.");
        }
        catch (SqlException) when (deadlineSource.IsCancellationRequested && !testToken.IsCancellationRequested)
        {
            // A cancelled command can surface as a SqlException rather than a cancellation.
            throw new XunitException($"No request was seen waiting on the lock within {deadline.TotalSeconds:0.#} s.");
        }
    }
}
