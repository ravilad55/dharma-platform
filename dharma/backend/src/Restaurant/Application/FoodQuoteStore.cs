using Dharma.Restaurant.Domain;

namespace Dharma.Restaurant.Application;

/// <summary>What the server remembers of a quote. Dishes and names are not stored: the fingerprint tells whether anything of them has changed.</summary>
/// <param name="QuoteId">New with every quote.</param>
/// <param name="OutletId">Of the cart.</param>
/// <param name="CartVersion">Of the cart when it was priced.</param>
/// <param name="Fulfilment">Delivery or takeaway.</param>
/// <param name="AddressId">For delivery only.</param>
/// <param name="Items">All dishes.</param>
/// <param name="DeliveryFee">Zero for takeaway.</param>
/// <param name="AddedTax">On top of the prices.</param>
/// <param name="Total">The sum of the three.</param>
/// <param name="PreviousTotal">Of an earlier quote, if it was another one.</param>
/// <param name="NeedsConfirmation">Whether the customer must agree before an order.</param>
/// <param name="ConfirmedAt">When the customer agreed.</param>
/// <param name="Fingerprint">Of everything that the customer saw and that makes the price.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="ExpiresAt">Not included.</param>
/// <param name="ConsumedAt">When an order was placed with it (doc 34). Such a quote is over.</param>
internal sealed record StoredFoodQuote(
    Guid QuoteId, Guid OutletId, long CartVersion, FulfilmentType Fulfilment, Guid? AddressId, FoodMoney Items, FoodMoney DeliveryFee, FoodMoney AddedTax, FoodMoney Total,
    FoodMoney? PreviousTotal, bool NeedsConfirmation, DateTimeOffset? ConfirmedAt, string Fingerprint, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? ConsumedAt);

/// <summary>One quote for each customer, the last one. Whoever stages one holds the lock on the customer's cart.</summary>
internal interface IFoodQuoteStore
{
    Task<StoredFoodQuote?> FindAsync(Guid customerId, CancellationToken cancellationToken);
    /// <summary>In place of the customer's last quote.</summary>
    Task StageAsync(Guid customerId, StoredFoodQuote quote, CancellationToken cancellationToken);
}

/// <param name="Id">The address.</param>
/// <param name="PostalCode">As the customer typed it.</param>
/// <param name="Country">Two letters.</param>
/// <param name="UpdatedAt">Another value means another address.</param>
internal sealed record FoodDeliveryAddress(Guid Id, string PostalCode, string Country, DateTimeOffset UpdatedAt);

/// <summary>The little that the checkout needs to know about a customer. No name, no phone number, no street.</summary>
internal interface IFoodCustomerReader
{
    Task<bool> IsActiveAsync(Guid customerId, CancellationToken cancellationToken);
    /// <summary>Null also for an address of somebody else.</summary>
    Task<FoodDeliveryAddress?> FindAddressAsync(Guid customerId, Guid addressId, CancellationToken cancellationToken);
}
