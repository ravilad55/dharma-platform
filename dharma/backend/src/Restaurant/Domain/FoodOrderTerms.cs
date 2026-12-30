namespace Dharma.Restaurant.Domain;

/// <summary>What an outlet asks for beyond the prices of its menu (doc 33 §2). Until somebody sets them there is no minimum and no fee.</summary>
public sealed record FoodOrderTerms
{
    public const string InvalidMinimumOrder = "minimum_order_invalid";
    public const string InvalidDeliveryFee = "delivery_fee_invalid";
    public const int CollectionInstructionsMaxLength = 300;
    /// <summary>₹10,000 and ₹1,000: against typing mistakes, not a business rule.</summary>
    public static readonly FoodMoney HighestMinimumOrder = FoodMoney.FromMinorUnits(1_000_000);
    public static readonly FoodMoney HighestDeliveryFee = FoodMoney.FromMinorUnits(100_000);

    private FoodOrderTerms(FoodMoney minimumOrder, FoodMoney deliveryFee, string? collectionInstructions) =>
        (MinimumOrder, DeliveryFee, CollectionInstructions) = (minimumOrder, deliveryFee, collectionInstructions);

    public static FoodOrderTerms None { get; } = new(FoodMoney.Zero, FoodMoney.Zero, null);

    /// <summary>For delivery only: the dishes alone must reach it, without the fee.</summary>
    public FoodMoney MinimumOrder { get; }
    /// <summary>The same for every order and distance.</summary>
    public FoodMoney DeliveryFee { get; }
    /// <summary>For takeaway. Text of the partner that customers read.</summary>
    public string? CollectionInstructions { get; }
    /// <summary>Has its own command, so that a change of one never resets the other.</summary>
    public FoodCashTerms Cash { get; init; } = FoodCashTerms.Off;

    /// <param name="minimumOrderMinor">Paise.</param>
    /// <param name="deliveryFeeMinor">Paise.</param>
    /// <param name="collectionInstructions">Already cleaned. Null: none.</param>
    public static FoodOrderTerms Create(long minimumOrderMinor, long deliveryFeeMinor, string? collectionInstructions)
    {
        if (minimumOrderMinor < 0 || minimumOrderMinor > HighestMinimumOrder.MinorUnits)
            throw new FoodRuleException(InvalidMinimumOrder, "The minimum order must be from ₹0 to ₹10,000.");
        if (deliveryFeeMinor < 0 || deliveryFeeMinor > HighestDeliveryFee.MinorUnits)
            throw new FoodRuleException(InvalidDeliveryFee, "The delivery fee must be from ₹0 to ₹1,000.");
        return new FoodOrderTerms(FoodMoney.FromMinorUnits(minimumOrderMinor), FoodMoney.FromMinorUnits(deliveryFeeMinor), collectionInstructions);
    }

    /// <summary>From stored values, which the database has checked.</summary>
    public static FoodOrderTerms Restore(long minimumOrderMinor, long deliveryFeeMinor, string? collectionInstructions) =>
        new(FoodMoney.FromMinorUnits(minimumOrderMinor), FoodMoney.FromMinorUnits(deliveryFeeMinor), collectionInstructions);
}
