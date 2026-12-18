using OrderApi.Models;

namespace OrderApi.Repositories;

public interface IOrderRepository
{
    Task<bool> ReferenceExistsAsync(string reference, CancellationToken cancellationToken);
    Task<int> CountOrdersForEmailAsync(string email, CancellationToken cancellationToken);

    // False means the reference already exists. Other failures propagate to the caller.
    Task<bool> TryAddAsync(Order order, CancellationToken cancellationToken);
}
