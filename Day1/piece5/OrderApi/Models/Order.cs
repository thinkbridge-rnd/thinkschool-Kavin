namespace OrderApi.Models;

public class Order
{
    public int Id { get; set; }
    public string Reference { get; set; } = "";
    public string CustomerEmail { get; set; } = "";
    public string Country { get; set; } = "";
    public bool Express { get; set; }
    public decimal Subtotal { get; set; }
    public decimal Discount { get; set; }
    public decimal Shipping { get; set; }
    public decimal Total { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public List<OrderLine> Lines { get; set; } = [];
}
