namespace OrderApi.Services;

public sealed class UnitedStatesShippingStrategy : IShippingStrategy
{
    private const decimal ReducedExpressShippingThreshold = 1000m;
    private const decimal StandardFee = 55m;
    private const decimal ExpressFee = 120m;
    private const decimal ReducedExpressFee = 80m;

    public string CountryCode => "US";

    public decimal Calculate(bool express, decimal subtotal) =>
        !express ? StandardFee : subtotal < ReducedExpressShippingThreshold ? ExpressFee : ReducedExpressFee;
}
