using Microsoft.Extensions.Options;

namespace QuotesApi.Messaging.Outbox;

// Polls the outbox until the host stops. Every pass uses its own scope, so the DbContext
// never outlives one pass.
public sealed class OutboxRelay(
    IServiceScopeFactory scopeFactory,
    IOptions<OutboxOptions> options,
    ILogger<OutboxRelay> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        using var timer = new PeriodicTimer(settings.PollInterval);

        try
        {
            do
            {
                var brokerUnavailable = await RunPassAsync(stoppingToken);

                // The pass already stopped after one failed publish. This wait keeps an outage
                // from turning into a publish attempt on every poll. It replaces the poll wait
                // instead of adding to it: PeriodicTimer keeps ticking every PollInterval while
                // this code runs and remembers at most ONE missed tick, so once RetryDelay (5 s)
                // has passed WaitForNextTickAsync returns at once and the next pass starts right
                // away. If RetryDelay were shorter than PollInterval, the poll interval would win.
                if (brokerUnavailable)
                    await Task.Delay(settings.RetryDelay, stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task<bool> RunPassAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var processor = scope.ServiceProvider.GetRequiredService<OutboxProcessor>();
            var result = await processor.RunOnceAsync(ct);
            return result.BrokerUnavailable;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A database outage must not kill the relay: the next tick tries again.
            logger.LogError(ex, "Outbox relay pass failed");
            return false;
        }
    }
}
