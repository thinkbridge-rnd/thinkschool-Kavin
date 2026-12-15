namespace OrderApi.Requests;

public class CreateOrderLineRequest
{
    public string? Sku { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}
