using Dharma.Restaurant.Domain;

namespace Dharma.Restaurant.Application;

public static class FoodTaxModes
{
    /// <summary>Decision D9 (doc 30): prices include the applicable taxes. Rates and shares are not known here and must not be claimed.</summary>
    public const string IncludedInPrices = "included_in_prices";
}

/// <param name="Name">For example the name of a tax.</param>
/// <param name="AmountMinor">Paise.</param>
/// <param name="IsIncluded">Whether it is a share of the prices instead of an addition.</param>
public sealed record FoodTaxComponent(string Name, long AmountMinor, bool IsIncluded);

/// <param name="Mode">A value of <see cref="FoodTaxModes"/>.</param>
/// <param name="AddedMinor">Paise on top of the prices.</param>
/// <param name="Components">Empty as long as no split is approved.</param>
public sealed record FoodTaxes(string Mode, long AddedMinor, IReadOnlyList<FoodTaxComponent> Components);

/// <param name="OutletId">Whose sale it is.</param>
/// <param name="Fulfilment">Delivery or takeaway.</param>
/// <param name="Items">All dishes with their add-ons.</param>
/// <param name="DeliveryFee">Zero for takeaway.</param>
internal sealed record FoodTaxBase(Guid OutletId, FulfilmentType Fulfilment, FoodMoney Items, FoodMoney DeliveryFee);

/// <summary>
/// The only place where a tax can come into an amount (doc 33 §5). A model with rates replaces the implementation once a tax adviser has confirmed it; quotes
/// that were made with another result are refused as changed.
/// </summary>
internal interface IFoodTaxCalculator
{
    FoodTaxes Calculate(FoodTaxBase taxable);
}

internal sealed class TaxesIncludedInPrices : IFoodTaxCalculator
{
    public FoodTaxes Calculate(FoodTaxBase taxable) => new(FoodTaxModes.IncludedInPrices, 0, []);
}
