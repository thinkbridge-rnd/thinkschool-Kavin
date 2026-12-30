namespace QuotesApi.Messaging.Outbox;

// Whether quote creation records an outbox row. It is true only when messaging is enabled,
// which is also the only time the relay runs: with messaging off, nothing would ever drain
// the rows, so none are written and the default configuration keeps its single INSERT.
public sealed record OutboxWriteSetting(bool Enabled);
