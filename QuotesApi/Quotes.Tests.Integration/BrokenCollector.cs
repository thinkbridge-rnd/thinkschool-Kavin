using System.Net;
using System.Net.Sockets;

namespace Quotes.Tests.Integration;

// Stands in for a collector that is down or broken: it accepts TCP connections (so the
// test can see that the exporter tried) and closes each one without answering.
internal sealed class BrokenCollector : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly TaskCompletionSource _firstConnection = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public BrokenCollector()
    {
        _listener.Start();
        _ = AcceptAndDropAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public Task FirstConnection => _firstConnection.Task;

    private async Task AcceptAndDropAsync()
    {
        try
        {
            while (true)
            {
                using var connection = await _listener.AcceptTcpClientAsync();
                _firstConnection.TrySetResult();
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or SocketException)
        {
            // Dispose stopped the listener.
        }
    }

    public void Dispose() => _listener.Stop();
}
