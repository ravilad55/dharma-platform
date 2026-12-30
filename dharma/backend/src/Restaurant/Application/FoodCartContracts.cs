namespace Dharma.Restaurant.Application;

// The food cart of a customer (doc 32). It has nothing to do with the cart of Pooja Samagri.

/// <summary>There is no price, name or total here on purpose: the server takes all of them from the menu.</summary>
/// <param name="OutletId">The outlet whose menu shows the dish.</param>
/// <param name="ItemId">The dish.</param>
/// <param name="SizeId">Exactly one for a dish with sizes, otherwise null.</param>
/// <param name="AddOnIds">Each at most once. Null: none.</param>
/// <param name="Quantity">1 to 99.</param>
/// <param name="ReplaceVersion">
/// Only after the customer agreed to lose the cart that a conflict described: its <see cref="FoodCartConflict.Version"/>. If the cart has changed since then,
/// nothing is lost and the conflict comes again.
/// </param>
public sealed record AddFoodCartItem(Guid OutletId, Guid ItemId, Guid? SizeId, IReadOnlyList<Guid>? AddOnIds, int Quantity, long? ReplaceVersion);

public static class FoodCartStatus
{
    public const string Empty = "empty";
    public const string Active = "active";
    /// <summary>30 minutes without a change. It is still shown, but can only be emptied or replaced.</summary>
    public const string Expired = "expired";
}

/// <param name="Id">The outlet.</param>
/// <param name="Name">Its name now.</param>
/// <param name="IsListed">Whether customers can still find it. If not, nothing of the cart can be ordered.</param>
/// <param name="Takeaway">A value of <see cref="CatalogueAvailability"/>.</param>
/// <param name="Delivery">The same, without a PIN code: at best <c>pin_required</c>.</param>
public sealed record FoodCartOutlet(Guid Id, string Name, bool IsListed, string Takeaway, string Delivery);

/// <param name="Id">The add-on.</param>
/// <param name="Name">Its name now.</param>
public sealed record FoodCartAddOn(Guid Id, string Name);

/// <param name="Id">The line.</param>
/// <param name="ItemId">The dish.</param>
/// <param name="Name">Of the dish now.</param>
/// <param name="SizeId">Null for a single price.</param>
/// <param name="SizeName">Null for a single price.</param>
/// <param name="AddOns">By name.</param>
/// <param name="Quantity">Units.</param>
/// <param name="Problem">Why it cannot be ordered now. Null if it can.</param>
/// <param name="UnitPriceMinor">Paise, with add-ons, as the menu says now. Null with a problem.</param>
/// <param name="PreviousUnitPriceMinor">What the menu said when the line was added. Null if that is still the price, or with a problem.</param>
/// <param name="LineTotalMinor">Null with a problem.</param>
public sealed record FoodCartLine(
    Guid Id, Guid ItemId, string Name, Guid? SizeId, string? SizeName, IReadOnlyList<FoodCartAddOn> AddOns, int Quantity, string? Problem, long? UnitPriceMinor,
    long? PreviousUnitPriceMinor, long? LineTotalMinor);

/// <param name="Version">Grows with every change. 0 if the customer never had a cart.</param>
/// <param name="Status">A value of <see cref="FoodCartStatus"/>.</param>
/// <param name="Currency">Of all amounts.</param>
/// <param name="Outlet">Null if the cart is empty.</param>
/// <param name="Items">In the order in which they were added.</param>
/// <param name="ItemCount">Units of all lines.</param>
/// <param name="SubtotalMinor">Paise, of the lines without a problem. Without fees and taxes.</param>
/// <param name="IsReady">Active, from a listed outlet, and no line has a problem. It promises nothing: an order is checked again.</param>
/// <param name="ExpiresAt">Null if the cart is empty.</param>
public sealed record FoodCartView(
    long Version, string Status, string Currency, FoodCartOutlet? Outlet, IReadOnlyList<FoodCartLine> Items, int ItemCount, long SubtotalMinor, bool IsReady, DateTimeOffset? ExpiresAt);

/// <summary>The cart that stands in the way, so that the customer can be asked.</summary>
/// <param name="Version">To be sent back as <see cref="AddFoodCartItem.ReplaceVersion"/> if the customer agrees.</param>
/// <param name="OutletId">Of the cart, not of the request.</param>
/// <param name="OutletName">The same.</param>
/// <param name="ItemCount">Units that would be lost.</param>
/// <param name="IsExpired">Whether the cart has expired.</param>
public sealed record FoodCartConflict(long Version, Guid OutletId, string OutletName, int ItemCount, bool IsExpired);

/// <summary>A refusal. Nothing was changed, except possibly with <see cref="OutcomeUnknown"/>.</summary>
public sealed class FoodCartException(string code, int status, string message, FoodCartConflict? conflict = null) : Exception(message)
{
    public const string InvalidQuantity = "food_cart_quantity_invalid";
    public const string LimitReached = "food_cart_limit_reached";
    public const string OutletConflict = "food_cart_outlet_conflict";
    public const string Expired = "food_cart_expired";
    public const string ItemNotFound = "food_cart_item_not_found";
    public const string OutletNotFound = "outlet_not_found";
    public const string OutletNotOrderable = "outlet_not_orderable";
    public const string OutletClosed = "outlet_closed";
    public const string OutletNotTakingOrders = "outlet_not_taking_orders";
    public const string Busy = "food_cart_busy";
    public const string OutcomeUnknown = "food_cart_outcome_unknown";

    public string Code { get; } = code;
    public int Status { get; } = status;
    /// <summary>With <see cref="OutletConflict"/> and <see cref="Expired"/>.</summary>
    public FoodCartConflict? Conflict { get; } = conflict;
}

/// <summary>
/// The food cart of one customer. The customer always comes from the verified token. Every answer is made from the database at that moment, never from the copies
/// of the catalogue.
/// </summary>
/// <exception cref="FoodCartException">The request cannot be done.</exception>
public interface IFoodCartService
{
    /// <summary>Changes nothing, not even the time at which the cart expires.</summary>
    Task<FoodCartView> GetAsync(Guid customerId, CancellationToken cancellationToken = default);
    /// <summary>The same dish with the same choices joins its line.</summary>
    Task<FoodCartView> AddAsync(Guid customerId, AddFoodCartItem request, CancellationToken cancellationToken = default);
    /// <summary>Fewer units are always possible; more only if the dish could be added now.</summary>
    Task<FoodCartView> SetQuantityAsync(Guid customerId, Guid lineId, int quantity, CancellationToken cancellationToken = default);
    Task<FoodCartView> RemoveAsync(Guid customerId, Guid lineId, CancellationToken cancellationToken = default);
    /// <summary>Also an expired cart. Emptying an empty one changes nothing.</summary>
    Task<FoodCartView> ClearAsync(Guid customerId, CancellationToken cancellationToken = default);
}
