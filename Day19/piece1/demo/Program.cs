// Local demo for Day 19: replay a MessageId, send a poison message, peek the dead-letter queues.
// Works only against the Service Bus Emulator and never prints the connection string.
using Azure.Messaging.ServiceBus;

const string ConnectionVariable = "DAY19_SERVICEBUS_CONNECTION";
const string Topic = "quote-events";
string[] subscriptions = ["audit", "notify"];

var command = args.Length > 0 ? args[0].ToLowerInvariant() : "";
var messageId = args.Length > 1 ? args[1] : null;
if (command is not ("duplicate" or "poison" or "dlq") || args.Length > 2 || messageId?.Length > 128)
{
    Console.WriteLine("Usage: duplicate [messageId] | poison | dlq [messageId]");
    return 2;
}

var connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
if (!IsLocalEmulator(connectionString))
{
    Console.Error.WriteLine($"Set {ConnectionVariable} to the local emulator connection string.");
    return 2;
}

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
try
{
    await using var client = new ServiceBusClient(connectionString);
    return command == "dlq"
        ? await PeekDeadLettersAsync(client, messageId, timeout.Token)
        : await SendAsync(client, command, messageId, timeout.Token);
}
catch (Exception ex) when (ex is ServiceBusException or OperationCanceledException)
{
    // The type and reason only: messages from the SDK can name the endpoint.
    var reason = ex is ServiceBusException bus ? bus.Reason.ToString() : "Timeout";
    Console.Error.WriteLine($"Service Bus operation failed: {reason}. Is the emulator running?");
    return 1;
}

static bool IsLocalEmulator(string? value)
{
    if (string.IsNullOrWhiteSpace(value) ||
        !value.Contains("UseDevelopmentEmulator=true", StringComparison.OrdinalIgnoreCase))
        return false;
    try
    {
        return ServiceBusConnectionStringProperties.Parse(value).Endpoint?.Host is "localhost" or "127.0.0.1";
    }
    catch (FormatException)
    {
        return false;
    }
}

static async Task<int> SendAsync(ServiceBusClient client, string command, string? existingId, CancellationToken ct)
{
    await using var sender = client.CreateSender(Topic);
    var id = existingId ?? Guid.NewGuid().ToString();

    if (command == "poison")
    {
        id = Guid.NewGuid().ToString();
        await sender.SendMessageAsync(Message(id, BinaryData.FromString("this is not a quote event")), ct);
        Console.WriteLine($"Sent poison message. MessageId: {id}");
        Console.WriteLine($"Expect in the API log: Abandoned, Abandoned, DeadLettered per subscription. Then run: dlq {id}");
        return 0;
    }

    // A valid event. The consumers deduplicate on MessageId, not on the body.
    var body = BinaryData.FromObjectAsJson(new
    {
        eventId = Guid.TryParse(id, out var parsed) ? parsed : Guid.NewGuid(),
        occurredAt = DateTime.UtcNow,
        quoteId = 1,
        ownerId = "day19-demo",
        author = "Day19 Demo",
        schemaVersion = 1
    });

    // A new id is sent twice; an id that was already processed only needs sending again.
    var copies = existingId is null ? 2 : 1;
    for (var copy = 1; copy <= copies; copy++)
        await sender.SendMessageAsync(Message(id, body), ct);

    Console.WriteLine($"Sent {copies} message(s) with MessageId: {id}");
    Console.WriteLine(existingId is null
        ? "Expect in the API log, per subscription: one Completed and one CompletedDuplicate."
        : "Expect in the API log, per subscription: CompletedDuplicate (if this id was processed before).");
    return 0;

    static ServiceBusMessage Message(string id, BinaryData body) =>
        new(body) { MessageId = id, ContentType = "application/json" };
}

// Peeking does not lock or remove anything.
async Task<int> PeekDeadLettersAsync(ServiceBusClient client, string? expectedId, CancellationToken ct)
{
    var foundEverywhere = true;
    foreach (var subscription in subscriptions)
    {
        await using var receiver = client.CreateReceiver(Topic, subscription,
            new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });

        var messages = new List<ServiceBusReceivedMessage>();
        long next = 0;
        while (messages.Count < 500)
        {
            var batch = await receiver.PeekMessagesAsync(50, next, ct);
            if (batch.Count == 0)
                break;
            messages.AddRange(batch);
            next = batch[^1].SequenceNumber + 1;
        }

        Console.WriteLine($"{subscription} DLQ: {messages.Count} message(s)");
        foreach (var message in messages)
            Console.WriteLine($"  MessageId: {message.MessageId}  Reason: {message.DeadLetterReason}  " +
                              $"Deliveries: {message.DeliveryCount}");

        if (expectedId is not null)
        {
            var found = messages.Any(m => m.MessageId == expectedId);
            foundEverywhere &= found;
            Console.WriteLine($"  Expected message present: {found}");
        }
    }

    return foundEverywhere ? 0 : 1;
}
