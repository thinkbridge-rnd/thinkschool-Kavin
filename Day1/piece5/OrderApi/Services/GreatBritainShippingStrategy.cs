namespace OrderApi.Services;

public sealed class GreatBritainShippingStrategy : IShippingStrategy
{
    private const decimal ReducedExpressShippingThreshold = 1000m;
    private const decimal StandardFee = 50m;
    private const decimal ExpressFee = 110m;
    private const decimal ReducedExpressFee = 75m;

    public string CountryCode => "GB";

    public decimal Calculate(bool express, decimal subtotal) =>
        !express ? StandardFee : subtotal < ReducedExpressShippingThreshold ? ExpressFee : ReducedExpressFee;
}
