using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

/// <param name="AddOnId">Only a reference.</param>
/// <param name="Name">When the order was placed.</param>
/// <param name="GroupId">Only a reference.</param>
/// <param name="GroupName">When the order was placed.</param>
/// <param name="Price">For one unit.</param>
internal sealed record StoredFoodOrderAddOn(Guid AddOnId, string Name, Guid GroupId, string GroupName, FoodMoney Price);

/// <param name="ItemId">Only a reference.</param>
/// <param name="Name">When the order was placed.</param>
/// <param name="VariantId">Only a reference, also for a single price.</param>
/// <param name="SizeName">Null for a single price.</param>
/// <param name="Quantity">Units.</param>
/// <param name="BasePrice">Of one unit without add-ons.</param>
/// <param name="AddOns">Each once for one unit.</param>
internal sealed record StoredFoodOrderLine(Guid ItemId, string Name, Guid VariantId, string? SizeName, int Quantity, FoodMoney BasePrice, IReadOnlyList<StoredFoodOrderAddOn> AddOns)
{
    public FoodMoney AddOnsPrice => AddOns.Aggregate(FoodMoney.Zero, (sum, addOn) => sum + addOn.Price);
    public FoodMoney UnitPrice => BasePrice + AddOnsPrice;
    public FoodMoney Total => UnitPrice * Quantity;
}

/// <summary>Who has changed an order. A user is named for customers and partners only.</summary>
internal readonly record struct FoodOrderActor(string Type, Guid? UserId)
{
    public const string CustomerType = "Customer";
    public const string PartnerType = "Partner";
    public const string SystemType = "System";
    public static FoodOrderActor System => new(SystemType, null);
    public static FoodOrderActor Customer(Guid user) => new(CustomerType, user);
    public static FoodOrderActor Partner(Guid user) => new(PartnerType, user);
}

/// <param name="Reason">A code.</param>
/// <param name="Note">Only from a member of the outlet, and never for customers.</param>
internal sealed record StoredFoodOrderEvent(int Sequence, FoodOrderStatus? From, FoodOrderStatus To, FoodOrderActor Actor, string? Reason, string? Note, DateTimeOffset At);

/// <summary>An order as it is kept. After it was saved, only the states, their times and reason, and the review ever change.</summary>
internal sealed record StoredFoodOrder(
    Guid Id, string Reference, Guid CustomerId, Guid BusinessId, Guid OutletId, string OutletName, OutletKind OutletKind, Guid QuoteId, long CartVersion, FulfilmentType Fulfilment,
    FoodOrderStatus Status, FoodPaymentMethod PaymentMethod, FoodPaymentStatus PaymentStatus, IReadOnlyList<StoredFoodOrderLine> Lines, FoodMoney Items, FoodMoney AddOns, FoodMoney DeliveryFee,
    FoodTaxes Taxes, FoodMoney Total, FoodOrderContact Contact, FoodOrderAddress? Address, CatalogueAddress? CollectionAddress, string? CollectionInstructions, string IdempotencyKey, DateTimeOffset CreatedAt)
{
    /// <summary>Null for cash.</summary>
    public DateTimeOffset? PaymentDueAt { get; init; }
    public bool PaymentNeedsReview { get; init; }
    /// <summary>When it reached the outlet. Null while it waits for its payment, and for good if that never came.</summary>
    public DateTimeOffset? ReceivedAt { get; init; }
    public DateTimeOffset? AcceptBefore { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public string? EndReason { get; init; }
    public long Version { get; init; } = 1;
    /// <summary>By sequence.</summary>
    public IReadOnlyList<StoredFoodOrderEvent> History { get; init; } = [];
}

/// <summary>What the list of a customer shows of an order.</summary>
/// <param name="Units">Of all dishes.</param>
internal sealed record FoodOrderEntry(
    Guid Id, string Reference, FoodOrderStatus Status, FoodPaymentMethod PaymentMethod, FoodPaymentStatus PaymentStatus, bool PaymentNeedsReview, DateTimeOffset CreatedAt, string OutletName,
    FulfilmentType Fulfilment, int Units, long TotalMinor)
{
    public string? EndReason { get; init; }
}

/// <param name="Contact">Who receives the order.</param>
/// <param name="Address">Where.</param>
/// <param name="UpdatedAt">To tell that it is the address that was priced.</param>
internal sealed record FoodOrderDestination(FoodOrderContact Contact, FoodOrderAddress Address, DateTimeOffset UpdatedAt);

/// <summary>The tables of the food orders.</summary>
internal interface IFoodOrderStore
{
    /// <summary>Null also for an order of somebody else.</summary>
    Task<StoredFoodOrder?> FindAsync(Guid customerId, Guid orderId, CancellationToken cancellationToken);
    /// <summary>One page of this customer's orders, the newest first, and how many there are.</summary>
    Task<(IReadOnlyList<FoodOrderEntry> Orders, int Total)> ListAsync(Guid customerId, int skip, int take, CancellationToken cancellationToken);
    /// <summary>The order that this customer placed with exactly this key. Conclusive only while the customer's cart is locked.</summary>
    Task<StoredFoodOrder?> FindByKeyAsync(Guid customerId, string key, CancellationToken cancellationToken);
    /// <summary>Null also for an address of somebody else.</summary>
    Task<FoodOrderDestination?> FindDestinationAsync(Guid customerId, Guid addressId, CancellationToken cancellationToken);
    /// <summary>Name and verified phone number of the account, for an order without an address.</summary>
    Task<FoodOrderContact> GetAccountContactAsync(Guid customerId, CancellationToken cancellationToken);
    /// <summary>The order with its lines, contact and first event. The caller's transaction saves all of it or nothing.</summary>
    void Stage(StoredFoodOrder order, string correlationId);
    /// <summary>What a payment needs of any order. The caller checks whose it is.</summary>
    Task<FoodOrderPayment?> FindPaymentAsync(Guid orderId, CancellationToken cancellationToken);
    /// <summary>Orders whose time to be looked at has come, the oldest first.</summary>
    Task<IReadOnlyList<Guid>> FindPaymentsDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);
    /// <summary>The same with a lock. It must be the first thing that the transaction reads.</summary>
    Task<FoodOrderPayment?> LockPaymentAsync(Guid orderId, CancellationToken cancellationToken);
    /// <summary>The states of the locked order. A change of <c>Status</c> is recorded as an event with this reason.</summary>
    Task StagePaymentAsync(FoodOrderPayment order, string? reason, string correlationId, DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>What an order works with, all in one transaction.</summary>
/// <param name="Cart">Cart, quote, and what the price is made of.</param>
/// <param name="Partners">For the locks on business and outlet.</param>
/// <param name="Members">For the lock on the customer's account.</param>
/// <param name="Placed">The food orders.</param>
/// <param name="Received">The same orders after they have reached the outlet.</param>
internal sealed record FoodOrderUnit(FoodCartUnit Cart, IFoodStore Partners, IPartnerMembers Members, IFoodOrderStore Placed, IFoodPartnerOrderStore Received);
