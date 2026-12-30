using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

// Orders for food (doc 34). They have nothing to do with the orders of Pooja Samagri.

/// <summary>There is no amount, dish or address here on purpose: all of them come from the quote that the server made.</summary>
/// <param name="QuoteId">The quote that the customer saw. Naming it is the customer's agreement to exactly this quote; after a change of price it must have been confirmed before.</param>
/// <param name="PaymentMethod"><c>cod</c> or <c>online</c>.</param>
public sealed record PlaceFoodOrder(Guid? QuoteId, string? PaymentMethod);

/// <param name="Id">The outlet.</param>
/// <param name="Name">When the order was placed.</param>
/// <param name="Kind"><c>restaurant</c> or <c>cloud_kitchen</c>.</param>
public sealed record FoodOrderOutlet(Guid Id, string Name, string Kind);

/// <param name="Name">Null if the account of a takeaway customer has no name.</param>
/// <param name="Phone">For questions about this order.</param>
public sealed record FoodOrderContact(string? Name, string Phone);

public sealed record FoodOrderAddress(string Line1, string? Line2, string City, string State, string PostalCode, string Country);

/// <param name="Name">When the order was placed.</param>
/// <param name="GroupName">What the customer chose it from.</param>
/// <param name="Quantity">Units: one for each unit of the dish.</param>
/// <param name="PriceMinor">Paise for one unit.</param>
/// <param name="TotalMinor">All units. It is part of the line's total.</param>
public sealed record FoodOrderAddOn(string Name, string GroupName, int Quantity, long PriceMinor, long TotalMinor);

/// <param name="ItemId">The dish. The menu may no longer have it.</param>
/// <param name="Name">When the order was placed.</param>
/// <param name="SizeName">Null for a single price.</param>
/// <param name="AddOns">By name.</param>
/// <param name="Quantity">Units.</param>
/// <param name="BasePriceMinor">Paise for one unit without add-ons.</param>
/// <param name="AddOnsMinor">The add-ons of one unit.</param>
/// <param name="UnitPriceMinor">Both together.</param>
/// <param name="LineTotalMinor">All units.</param>
public sealed record FoodOrderLine(
    Guid ItemId, string Name, string? SizeName, IReadOnlyList<FoodOrderAddOn> AddOns, int Quantity, long BasePriceMinor, long AddOnsMinor, long UnitPriceMinor, long LineTotalMinor);

/// <summary>What has happened to an order, for its customer.</summary>
/// <param name="Status">As in <see cref="FoodOrderView"/>.</param>
/// <param name="At">When the server recorded it.</param>
public sealed record FoodOrderMoment(string Status, DateTimeOffset At);

/// <summary>Everything except the two states, their history and the review is as it was when the order was placed, whatever happened to menu, outlet and address since then.</summary>
/// <param name="Id">The order.</param>
/// <param name="Reference">For people.</param>
/// <param name="Status"><c>pending_payment</c>, <c>placed</c>, <c>accepted</c>, <c>preparing</c>, <c>ready_for_pickup</c>, <c>ready_for_dispatch</c>, <c>dispatched</c>, <c>completed</c>, <c>rejected</c>, <c>expired</c> or <c>cancelled</c> (doc 38 §2).</param>
/// <param name="PaymentMethod"><c>cod</c> or <c>online</c>.</param>
/// <param name="PaymentStatus">Where the money stands (doc 35 §4). Cash stays <c>pending</c>.</param>
/// <param name="PaymentExpiresAt">Until when an online order must be paid. Null for cash.</param>
/// <param name="PaymentInReview">Money has arrived that does not pay this order, for example too late. Dharma looks at it.</param>
/// <param name="CreatedAt">When it was placed.</param>
/// <param name="Currency">Of all amounts.</param>
/// <param name="Outlet">Who sells.</param>
/// <param name="Fulfilment"><c>delivery</c> or <c>takeaway</c>.</param>
/// <param name="Contact">Of the customer.</param>
/// <param name="Address">For delivery only.</param>
/// <param name="Collection">For takeaway only.</param>
/// <param name="Items">In the order of the cart.</param>
/// <param name="ItemsMinor">Paise of all dishes with their add-ons.</param>
/// <param name="AddOnsMinor">The share of the add-ons in it.</param>
/// <param name="DeliveryFeeMinor">0 for takeaway.</param>
/// <param name="Taxes">As in the quote.</param>
/// <param name="TotalMinor">What the customer pays.</param>
public sealed record FoodOrderView(
    Guid Id, string Reference, string Status, string PaymentMethod, string PaymentStatus, DateTimeOffset? PaymentExpiresAt, bool PaymentInReview, DateTimeOffset CreatedAt, string Currency, FoodOrderOutlet Outlet, string Fulfilment, FoodOrderContact Contact,
    FoodOrderAddress? Address, FoodQuotePickup? Collection, IReadOnlyList<FoodOrderLine> Items, long ItemsMinor, long AddOnsMinor, long DeliveryFeeMinor, FoodTaxes Taxes, long TotalMinor)
{
    /// <summary>Why it ended without being completed, as far as customers are told (<see cref="Dharma.Restaurant.Domain.FoodOrderEnd"/>). Null otherwise.</summary>
    public string? EndReason { get; init; }
    /// <summary>The oldest first, beginning with the order itself.</summary>
    public IReadOnlyList<FoodOrderMoment> History { get; init; } = [];
}

