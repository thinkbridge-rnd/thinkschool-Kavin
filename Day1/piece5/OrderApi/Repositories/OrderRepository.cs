using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OrderApi.Data;
using OrderApi.Models;

namespace OrderApi.Repositories;

public class OrderRepository(OrderDbContext db, ILogger<OrderRepository> logger) : IOrderRepository
{
    private const int SqliteUniqueConstraintViolation = 2067;

    public Task<bool> ReferenceExistsAsync(string reference, CancellationToken cancellationToken) =>
        db.Orders.AnyAsync(order => order.Reference == reference, cancellationToken);

    public Task<int> CountOrdersForEmailAsync(string email, CancellationToken cancellationToken) =>
        db.Orders.CountAsync(order => order.CustomerEmail == email, cancellationToken);

    public async Task<bool> TryAddAsync(Order order, CancellationToken cancellationToken)
    {
        await db.Orders.AddAsync(order, cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        // Orders.Reference is the only non-primary unique constraint in the order schema.
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException
               { SqliteExtendedErrorCode: SqliteUniqueConstraintViolation })
        {
            logger.LogInformation("Could not save order {OrderReference} because the reference already exists.", order.Reference);

            foreach (var line in order.Lines.ToArray())
            {
                db.Entry(line).State = EntityState.Detached;
            }

            db.Entry(order).State = EntityState.Detached;
            return false;
        }
    }
}
