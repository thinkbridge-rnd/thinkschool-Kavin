namespace KeyGate.Access.Domain;

// Stable codes so the application layer can map a rule violation to a response
// without parsing message text.
internal enum AccessErrorCode
{
    NotOwner,
    ApiKeyLimitReached,
    ApiKeyNotFound,
    InvalidExpiry,
}