/// <summary>One order in the customer's list. Phone number, address and dishes are only in the order itself.</summary>
/// <param name="Id">The order.</param>
/// <param name="Reference">For people.</param>
/// <param name="Status">As in <see cref="FoodOrderView"/>.</param>
/// <param name="PaymentMethod"><c>cod</c> or <c>online</c>.</param>
/// <param name="PaymentStatus">As in <see cref="FoodOrderView"/>.</param>
/// <param name="PaymentInReview">As in <see cref="FoodOrderView"/>.</param>
/// <param name="CreatedAt">When it was placed.</param>
/// <param name="Currency">Of the total.</param>
/// <param name="OutletName">When it was placed.</param>
/// <param name="Fulfilment"><c>delivery</c> or <c>takeaway</c>.</param>
/// <param name="ItemCount">Units of all dishes.</param>
/// <param name="TotalMinor">What the customer pays.</param>
public sealed record FoodOrderSummary(
    Guid Id, string Reference, string Status, string PaymentMethod, string PaymentStatus, bool PaymentInReview, DateTimeOffset CreatedAt, string Currency, string OutletName, string Fulfilment, int ItemCount, long TotalMinor)
{
    /// <summary>As in <see cref="FoodOrderView"/>.</summary>
    public string? EndReason { get; init; }
}

public sealed record FoodOrderPage(IReadOnlyList<FoodOrderSummary> Items, int Page, int PageSize, int TotalCount)
{
    public const int DefaultSize = 20;
    public const int MaxSize = 50;

    public static bool IsValid(int page, int pageSize) => page >= 1 && pageSize is >= 1 and <= MaxSize && Paging.OffsetFits(page, pageSize);
}

/// <summary>The refusals of an order are <see cref="FoodCartException"/>s with these codes, or with those of the checkout.</summary>
public static class FoodOrderErrors
{
    public const string QuoteRequired = "quote_required";
    public const string InvalidPaymentMethod = "payment_method_invalid";
    public const string InvalidKey = "idempotency_key_invalid";
    /// <summary>The key belongs to an order with another quote or payment method.</summary>
    public const string KeyConflict = "idempotency_conflict";
    /// <summary>The price has changed, and the customer has not agreed yet.</summary>
    public const string QuoteNotConfirmed = "food_quote_not_confirmed";
    public const string AddressIncomplete = "address_incomplete";
    /// <summary>Food orders are switched off on this server.</summary>
    public const string Disabled = "food_orders_disabled";
    public const string Busy = "food_order_busy";
    /// <summary>Send the same request again with the same key: it finds the order, or places it.</summary>
    public const string OutcomeUnknown = "food_order_outcome_unknown";
}

/// <summary>Whether this server takes new food orders. Off everywhere except in Development and Test, unless somebody turns it on (doc 34 §7).</summary>
public sealed record FoodOrdering(bool IsEnabled)
{
    /// <summary>How long an outlet may take to accept or reject (doc 38 §4).</summary>
    public TimeSpan AcceptanceTime { get; init; } = Dharma.Restaurant.Domain.FoodOrderLifecycle.DefaultAcceptanceTime;
}

/// <summary>Places and shows the food orders of one customer, who always comes from the verified token.</summary>
/// <exception cref="FoodCartException">The request cannot be done. Nothing was saved, except possibly with <see cref="FoodOrderErrors.OutcomeUnknown"/>.</exception>
public interface IFoodOrderService
{
    /// <param name="customerId">From the access token.</param>
    /// <param name="request">Quote and payment method.</param>
    /// <param name="idempotencyKey">Identifies the request. A repetition finds the same order.</param>
    /// <param name="correlationId">Of the HTTP request; kept with the first event of the order.</param>
    /// <param name="cancellationToken">Of the request.</param>
    Task<FoodOrderView> PlaceAsync(Guid customerId, PlaceFoodOrder request, string? idempotencyKey, string correlationId, CancellationToken cancellationToken = default);

    /// <summary>Null also for an order of somebody else.</summary>
    Task<FoodOrderView?> FindAsync(Guid customerId, Guid orderId, CancellationToken cancellationToken = default);

    /// <summary>The orders of this customer, the newest first. <see cref="FoodOrderPage.IsValid"/> must be true.</summary>
    Task<FoodOrderPage> ListAsync(Guid customerId, int page, int pageSize, CancellationToken cancellationToken = default);
}
