using QuotesApi.Models;

namespace QuotesApi.Repositories;

public interface IUserRepository
{
    // The email must already be normalized with User.NormalizeEmail.
    Task<User?> GetByEmailAsync(string normalizedEmail, CancellationToken ct);

    Task AddAsync(User user, CancellationToken ct);
}
