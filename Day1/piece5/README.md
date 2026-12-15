# Day 1, Piece 5 — Real AI-assisted work, Attempt 2

## Shipping refactor

The [Piece 4 baseline](https://github.com/vrkavin003-hub/OrderRefactoring/tree/c2709f641d05999354b8a7a8b0249a17b0446baa) calculated all country-specific fees in `OrderService`. The refactor delegates shipping fees to registered strategies. The service still passes the subtotal before discounts and retains ownership of validation, discounts, and persistence.

**Before**, from the [Piece 4 shipping switch](https://github.com/vrkavin003-hub/OrderRefactoring/blob/c2709f641d05999354b8a7a8b0249a17b0446baa/OrderApi/Services/OrderService.cs#L152-L161):

```csharp
private static decimal CalculateShipping(string country, bool express, decimal subtotal) => (country, express) switch
{
    (India, false) => subtotal < IndiaFreeStandardShippingThreshold ? IndiaStandardFee : 0m,
    (India, true) => IndiaExpressFee,
    (UnitedStates, false) => UnitedStatesStandardFee,
    (UnitedStates, true) => subtotal < ReducedExpressShippingThreshold ? UnitedStatesExpressFee : UnitedStatesReducedExpressFee,
    (GreatBritain, false) => GreatBritainStandardFee,
    (GreatBritain, true) => subtotal < ReducedExpressShippingThreshold ? GreatBritainExpressFee : GreatBritainReducedExpressFee,
    _ => throw new ArgumentOutOfRangeException(nameof(country))
};
```

**After**, from [OrderService.cs](OrderApi/Services/OrderService.cs#L147-L150):

```csharp
private decimal CalculateShipping(string country, bool express, decimal subtotal) =>
    shippingStrategies.TryGetValue(country, out var strategy)
        ? strategy.Calculate(express, subtotal)
        : throw new ArgumentOutOfRangeException(nameof(country));
```

[OrderService receives the repository and strategy collection through its single constructor](OrderApi/Services/OrderService.cs#L22-L29). To support another country, implement [IShippingStrategy](OrderApi/Services/IShippingStrategy.cs) with a unique uppercase `CountryCode` and register it in [Program.cs](OrderApi/Program.cs#L12-L14). The [France test](OrderApi.Tests/OrderServiceTests.cs#L409-L437) supplies a fourth strategy and confirms that the same service normalizes the country, passes the original subtotal, applies the new fee, and saves the order.

Existing strategies: [India](OrderApi/Services/IndiaShippingStrategy.cs), [United States](OrderApi/Services/UnitedStatesShippingStrategy.cs), and [Great Britain](OrderApi/Services/GreatBritainShippingStrategy.cs).

## AI assistance and human review

- **Claude Code** extracted the country strategies and initially kept a convenience constructor that created the strategies manually. I reviewed the duplication and asked Claude to remove that constructor and retain constructor injection through `IEnumerable<IShippingStrategy>`. The final service has one constructor. This review request was verified in the local Claude Code session.
- **ChatGPT** assisted with three single-case tests, listed below.
- **GitHub Copilot Chat** was used with comment-based prompts because inline suggestions were unavailable. I reviewed a suggestion that asserted an exact number of repository calls and asked for behavior assertions instead. The final test checks that customer-history lookup was skipped and the order was never saved. This account comes from my review notes. The final assertions are visible in the test source.

| Assistance | Test and verified behavior | Cases |
| --- | --- | ---: |
| ChatGPT | [Negative quantity on the second item](OrderApi.Tests/OrderServiceTests.cs#L262-L299) returns an item-specific validation error and saves nothing. | 1 |
| ChatGPT | [US express shipping](OrderApi.Tests/OrderServiceTests.cs#L306-L345) uses the subtotal before the discount. | 1 |
| ChatGPT | [Unsupported country](OrderApi.Tests/OrderServiceTests.cs#L352-L375) returns a country validation error and saves nothing. | 1 |
| Copilot Chat | [Negative quantities](OrderApi.Tests/OrderServiceTests.cs#L382-L402) of `-100` and `int.MinValue` skip customer-history lookup and save nothing. | 2 |
| Copilot Chat | [A newly registered strategy](OrderApi.Tests/OrderServiceTests.cs#L409-L437) supplies the France shipping fee without changes to the service. | 1 |
| Copilot Chat | [Missing and unregistered countries](OrderApi.Tests/OrderServiceTests.cs#L444-L477) return validation errors and save nothing. The inputs are unregistered `US`, null, and whitespace. | 3 |

## Verification

- Piece 4 baseline: **30 passed, 0 failed, 0 skipped**.
- Developer's final local run: Release build **5.8 s**. **39 passed, 0 failed, 0 skipped** in **4.7 s**.
- Independent local rerun: Release build **2.71 s**, **0 warnings and 0 errors**. **39 passed, 0 failed, 0 skipped** in **2.499 s**.
- The [isolated solution](OrderRefactoring.sln) runs independently of the root Quotes API solution. The existing [GitHub Actions workflow](../../.github/workflows/ci.yml) lists only the root Quotes API test projects. It does not execute this suite.

Run from this folder:

```powershell
dotnet build OrderRefactoring.sln --configuration Release
dotnet test OrderRefactoring.sln --configuration Release --no-build -p:TestingPlatformDotnetTestSupport=true
```

[Read the assessment reflection](AI_REFLECTION.md).
