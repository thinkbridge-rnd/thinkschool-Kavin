namespace OrderApi.Services;

public sealed class IndiaShippingStrategy : IShippingStrategy
{
    private const decimal FreeStandardShippingThreshold = 100m;
    private const decimal StandardFee = 20m;
    private const decimal ExpressFee = 60m;

    public string CountryCode => "IN";

    public decimal Calculate(bool express, decimal subtotal) =>
        express ? ExpressFee : subtotal < FreeStandardShippingThreshold ? StandardFee : 0m;
}
