namespace KeyGate.Access.Domain;

// The result of creating a key. RawKey is the only copy of the secret and is shown once.
internal sealed record IssuedApiKey(Guid KeyId, string RawKey, DateTimeOffset? ExpiresAtUtc)
{
    // The default record ToString would print RawKey into any log line that formats this value.
    public override string ToString() => $"IssuedApiKey {{ KeyId = {KeyId}, RawKey = [redacted] }}";
}
