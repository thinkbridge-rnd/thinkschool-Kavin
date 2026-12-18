namespace OrderApi.Services;

/// <summary>
/// Shipping rules for one destination country. Register a new implementation in DI to
/// support another country; <see cref="OrderService"/> does not need to change.
/// </summary>
public interface IShippingStrategy
{
    string CountryCode { get; }

    /// <param name="subtotal">The order subtotal before any discount.</param>
    decimal Calculate(bool express, decimal subtotal);
}
