namespace OrderApi.Requests;

public class CreateOrderRequest
{
    public string? Reference { get; set; }
    public string? CustomerEmail { get; set; }
    public string? Country { get; set; }
    public bool Express { get; set; }
    public List<CreateOrderLineRequest?>? Items { get; set; }
}
