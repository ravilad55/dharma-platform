using Dharma.Restaurant.Domain;

namespace Dharma.Restaurant.Application;

/// <param name="Id">The line.</param>
/// <param name="ItemId">The dish.</param>
/// <param name="ItemName">Also if the dish was deleted.</param>
/// <param name="VariantId">The size or the single price.</param>
/// <param name="VariantName">Null for a single price.</param>
/// <param name="AddOns">By name, also deleted ones.</param>
/// <param name="Quantity">Units.</param>
/// <param name="AddedPrice">Of one unit when the line was added.</param>
internal sealed record StoredFoodCartLine(
    Guid Id, Guid ItemId, string ItemName, Guid VariantId, string? VariantName, IReadOnlyList<FoodCartAddOn> AddOns, int Quantity, FoodMoney AddedPrice)
{
    public IReadOnlyCollection<Guid> AddOnIds => [.. AddOns.Select(addOn => addOn.Id)];
}

/// <param name="OutletId">Null if and only if there are no lines.</param>
/// <param name="OutletName">Also of an outlet that is no longer public.</param>
/// <param name="Version">Grows with every change.</param>
/// <param name="LastActivityAt">The last change by the customer.</param>
/// <param name="Lines">In the order in which they were added.</param>
internal sealed record StoredFoodCart(Guid? OutletId, string? OutletName, long Version, DateTimeOffset LastActivityAt, IReadOnlyList<StoredFoodCartLine> Lines)
{
    public int ItemCount => Lines.Sum(line => line.Quantity);
}

/// <summary>
/// The tables of the food cart. Every method works on the cart of one customer inside the transaction of <see cref="IFoodCartTransactions"/>. What is staged is
/// saved by that transaction, all or nothing.
/// </summary>
internal interface IFoodCartStore
{
    /// <summary>Without a lock. Null if the customer never had a cart.</summary>
    Task<StoredFoodCart?> FindAsync(Guid customerId, CancellationToken cancellationToken);
    /// <summary>Locks the row of the customer's cart first. All staging methods work on this cart. Null, and nothing is locked, if there is none.</summary>
    Task<StoredFoodCart?> LockAsync(Guid customerId, CancellationToken cancellationToken);
    /// <summary>If another request was first, the unique index on the customer refuses this one and the transaction is repeated.</summary>
    void StageNewCart(Guid customerId, Guid outletId, DateTimeOffset now);
    void StageLine(Guid itemId, Guid variantId, IReadOnlyCollection<Guid> addOnIds, int quantity, FoodMoney unitPrice, DateTimeOffset now);
    void StageQuantity(Guid lineId, int quantity, DateTimeOffset now);
    /// <summary>With the last line, the cart loses its outlet.</summary>
    void StageRemoval(Guid lineId, DateTimeOffset now);
    /// <summary>Removes every line. The cart then belongs to <paramref name="outletId"/>, or to none.</summary>
    void StageReset(Guid? outletId, DateTimeOffset now);
}

/// <summary>Reads one outlet from the database at this moment. The list that the public catalogue uses may be 30 seconds old.</summary>
internal interface IFoodOutletReader
{
    /// <summary>Null unless it is in operation with a verified licence and a published menu. Whether the licence is still valid is decided by the caller.</summary>
    Task<CatalogueOutletSource?> FindInTransactionAsync(Guid outletId, CancellationToken cancellationToken);
    /// <summary>Minimum order, fee, collection instructions and cash of any outlet.</summary>
    Task<FoodOrderTerms> FindTermsInTransactionAsync(Guid outletId, CancellationToken cancellationToken);
    /// <summary>The outlets that deliver to this PIN code, whether they offer delivery now or not.</summary>
    Task<IReadOnlySet<Guid>> ReadServingAsync(string postalCode, CancellationToken cancellationToken);
}

/// <summary>What the cart and the checkout read, all in one transaction.</summary>
internal sealed record FoodCartUnit(IFoodCartStore Store, IFoodOutletReader Outlets, IFoodMenuStore Menus, IFoodCustomerReader Customers, IFoodQuoteStore Quotes);

/// <summary>Each call gets a database context of its own, so nothing that a refused operation staged can be saved later.</summary>
internal interface IFoodCartTransactions
{
    /// <summary>Everything as of one moment. It takes no locks and saves nothing.</summary>
    Task<T> ReadAsync<T>(Func<FoodCartUnit, CancellationToken, Task<T>> work, CancellationToken cancellationToken);
    /// <summary>A lost race is repeated from the beginning, so <paramref name="work"/> can run more than once.</summary>
    /// <exception cref="FoodCartException">Too many races were lost, or the database did not confirm the commit.</exception>
    Task ChangeAsync(Func<IFoodCartStore, CancellationToken, Task> work, CancellationToken cancellationToken);
    /// <summary>The same for the quote. <paramref name="work"/> locks the cart first, so that cart and quote of a customer never change at the same time.</summary>
    /// <exception cref="FoodCartException">As above.</exception>
    Task<T> CheckoutAsync<T>(Func<IFoodCartStore, IFoodQuoteStore, CancellationToken, Task<T>> work, CancellationToken cancellationToken);
    /// <summary>The same for an order (doc 34 §4). <paramref name="work"/> locks the cart first, then business, account and outlet.</summary>
    /// <exception cref="FoodCartException">As above, with the codes of <see cref="FoodOrderErrors"/>.</exception>
    Task<T> OrderAsync<T>(Func<FoodOrderUnit, CancellationToken, Task<T>> work, CancellationToken cancellationToken);
    /// <summary>The same for a payment (doc 35 §5). <paramref name="work"/> locks the order first, then business, account and outlet. The provider is never called inside.</summary>
    /// <exception cref="FoodCartException">As above, with the codes of <see cref="FoodPaymentErrors"/>.</exception>
    Task<T> PayAsync<T>(Func<FoodPaymentUnit, CancellationToken, Task<T>> work, CancellationToken cancellationToken);
}
