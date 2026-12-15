using OrderApi.Requests;

namespace OrderApi.Tests;

internal static class OrderRequests
{
    public static CreateOrderRequest StandardIndiaOrder(string? email = "student@example.com", int firstQuantity = 1) => new()
    {
        Reference = "REGRESSION-ORDER",
        CustomerEmail = email,
        Country = "IN",
        Express = false,
        Items =
        [
            new CreateOrderLineRequest { Sku = "BOOK", Quantity = firstQuantity, UnitPrice = 120m },
            new CreateOrderLineRequest { Sku = "PEN", Quantity = 1, UnitPrice = 50m }
        ]
    };
}
