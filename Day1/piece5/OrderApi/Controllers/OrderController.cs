using Microsoft.AspNetCore.Mvc;
using OrderApi.Requests;
using OrderApi.Responses;
using OrderApi.Services;

namespace OrderApi.Controllers;

[Route("api/orders")]
public class OrderController(IOrderService orderService) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<OrderResponse>> Post(
        [FromBody] CreateOrderRequest? request, CancellationToken cancellationToken)
    {
        var result = await orderService.CreateAsync(request, cancellationToken);

        return result switch
        {
            OrderCreationResult.Created created => StatusCode(StatusCodes.Status201Created, created.Order),
            OrderCreationResult.Invalid invalid => BadRequest(new OrderErrorResponse(invalid.Field, invalid.Message)),
            OrderCreationResult.DuplicateReference => Conflict(new OrderErrorResponse(
                "reference", "An order with this reference already exists.")),
            _ => throw new InvalidOperationException("Unknown order creation result.")
        };
    }
}
