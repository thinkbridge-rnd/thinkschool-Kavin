namespace QuotesApi.Models;

// A person who can log in. Only the BCrypt hash of the password is stored.
public sealed class User
{
    public int Id { get; private set; }
    public string Email { get; private set; } = string.Empty;
    public string PasswordHash { get; private set; } = string.Empty;

    // EF Core uses this constructor when loading a user.
    private User()
    {
    }

    public User(string email, string passwordHash)
    {
        if (string.IsNullOrWhiteSpace(email))
            throw new ArgumentException("Email is required.", nameof(email));
        if (string.IsNullOrWhiteSpace(passwordHash))
            throw new ArgumentException("Password hash is required.", nameof(passwordHash));

        Email = NormalizeEmail(email);
        PasswordHash = passwordHash;
    }

    // Emails are stored trimmed and lowercased, so the unique index treats
    // "Ada@Example.com" and "ada@example.com" as the same address.
    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();
}
