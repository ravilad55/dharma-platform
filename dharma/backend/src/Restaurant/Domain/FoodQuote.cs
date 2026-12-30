namespace Dharma.Restaurant.Domain;

/// <summary>How long a quote of the checkout counts (doc 33 §4).</summary>
public static class FoodQuoteRules
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    /// <summary>Never longer than the cart it was made of.</summary>
    public static DateTimeOffset ExpiryOf(DateTimeOffset now, DateTimeOffset lastCartActivity)
    {
        var (own, cart) = (now + Lifetime, lastCartActivity + FoodCartLimits.Lifetime);
        return own < cart ? own : cart;
    }

    /// <summary>The end itself is expired.</summary>
    public static bool IsExpired(DateTimeOffset expiresAt, DateTimeOffset now) => now >= expiresAt;
}

/// <summary>Why no order is possible at the moment. Spelled out, because clients receive these codes.</summary>
public static class FoodCheckoutBlockers
{
    /// <summary>Not public any more: business, outlet, licence or menu. Which one is not told.</summary>
    public const string OutletUnavailable = "outlet_unavailable";
    /// <summary>Outside the opening hours, or a closure.</summary>
    public const string OutletClosed = "outlet_closed";
    public const string OutletNotTakingOrders = "outlet_not_taking_orders";
    public const string FulfilmentNotOffered = "fulfilment_not_offered";
    /// <summary>The address has no Indian PIN code.</summary>
    public const string AddressInvalid = "address_invalid";
    public const string PinNotServed = "pin_not_served";
    /// <summary>The lines name their problem.</summary>
    public const string ItemsUnavailable = "items_unavailable";
    public const string MinimumNotReached = "minimum_not_reached";

    /// <summary>Null if the outlet takes the order.</summary>
    public static string? Of(OrderAcceptanceReason reason) => reason switch
    {
        OrderAcceptanceReason.Accepted => null,
        OrderAcceptanceReason.FulfilmentNotOffered => FulfilmentNotOffered,
        OrderAcceptanceReason.TemporarilyClosed or OrderAcceptanceReason.OutsideOpeningHours => OutletClosed,
        OrderAcceptanceReason.OutletPaused => OutletNotTakingOrders,
        _ => OutletUnavailable
    };
}
