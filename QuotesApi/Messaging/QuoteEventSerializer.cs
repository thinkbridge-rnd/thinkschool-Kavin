using System.Text.Json;

namespace QuotesApi.Messaging;

// One place for the wire format, shared by the publisher and the consumers.
public static class QuoteEventSerializer
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static BinaryData Serialize(QuoteCreatedEvent quoteEvent) =>
        BinaryData.FromObjectAsJson(quoteEvent, Options);

    // Throws InvalidEventException for anything that can never be processed, however
    // often it is redelivered.
    public static QuoteCreatedEvent Deserialize(BinaryData body)
    {
        QuoteCreatedEvent? quoteEvent;
        try
        {
            quoteEvent = body.ToObjectFromJson<QuoteCreatedEvent>(Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidEventException("The message body is not valid JSON for a quote event.", ex);
        }

        if (quoteEvent is null || quoteEvent.EventId == Guid.Empty || quoteEvent.QuoteId <= 0 ||
            string.IsNullOrWhiteSpace(quoteEvent.OwnerId) || string.IsNullOrWhiteSpace(quoteEvent.Author))
            throw new InvalidEventException("The quote event is missing required fields.");

        if (quoteEvent.SchemaVersion != QuoteCreatedEvent.CurrentSchemaVersion)
            throw new InvalidEventException($"Unsupported schema version {quoteEvent.SchemaVersion}.");

        return quoteEvent;
    }
}

public sealed class InvalidEventException(string message, Exception? inner = null) : Exception(message, inner);
