namespace OrderApi.Responses;

public record OrderResponse(
    int Id,
    string Reference,
    string CustomerEmail,
    string Country,
    bool Express,
    decimal Subtotal,
    decimal Discount,
    decimal Shipping,
    decimal Total,
    DateTime CreatedAtUtc,
    IReadOnlyList<OrderLineResponse> Items)
{
    public bool Ok => true;
}

public record OrderLineResponse(string Sku, int Quantity, decimal UnitPrice, decimal LineTotal);

public record OrderErrorResponse(string Field, string Message)
{
    public bool Ok => false;
}
