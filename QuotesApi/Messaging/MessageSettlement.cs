using Azure.Messaging.ServiceBus;

namespace QuotesApi.Messaging;

public enum SettlementOutcome
{
    Completed,
    CompletedDuplicate,
    Abandoned,
    DeadLettered,
    LeftForRedelivery, // shutting down: nothing was settled, the lock will expire
    SettlementFailed
}

// The three broker operations, separated from ProcessMessageEventArgs so the rules can be tested.
public interface IMessageSettler
{
    Task CompleteAsync(CancellationToken ct);
    Task AbandonAsync(CancellationToken ct);
    Task DeadLetterAsync(string reason, string description, CancellationToken ct);
}

public sealed class ProcessMessageSettler(ProcessMessageEventArgs args) : IMessageSettler
{
    public Task CompleteAsync(CancellationToken ct) => args.CompleteMessageAsync(args.Message, ct);

    public Task AbandonAsync(CancellationToken ct) => args.AbandonMessageAsync(args.Message, cancellationToken: ct);

    public Task DeadLetterAsync(string reason, string description, CancellationToken ct) =>
        args.DeadLetterMessageAsync(args.Message, reason, description, ct);
}

// Processes one delivery and settles it. It never throws: if the Service Bus processor sees an
// exception it abandons the message itself, which would bypass these rules.
public sealed class MessageSettlement(ILogger<MessageSettlement> logger)
{
    public const string InvalidEventReason = "InvalidEvent";

    // Matches MaxDeliveryCount on both subscriptions.
    public const int MaxDeliveryCount = 3;

    public async Task<SettlementOutcome> HandleAsync(
        Func<CancellationToken, Task<ProcessingOutcome>> process,
        IMessageSettler settler,
        string subscription,
        string processorId,
        string messageId,
        int deliveryCount,
        TimeSpan processingTimeout,
        CancellationToken shutdown)
    {
        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["Subscription"] = subscription,
            ["ProcessorId"] = processorId,
            ["MessageId"] = messageId,
            ["DeliveryCount"] = deliveryCount
        });

        SettlementOutcome outcome;
        string? description = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
            timeout.CancelAfter(processingTimeout);

            outcome = await process(timeout.Token) == ProcessingOutcome.Duplicate
                ? SettlementOutcome.CompletedDuplicate
                : SettlementOutcome.Completed;
        }
        catch (Exception) when (shutdown.IsCancellationRequested)
        {
            outcome = SettlementOutcome.LeftForRedelivery;
        }
        catch (InvalidEventException ex)
        {
            description = ex.Message;
            outcome = deliveryCount >= MaxDeliveryCount
                ? SettlementOutcome.DeadLettered
                : SettlementOutcome.Abandoned;
            logger.LogWarning(ex, "Invalid event");
        }
        catch (Exception ex)
        {
            // Database or infrastructure failure, including the processing timeout.
            outcome = SettlementOutcome.Abandoned;
            logger.LogError(ex, "Processing failed");
        }

        if (shutdown.IsCancellationRequested)
            outcome = SettlementOutcome.LeftForRedelivery;

        try
        {
            var settle = outcome switch
            {
                SettlementOutcome.Completed or SettlementOutcome.CompletedDuplicate => settler.CompleteAsync(shutdown),
                SettlementOutcome.Abandoned => settler.AbandonAsync(shutdown),
                SettlementOutcome.DeadLettered => settler.DeadLetterAsync(InvalidEventReason, description!, shutdown),
                _ => Task.CompletedTask
            };
            await settle;
        }
        catch (Exception ex)
        {
            // Usually a lost lock or connection. The broker redelivers; if the work was already
            // committed, the deduplication key turns that redelivery into a duplicate.
            logger.LogError(ex, "Could not settle the message; intended outcome {Outcome}", outcome);
            return SettlementOutcome.SettlementFailed;
        }

        logger.LogInformation(
            "Message {MessageId} on {Subscription} by {ProcessorId}, delivery {DeliveryCount}: {Outcome}",
            messageId, subscription, processorId, deliveryCount, outcome);
        return outcome;
    }
}
