using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

// Food orders for the outlet that prepares them, and for administrators (doc 38). Customers never receive one of these types.

/// <param name="Name">Null if the account of a takeaway customer has no name.</param>
/// <param name="Address">For delivery only.</param>
public sealed record PartnerOrderCustomer(string? Name, string Phone, FoodOrderAddress? Address);

/// <param name="Method"><c>cod</c> or <c>online</c>.</param>
/// <param name="Status">Where the money stands (doc 35 §4). Cash stays <c>pending</c>, because nobody records it.</param>
/// <param name="InReview">Dharma looks at the money.</param>
public sealed record PartnerOrderPayment(string Method, string Status, bool InReview, long ItemsMinor, long DeliveryFeeMinor, FoodTaxes Taxes, long TotalMinor);

/// <param name="UnitPriceMinor">With add-ons. Null for kitchen staff, like the total.</param>
public sealed record PartnerOrderLine(string Name, string? SizeName, int Quantity, IReadOnlyList<PartnerOrderAddOn> AddOns, long? UnitPriceMinor, long? LineTotalMinor);

/// <param name="GroupName">What the customer chose it from.</param>
public sealed record PartnerOrderAddOn(string Name, string GroupName);

/// <param name="Actor"><c>customer</c>, <c>partner</c> or <c>system</c>.</param>
/// <param name="ActorUserId">For administrators only.</param>
/// <param name="Reason">A code. Null for kitchen staff, like the note.</param>
public sealed record PartnerOrderEvent(string Status, DateTimeOffset At, string Actor, Guid? ActorUserId, string? Reason, string? Note);

/// <summary>One order with everything that the caller may see.</summary>
/// <param name="AcceptBefore">Until when it must be accepted. Null once that is settled.</param>
/// <param name="EndReason">Why it ended without being completed.</param>
/// <param name="Customer">Null for kitchen staff, and 24 hours after the end of the order.</param>
/// <param name="Payment">Null for kitchen staff.</param>
/// <param name="CollectionInstructions">What the customer was told about picking up.</param>
/// <param name="Steps">What the caller may do now, as codes. The server checks again.</param>
/// <param name="AsOf">The clock of the server.</param>
public sealed record PartnerFoodOrder(
    Guid Id, string Reference, Guid BusinessId, Guid OutletId, string OutletName, string Status, string Fulfilment, DateTimeOffset ReceivedAt, DateTimeOffset? AcceptBefore, DateTimeOffset? EndedAt, string? EndReason,
    IReadOnlyList<PartnerOrderLine> Items, int ItemCount, PartnerOrderCustomer? Customer, PartnerOrderPayment? Payment, string? CollectionInstructions, IReadOnlyList<PartnerOrderEvent> Events,
    IReadOnlyList<string> Steps, DateTimeOffset AsOf, string Version);

/// <param name="CustomerName">Null for kitchen staff and administrators, and 24 hours after the end.</param>
/// <param name="PaymentMethod">Null for kitchen staff, like everything about money.</param>
public sealed record PartnerFoodOrderSummary(
    Guid Id, string Reference, Guid BusinessId, Guid OutletId, string OutletName, string Status, string Fulfilment, DateTimeOffset ReceivedAt, DateTimeOffset? AcceptBefore, DateTimeOffset? EndedAt, string? EndReason,
    int ItemCount, string? CustomerName, string? PaymentMethod, string? PaymentStatus, bool? PaymentInReview, long? TotalMinor);

/// <param name="Counts">Orders in each state for the same filters, without the filter of the state.</param>
/// <param name="AsOf">The clock of the server, for the time that is left.</param>
public sealed record PartnerFoodOrderPage(IReadOnlyList<PartnerFoodOrderSummary> Items, IReadOnlyDictionary<string, int> Counts, int Page, int PageSize, int TotalCount, DateTimeOffset AsOf);

/// <summary>A card for the kitchen. It holds no customer, no price and no payment for any role.</summary>
public sealed record KitchenOrder(Guid Id, string Reference, string Status, string Fulfilment, DateTimeOffset ReceivedAt, DateTimeOffset? AcceptBefore, IReadOnlyList<PartnerOrderLine> Items, int ItemCount, IReadOnlyList<string> Steps, string Version);

/// <param name="IsComplete">False if the outlet has more open orders than one board shows.</param>
public sealed record KitchenBoard(Guid OutletId, string OutletName, IReadOnlyList<KitchenOrder> Orders, bool IsComplete, DateTimeOffset AsOf)
{
    public const int MaxOrders = 100;
}

