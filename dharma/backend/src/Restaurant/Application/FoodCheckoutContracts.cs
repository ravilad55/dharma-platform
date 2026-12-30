namespace Dharma.Restaurant.Application;

// The checkout quote for the food cart (doc 33). It is no order, reserves nothing and has nothing to do with the checkout of Pooja Samagri.

/// <summary>There is no amount here on purpose. The cart is always the one of the signed-in customer.</summary>
/// <param name="Fulfilment"><c>delivery</c> or <c>takeaway</c>.</param>
/// <param name="AddressId">One of the customer's own addresses. Required for delivery, ignored for takeaway.</param>
public sealed record FoodQuoteRequest(string? Fulfilment, Guid? AddressId);

public static class FoodQuoteStatus
{
    /// <summary>Can be ordered as it is.</summary>
    public const string Ready = "ready";
    /// <summary>A price or the total has changed. The customer must agree first.</summary>
    public const string NeedsConfirmation = "needs_confirmation";
    /// <summary>Cannot be ordered: <see cref="FoodQuoteView.Blockers"/>. There is no quote id.</summary>
    public const string Blocked = "blocked";
}

public static class FoodQuoteWarnings
{
    /// <summary>A dish has another price than when it was added to the cart.</summary>
    public const string PriceChanged = "price_changed";
    /// <summary>The last quote for the same cart and way of delivery had another total.</summary>
    public const string TotalChanged = "total_changed";
}

public sealed record FoodQuoteOutlet(Guid Id, string Name, string? Kind);

/// <param name="Id">The address that the customer chose.</param>
/// <param name="PostalCode">What the delivery area was checked with.</param>
public sealed record FoodQuoteAddress(Guid Id, string PostalCode);

/// <param name="Address">Null for a cloud kitchen: its street is never shown to customers.</param>
/// <param name="Instructions">Text of the partner. Null if there is none.</param>
public sealed record FoodQuotePickup(CatalogueAddress? Address, string? Instructions);

/// <param name="Id">The add-on.</param>
/// <param name="Name">Its name now.</param>
/// <param name="PriceMinor">Paise for one unit. Null if the line has a problem.</param>
public sealed record FoodQuoteAddOn(Guid Id, string Name, long? PriceMinor);

/// <summary>All amounts are paise and null if the line has a problem.</summary>
/// <param name="Id">The line of the cart.</param>
/// <param name="ItemId">The dish.</param>
/// <param name="Name">Of the dish now.</param>
/// <param name="SizeName">Null for a single price.</param>
/// <param name="AddOns">By name.</param>
/// <param name="Quantity">Units.</param>
/// <param name="Problem">Why it cannot be ordered now, as in the cart. Null if it can.</param>
/// <param name="BasePriceMinor">One unit without add-ons.</param>
/// <param name="AddOnsMinor">The add-ons of one unit.</param>
/// <param name="UnitPriceMinor">Both together.</param>
/// <param name="PreviousUnitPriceMinor">When the dish was added to the cart. Null if that is still the price.</param>
/// <param name="LineTotalMinor">All units.</param>
public sealed record FoodQuoteLine(
    Guid Id, Guid ItemId, string Name, string? SizeName, IReadOnlyList<FoodQuoteAddOn> AddOns, int Quantity, string? Problem, long? BasePriceMinor, long? AddOnsMinor,
    long? UnitPriceMinor, long? PreviousUnitPriceMinor, long? LineTotalMinor);

/// <summary>How this order could be paid. It is information: the order checks it again.</summary>
/// <param name="CashOnDelivery">Whether cash is possible, on delivery or at the counter.</param>
/// <param name="CashProblem"><c>cod_not_offered</c> or <c>cod_limit_exceeded</c>; null if cash is possible.</param>
/// <param name="CashMaximumMinor">Paise. Null if there is no limit, or no cash.</param>
/// <param name="Online">Whether this server takes online payments.</param>
public sealed record FoodQuotePayment(bool CashOnDelivery, string? CashProblem, long? CashMaximumMinor, bool Online);

