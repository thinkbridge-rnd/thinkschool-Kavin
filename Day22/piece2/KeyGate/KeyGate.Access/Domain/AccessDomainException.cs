namespace KeyGate.Access.Domain;

// Thrown when a business rule of the Access domain is broken. Invalid arguments (empty
// owner, blank name) throw ArgumentException instead: those are caller bugs, not rules.
// Messages never contain key material.
internal sealed class AccessDomainException : Exception
{
    public AccessDomainException(AccessErrorCode code, string message)
        : base(message)
    {
        Code = code;
    }

    public AccessErrorCode Code { get; }
}
