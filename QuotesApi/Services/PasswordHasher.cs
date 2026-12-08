using System.Security.Cryptography;
using System.Text;

namespace QuotesApi.Services;

// Keeps the BCrypt rules in one place: the work factor, the 72-byte limit,
// and the dummy hash used when an email is not found.
public static class PasswordHasher
{
    public const int WorkFactor = 12;

    // BCrypt only uses the first 72 bytes of the password. Longer passwords are
    // rejected instead of being silently truncated.
    public const int MaxPasswordBytes = 72;

    // A hash of a random password nobody knows, made with the same work factor as
    // real hashes. Checking against it costs the same time as checking a real user.
    private static readonly Lazy<string> DummyHash = new(() =>
        BCrypt.Net.BCrypt.HashPassword(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), WorkFactor));

    public static bool IsWithinLengthLimit(string password) =>
        Encoding.UTF8.GetByteCount(password) <= MaxPasswordBytes;

    public static string Hash(string password)
    {
        EnsureWithinLengthLimit(password);
        return BCrypt.Net.BCrypt.HashPassword(password, WorkFactor);
    }

    public static bool Verify(string password, string passwordHash)
    {
        EnsureWithinLengthLimit(password);
        return BCrypt.Net.BCrypt.Verify(password, passwordHash);
    }

    // Used when no user has the email, so the response takes about as long as a wrong password.
    public static void VerifyAgainstDummyHash(string password) => Verify(password, DummyHash.Value);

    private static void EnsureWithinLengthLimit(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        if (!IsWithinLengthLimit(password))
            throw new ArgumentException($"Password must be {MaxPasswordBytes} UTF-8 bytes or fewer.", nameof(password));
    }
}