/// <summary>What a list of orders shows. Everything is checked when it is created.</summary>
public sealed record FoodOrderQuery
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    private FoodOrderQuery() { }

    public Guid? OutletId { get; private init; }
    public IReadOnlyList<FoodOrderStatus> Statuses { get; private init; } = [];
    public FulfilmentType? Fulfilment { get; private init; }
    public FoodPaymentMethod? Method { get; private init; }
    public string? Reference { get; private init; }
    public DateTimeOffset? From { get; private init; }
    public DateTimeOffset? To { get; private init; }
    public int Page { get; private init; }
    public int PageSize { get; private init; }

    /// <param name="outletId">Null for every outlet that the caller reaches.</param>
    /// <param name="status">Codes, separated by commas.</param>
    /// <param name="fulfilment"><c>delivery</c> or <c>takeaway</c>.</param>
    /// <param name="paymentMethod"><c>cod</c> or <c>online</c>.</param>
    /// <param name="reference">Or its beginning, with or without <c>FOOD-</c>.</param>
    /// <param name="from">Received at this moment or later.</param>
    /// <param name="to">Received before.</param>
    /// <param name="page">From 1 on.</param>
    /// <param name="pageSize">1 to 100.</param>
    public static FoodOrderQuery Create(Guid? outletId = null, string? status = null, string? fulfilment = null, string? paymentMethod = null, string? reference = null, DateTimeOffset? from = null, DateTimeOffset? to = null,
        int page = 1, int pageSize = DefaultPageSize)
    {
        if (pageSize is < 1 or > MaxPageSize) throw FoodException.InvalidField("pageSize");
        if (page < 1 || !Paging.OffsetFits(page, pageSize)) throw FoodException.InvalidField("page");
        if (from >= to) throw FoodException.InvalidField("to");
        return new FoodOrderQuery
        {
            OutletId = outletId, Statuses = StatusesOf(status), Reference = ReferenceOf(reference), From = from, To = to, Page = page, PageSize = pageSize,
            Fulfilment = string.IsNullOrWhiteSpace(fulfilment) ? null : FoodCodes.Require<FulfilmentType>(fulfilment.Trim(), FoodCodes.Of, "fulfilment"),
            Method = string.IsNullOrWhiteSpace(paymentMethod) ? null : FoodCodes.Require<FoodPaymentMethod>(paymentMethod.Trim(), FoodCodes.Of, "paymentMethod")
        };
    }

    private static FoodOrderStatus[] StatusesOf(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return [];
        FoodOrderStatus[] statuses = [.. status.Split(',').Select(code => FoodCodes.Require<FoodOrderStatus>(code.Trim(), FoodCodes.Of, "status")).Distinct()];
        // Such an order has not reached the outlet.
        return statuses.Contains(FoodOrderStatus.PendingPayment) ? throw FoodException.InvalidField("status") : statuses;
    }

    private static string? ReferenceOf(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        var text = reference.Trim().ToUpperInvariant();
        if (text.StartsWith(FoodOrderReference.Prefix, StringComparison.Ordinal)) text = text[FoodOrderReference.Prefix.Length..];
        return text.Length <= FoodOrderReference.RandomLength && text.All(FoodOrderReference.Alphabet.Contains) ? FoodOrderReference.Prefix + text : throw FoodException.InvalidField("reference");
    }
}

/// <param name="Reason">Required to reject or cancel, a code of <see cref="FoodOrderEnd"/>. Nothing else has one.</param>
/// <param name="Note">Internal. Required with the reason <c>other</c>.</param>
public sealed record FoodOrderStepRequest(string? Reason = null, string? Note = null);

/// <summary>The refusals of a step, besides those of every food command.</summary>
public static class FoodOrderStepErrors
{
    public const string NotFound = "food_order_not_found";
    /// <summary>The order is in another state, or this kind of order has no such step.</summary>
    public const string NotPossible = "food_order_step_not_possible";
    /// <summary>The time to accept is over. The order has ended.</summary>
    public const string TooLate = "food_order_accept_too_late";
    public const string NotPaid = "food_order_not_paid";
    /// <summary>The business is suspended, or the outlet is not active.</summary>
    public const string OutletNotOperating = "outlet_not_operating";
}

/// <summary>The orders of an outlet for its members, who are checked again with every call, and a view of all orders for administrators.</summary>
/// <exception cref="FoodException">Refused. Nothing was changed, except that <see cref="FoodOrderStepErrors.TooLate"/> has ended the order.</exception>
public interface IFoodPartnerOrderService
{
    /// <summary>All outlets of the business for an owner, otherwise the assigned ones.</summary>
    Task<PartnerFoodOrderPage> ListAsync(Guid userId, Guid businessId, FoodOrderQuery query, CancellationToken cancellationToken = default);
    Task<PartnerFoodOrder> GetAsync(FoodCaller member, Guid outletId, Guid orderId, CancellationToken cancellationToken = default);
    Task<KitchenBoard> GetKitchenAsync(FoodCaller member, Guid outletId, CancellationToken cancellationToken = default);
    /// <summary>One step. The same step by the same person on the same version again changes nothing and answers with the order as it is.</summary>
    Task<PartnerFoodOrder> TakeStepAsync(FoodCaller member, Guid outletId, Guid orderId, FoodOrderStep orderStep, FoodOrderStepRequest request, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>For administrators, who only look.</summary>
    Task<PartnerFoodOrderPage> SearchAsync(Guid? businessId, FoodOrderQuery query, CancellationToken cancellationToken = default);
    /// <summary>For administrators. Null if there is none that has reached an outlet.</summary>
    Task<PartnerFoodOrder?> FindAsync(Guid orderId, CancellationToken cancellationToken = default);
}

/// <param name="Ended">Orders that nobody had accepted in time.</param>
public sealed record FoodOrderExpiryRun(int Ended, int Failed);

/// <summary>Ends the orders that no outlet has accepted in time. Safe to repeat, and on several servers at once.</summary>
public interface IFoodOrderExpiry
{
    Task<FoodOrderExpiryRun> RunAsync(int limit, CancellationToken cancellationToken = default);
}
