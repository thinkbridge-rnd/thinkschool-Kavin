namespace KeyGate.Access.Endpoints;

// HTTP request and response shapes. There is deliberately no developer id in any request:
// the owner always comes from the authenticated identity.
internal sealed record RegisterClientRequest(string? Name);

internal sealed record CreateKeyRequest(DateTimeOffset? ExpiresAtUtc);

internal sealed record ClientResponse(Guid Id, string Name, long Version);

// ApiKey is the raw key. This response is the only time it is ever returned.
internal sealed record KeyCreatedResponse(Guid KeyId, string ApiKey, DateTimeOffset? ExpiresAtUtc);

internal sealed record KeyValidatedResponse(Guid ClientId, Guid KeyId, DateTimeOffset? ExpiresAtUtc);
