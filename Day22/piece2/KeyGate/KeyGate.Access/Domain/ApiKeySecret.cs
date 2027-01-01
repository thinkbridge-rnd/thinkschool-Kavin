using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace KeyGate.Access.Domain;

// Generates API keys and hashes them. The raw key exists only in the value returned to the
// caller who creates it; the system stores and compares only the hash.
internal static class ApiKeySecret
{
    public const string Prefix = "kg_";

    // 32 random bytes = 256 bits of entropy from the operating system's CSPRNG.
    private const int RandomByteCount = 32;

    public static string Generate()
    {
        var bytes = RandomNumberGenerator.GetBytes(RandomByteCount);
        return Prefix + Base64Url.EncodeToString(bytes);
    }

    // Plain SHA-256 (no salt, no work factor) is enough here because the input is a 256-bit
    // random value: there is nothing to guess or to precompute, unlike a user-chosen password.
    // Lowercase hex keeps the value easy to index and compare on any database provider.
    public static string Hash(string rawKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(rawKey);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rawKey)));
    }
}
