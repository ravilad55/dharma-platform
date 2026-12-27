namespace Dharma.Restaurant.Domain;

/// <summary>What an outlet is. A business may have outlets of both kinds. There is no member with the value 0, so a kind nobody chose is invalid.</summary>
public enum OutletKind
{
    Restaurant = 1,
    /// <summary>Has no guests on site, so it never offers dine-in. Several brands in one kitchen are several outlets at the same address.</summary>
    CloudKitchen = 2
}

/// <summary>How a customer gets an order. Dine-in is not among them: it is only information about an outlet in the MVP.</summary>
public enum FulfilmentType
{
    Takeaway = 1,
    Delivery = 2
}

/// <summary>A rule of the food domain refused a change. <see cref="Code"/> is stable and meant for programs.</summary>
public sealed class FoodRuleException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// The kind of an outlet with the services it offers. An impossible combination cannot be created. Takeaway and delivery are independent.
/// </summary>
public sealed record OutletServices
{
    public const string CloudKitchenDineIn = "cloud_kitchen_dine_in";
    public const string NoService = "outlet_no_service";

    private OutletServices(OutletKind kind, bool dineIn, bool takeaway, bool delivery)
    {
        Kind = kind;
        DineIn = dineIn;
        Takeaway = takeaway;
        Delivery = delivery;
    }

    public OutletKind Kind { get; }
    public bool DineIn { get; }
    public bool Takeaway { get; }
    public bool Delivery { get; }

    public static OutletServices Create(OutletKind kind, bool dineIn, bool takeaway, bool delivery)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown outlet kind.");
        if (kind == OutletKind.CloudKitchen && dineIn) throw new FoodRuleException(CloudKitchenDineIn, "A cloud kitchen cannot offer dine-in.");
        if (!dineIn && !takeaway && !delivery) throw new FoodRuleException(NoService, "An outlet must offer at least one service.");
        return new OutletServices(kind, dineIn, takeaway, delivery);
    }

    public bool Offers(FulfilmentType fulfilment) => fulfilment switch
    {
        FulfilmentType.Takeaway => Takeaway,
        FulfilmentType.Delivery => Delivery,
        _ => throw new ArgumentOutOfRangeException(nameof(fulfilment), fulfilment, "Unknown fulfilment type.")
    };
}
