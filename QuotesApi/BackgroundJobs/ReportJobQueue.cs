using System.Threading.Channels;
using Microsoft.Extensions.Options;

namespace QuotesApi.BackgroundJobs;

public enum EnqueueResult
{
    Accepted,
    QueueFull,
    Closed
}

public interface IReportJobQueue
{
    // Never blocks. A full or closed queue says so, and the caller decides what to answer.
    EnqueueResult TryEnqueue(Guid jobId);

    IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken cancellationToken);

    // Stops accepting new jobs. Jobs already queued can still be read.
    void Complete();
}

// A bounded Channel<Guid>. The channel carries only job IDs; the job itself is in the store.
// One reader (the worker), many writers (requests): the channel is built for exactly that.
public sealed class ReportJobQueue : IReportJobQueue
{
    private readonly Channel<Guid> _channel;
    private volatile bool _closed;

    public ReportJobQueue(IOptions<BackgroundJobOptions> options)
    {
        _channel = Channel.CreateBounded<Guid>(new BoundedChannelOptions(options.Value.QueueCapacity)
        {
            // With TryWrite, FullMode is not used: a full channel simply returns false.
            // Wait is the honest setting, because we never want to silently drop a job.
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
    }

    public EnqueueResult TryEnqueue(Guid jobId)
    {
        if (_channel.Writer.TryWrite(jobId))
            return EnqueueResult.Accepted;

        // TryWrite is false both when the queue is full and when it is completed.
        return _closed ? EnqueueResult.Closed : EnqueueResult.QueueFull;
    }

    public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);

    public void Complete()
    {
        _closed = true;
        _channel.Writer.TryComplete();
    }
}
