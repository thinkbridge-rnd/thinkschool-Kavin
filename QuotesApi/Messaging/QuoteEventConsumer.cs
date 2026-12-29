using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Options;
using QuotesApi.Extensions;

namespace QuotesApi.Messaging;

// Owns every processor. Processors on the same subscription compete for its messages;
// each subscription gets its own copy of every message published to the topic.
public sealed class QuoteEventConsumer(
    ServiceBusClient client,
    IServiceScopeFactory scopes,
    MessageSettlement settlement,
    IOptions<ConsumerOptions> options,
    ILogger<QuoteEventConsumer> logger) : BackgroundService
{
    private readonly List<(string Id, ServiceBusProcessor Processor)> _processors = [];

    public IReadOnlyList<string> ProcessorIds => _processors.Select(p => p.Id).ToList();

    // Creating a processor does not connect; StartProcessingAsync does.
    public void CreateProcessors()
    {
        var settings = options.Value;
        foreach (var subscription in new[] { AuditLogHandler.Name, AuthorQuoteCountHandler.Name })
        {
            for (var number = 1; number <= settings.ProcessorCountPerSubscription; number++)
            {
                var id = $"{subscription}-{number}";
                var processor = client.CreateProcessor(MessagingExtensions.TopicName, subscription,
                    new ServiceBusProcessorOptions
                    {
                        Identifier = id,
                        ReceiveMode = ServiceBusReceiveMode.PeekLock,
                        AutoCompleteMessages = false,
                        MaxConcurrentCalls = settings.MaxConcurrentCalls,
                        MaxAutoLockRenewalDuration = settings.MaxAutoLockRenewalDuration,
                        PrefetchCount = 0
                    });

                processor.ProcessMessageAsync += args => HandleAsync(args, subscription, id);
                processor.ProcessErrorAsync += args =>
                {
                    logger.LogError(args.Exception,
                        "Service Bus error on {Subscription} by {ProcessorId} during {ErrorSource}",
                        subscription, id, args.ErrorSource);
                    return Task.CompletedTask;
                };
                _processors.Add((id, processor));
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        CreateProcessors();
        foreach (var (id, processor) in _processors)
        {
            await processor.StartProcessingAsync(stoppingToken);
            logger.LogInformation("Started processor {ProcessorId}", id);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);

        // Together, so one slow processor does not use up the shutdown time of the others.
        await Task.WhenAll(_processors.Select(async p =>
        {
            try
            {
                await p.Processor.StopProcessingAsync(cancellationToken);
                await p.Processor.DisposeAsync();
                logger.LogInformation("Stopped processor {ProcessorId}", p.Id);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Processor {ProcessorId} did not stop cleanly", p.Id);
            }
        }));
    }

    private Task HandleAsync(ProcessMessageEventArgs args, string subscription, string processorId) =>
        settlement.HandleAsync(
            async ct =>
            {
                // A new scope per message: its own DbContext, handler and processor.
                await using var scope = scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                IQuoteEventHandler handler = subscription == AuditLogHandler.Name
                    ? services.GetRequiredService<AuditLogHandler>()
                    : services.GetRequiredService<AuthorQuoteCountHandler>();

                return await services.GetRequiredService<IdempotentMessageProcessor>()
                    .ProcessAsync(handler, args.Message.MessageId, args.Message.Body, ct);
            },
            new ProcessMessageSettler(args),
            subscription,
            processorId,
            args.Message.MessageId,
            args.Message.DeliveryCount,
            options.Value.ProcessingTimeout,
            args.CancellationToken);
}