/// <param name="QuoteId">What an order will name. Null if blocked.</param>
/// <param name="Status">A value of <see cref="FoodQuoteStatus"/>.</param>
/// <param name="ExpiresAt">Null if blocked.</param>
/// <param name="CartVersion">The cart it was made of. Any change of the cart ends the quote.</param>
/// <param name="Currency">Of all amounts.</param>
/// <param name="Outlet">Who sells.</param>
/// <param name="Fulfilment"><c>delivery</c> or <c>takeaway</c>.</param>
/// <param name="Address">For delivery only.</param>
/// <param name="Collection">For takeaway only. Null if the outlet is not available.</param>
/// <param name="Items">Every line of the cart, also with a problem.</param>
/// <param name="ItemsMinor">Paise of the lines without a problem.</param>
/// <param name="AddOnsMinor">The share of the add-ons in it.</param>
/// <param name="DeliveryFeeMinor">0 for takeaway.</param>
/// <param name="Taxes">What is known about them.</param>
/// <param name="TotalMinor">What the customer would pay. Null if blocked.</param>
/// <param name="PreviousTotalMinor">With <see cref="FoodQuoteWarnings.TotalChanged"/>.</param>
/// <param name="MinimumOrderMinor">For delivery; compared with <paramref name="ItemsMinor"/>. 0 if there is none.</param>
/// <param name="Payment">Which payment methods are possible.</param>
/// <param name="Blockers">All reasons at once.</param>
/// <param name="Warnings">Values of <see cref="FoodQuoteWarnings"/>.</param>
public sealed record FoodQuoteView(
    Guid? QuoteId, string Status, DateTimeOffset? ExpiresAt, long CartVersion, string Currency, FoodQuoteOutlet Outlet, string Fulfilment, FoodQuoteAddress? Address,
    FoodQuotePickup? Collection, IReadOnlyList<FoodQuoteLine> Items, long ItemsMinor, long AddOnsMinor, long DeliveryFeeMinor, FoodTaxes Taxes, long? TotalMinor,
    long? PreviousTotalMinor, long MinimumOrderMinor, FoodQuotePayment Payment, IReadOnlyList<string> Blockers, IReadOnlyList<string> Warnings);

/// <summary>The refusals of the checkout are <see cref="FoodCartException"/>s with these codes, or with those of the cart.</summary>
public static class FoodCheckoutErrors
{
    public const string InvalidFulfilment = "fulfilment_invalid";
    public const string AddressRequired = "address_required";
    public const string AddressNotFound = "address_not_found";
    public const string AccountNotEligible = "account_not_eligible";
    public const string CartEmpty = "food_cart_empty";
    /// <summary>Unknown, of another customer, or replaced by a newer quote.</summary>
    public const string QuoteNotFound = "food_quote_not_found";
    /// <summary>One quote gives one order.</summary>
    public const string QuoteUsed = "food_quote_used";
    public const string QuoteExpired = "food_quote_expired";
    /// <summary>Cart, prices, address or outlet are not what the quote says. A new quote tells the present state.</summary>
    public const string QuoteChanged = "food_quote_changed";
}

/// <summary>Checks and prices the food cart of one customer. Every answer is made from the database at that moment.</summary>
/// <exception cref="FoodCartException">The request cannot be done.</exception>
public interface IFoodCheckoutService
{
    /// <summary>Replaces the customer's last quote, unless the answer is blocked. It does not extend the life of the cart.</summary>
    Task<FoodQuoteView> QuoteAsync(Guid customerId, FoodQuoteRequest request, CancellationToken cancellationToken = default);
    /// <summary>The customer agrees to the changed prices of exactly this quote. Everything is checked again. It does not extend the quote.</summary>
    Task<FoodQuoteView> ConfirmAsync(Guid customerId, Guid quoteId, CancellationToken cancellationToken = default);
}
