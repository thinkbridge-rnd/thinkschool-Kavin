using OrderApi.Requests;
using OrderApi.Responses;

namespace OrderApi.Services;

public interface IOrderService
{
    Task<OrderCreationResult> CreateAsync(CreateOrderRequest? request, CancellationToken cancellationToken);
}

public abstract record OrderCreationResult
{
    public sealed record Created(OrderResponse Order) : OrderCreationResult;
    public sealed record Invalid(string Field, string Message) : OrderCreationResult;
    public sealed record DuplicateReference : OrderCreationResult;
}
