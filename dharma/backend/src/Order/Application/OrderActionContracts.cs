using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Dharma.Order.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Order.Application;

/// <summary>The order actions of doc 28 §20. Cancelling, dispatching and expiring also settle the reserved stock (doc 28-B §8).</summary>
public enum OrderAction
{
    Confirm = 1,
    StartProcessing = 2,
    MarkReady = 3,
    Cancel = 4,
    Dispatch = 5,
    /// <summary>Only by the system: an order that was not confirmed in time, or whose shop is inactive.</summary>
    Expire = 6,
    /// <summary>The parcel was handed over. It changes no stock and says nothing about payment.</summary>
    Deliver = 7
}

/// <summary>Who performed an order action. Stored by name in <c>order_action_requests.ActorType</c>.</summary>
public enum OrderActorType
{
    Admin = 1,
    Partner = 2,
    Customer = 3,
    System = 4
}

/// <summary>Spelled out, so that renaming an enum member can never change a stored value or hash.</summary>
public static class OrderActionCodes
{
    public static string Of(OrderAction action) => action switch
    {
        OrderAction.Confirm => "confirm",
        OrderAction.StartProcessing => "start_processing",
        OrderAction.MarkReady => "ready",
        OrderAction.Cancel => "cancel",
        OrderAction.Dispatch => "dispatch",
        OrderAction.Expire => "expire",
        OrderAction.Deliver => "deliver",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown order action.")
    };

    public static OrderAction Parse(string code) => code switch
    {
        "confirm" => OrderAction.Confirm,
        "start_processing" => OrderAction.StartProcessing,
        "ready" => OrderAction.MarkReady,
        "cancel" => OrderAction.Cancel,
        "dispatch" => OrderAction.Dispatch,
        "expire" => OrderAction.Expire,
        "deliver" => OrderAction.Deliver,
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "Unknown order action code.")
    };

    /// <summary>The status an action leads to.</summary>
    public static OrderStatus TargetOf(OrderAction action) => action switch
    {
        OrderAction.Confirm => OrderStatus.Confirmed,
        OrderAction.StartProcessing => OrderStatus.Processing,
        OrderAction.MarkReady => OrderStatus.ReadyForDelivery,
        OrderAction.Cancel or OrderAction.Expire => OrderStatus.Cancelled,
        OrderAction.Dispatch => OrderStatus.OutForDelivery,
        OrderAction.Deliver => OrderStatus.Delivered,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown order action.")
    };

    /// <summary>The audit action code of a staff action (doc 28 §10.4). The system's expiry has none: it is not audited (doc 28-B §10.2).</summary>
    public static string AuditActionOf(OrderAction action) => action switch
    {
        OrderAction.Confirm => "order.confirm",
        OrderAction.StartProcessing => "order.process",
        OrderAction.MarkReady => "order.ready",
        OrderAction.Cancel => "order.cancel",
        OrderAction.Dispatch => "order.dispatch",
        OrderAction.Deliver => "order.deliver",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown order action.")
    };

    /// <summary>The <c>actor</c> of the status history.</summary>
    public static string HistoryActorOf(OrderActorType actorType) => actorType switch
    {
        OrderActorType.Admin => "admin",
        OrderActorType.Partner => "partner",
        OrderActorType.Customer => "customer",
        OrderActorType.System => "system",
        _ => throw new ArgumentOutOfRangeException(nameof(actorType), actorType, "Unknown actor type.")
    };
}

/// <summary>
/// Who asks for an order action, and through which route. An administrator reaches every shop; a shop owner only the shop of
/// the route; a customer only their own orders.
/// </summary>
public sealed record OrderActionAccess
{
    private OrderActionAccess(AuditActor actor, OrderActorType actorType, Guid? routeShopId)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.UserId == Guid.Empty) throw new ArgumentException("An order action needs a signed-in user.", nameof(actor));
        Actor = actor;
        ActorType = actorType;
        RouteShopId = routeShopId;
    }

    public AuditActor Actor { get; }
    public OrderActorType ActorType { get; }
    /// <summary>The shop of the route, for shop owners. Administrators and customers name no shop.</summary>
    public Guid? RouteShopId { get; }
    public bool IsStaff => ActorType is OrderActorType.Admin or OrderActorType.Partner;

    public static OrderActionAccess Administrator(AuditActor actor) => new(actor, OrderActorType.Admin, null);

    public static OrderActionAccess ShopOwner(AuditActor actor, Guid shopId) => new(actor, OrderActorType.Partner, shopId);

    public static OrderActionAccess Customer(AuditActor actor) => new(actor, OrderActorType.Customer, null);
}

/// <summary>A refused or failed order action, with the API code and status. <see cref="Audited"/> refusals are recorded as <c>Denied</c> for staff.</summary>
public sealed class OrderActionException(string code, int status, string message, bool audited = false, string? auditReason = null,
    IReadOnlyDictionary<string, string[]>? errors = null) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
    public bool Audited { get; } = audited;
    /// <summary>The audit reason; the code when not given.</summary>
    public string AuditReason { get; } = auditReason ?? code;
    public IReadOnlyDictionary<string, string[]>? Errors { get; } = errors;
}

/// <summary>A staff cancellation. Fields are validated by the service.</summary>
public sealed record OrderCancellationInput(string? Reason, string? Note);

/// <summary>
/// The answer of every order action, on both APIs. It is built only from the recorded action, so a repeated request gets exactly
/// the same body as the first, also after later changes of the order (doc 28 §20.4).
/// </summary>
public sealed record OrderActionDto(
    Guid OrderId,
    string OrderNumber,
    Guid ShopId,
    string Action,
    OrderStatus FromStatus,
    OrderStatus Status,
    bool Changed,
    string Version,
    DateTimeOffset OccurredAtUtc);

/// <summary>
/// One order as staff see it (doc 28 §20.1). <see cref="Delivery"/> is the customer's contact data: for administrators, and for the owner of the
/// order's shop (approved 2026-12-21). It belongs in no list, log or error message.
/// </summary>
public sealed record StaffOrderDto(
    Guid Id,
    string OrderNumber,
    Guid ShopId,
    OrderStatus Status,
    string Version,
    decimal Subtotal,
    decimal Total,
    string Currency,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<StaffOrderItemDto> Items,
    IReadOnlyList<StaffOrderHistoryDto> History,
    string ShopName,
    decimal TaxAmount,
    decimal DiscountAmount,
    decimal DeliveryCharge,
    DateTimeOffset? ConfirmBeforeUtc,
    StaffOrderDeliveryDto? Delivery);

/// <summary>Who receives the order, and where: the copy that was stored when it was placed, not the customer's account or current addresses.</summary>
public sealed record StaffOrderDeliveryDto(
    string ContactName,
    string ContactPhone,
    string AddressLine1,
    string? AddressLine2,
    string City,
    string State,
    string PostalCode,
    string Country)
{
    /// <summary>Without its values, so that a logged object never shows them. The same goes for <see cref="StaffOrderDto"/>, which prints this.</summary>
    public override string ToString() => nameof(StaffOrderDeliveryDto);
}

public sealed record StaffOrderItemDto(Guid ProductId, string ProductName, string Sku, int Quantity, decimal UnitPrice, decimal LineTotal);

public sealed record StaffOrderHistoryDto(OrderStatus? FromStatus, OrderStatus ToStatus, string Actor, string? Reason, DateTimeOffset OccurredAtUtc);

/// <summary>The version of an order as sent in <c>ETag</c> and <c>If-Match</c>: <c>o</c> followed by <c>orders.Version</c>.</summary>
public static class OrderVersion
{
    public static string Of(long version) => "o" + version.ToString(CultureInfo.InvariantCulture);

    public static bool Matches(string? ifMatch, long version) =>
        string.Equals(EntityVersion.FromIfMatch(ifMatch), Of(version), StringComparison.Ordinal);
}

/// <summary>
/// The stored form of a client's <c>Idempotency-Key</c> for an order action. Same rules as decision T12 for stock (doc 28 §13.2): a
/// hash of the user, the operation and the key, so one person's key can never return another person's result, and the role is not
/// part of it. The operation code starts with <c>order_</c>, which no inventory operation uses. Stored keys live as long as the
/// orders: never change this calculation.
/// </summary>
public static class OrderActionRequestKey
{
    public const int ClientKeyMaxLength = 100;
    public const string ClientPrefix = "client:";
    /// <summary>The expiry of an order whose deadline passed, by a late confirmation or the worker. Unique per order, so an order expires once.</summary>
    public const string SystemExpire = "system:expire";
    /// <summary>The expiry of an order because its shop is inactive, by the worker only.</summary>
    public const string SystemShopInactive = "system:shop-inactive";

    /// <summary>1 to 100 visible ASCII characters, without spaces and commas.</summary>
    public static bool IsValidClientKey(string? clientKey) =>
        clientKey is { Length: >= 1 and <= ClientKeyMaxLength } && clientKey.All(character => character is > ' ' and <= '~' and not ',');

    public static string Of(Guid userId, OrderAction action, string clientKey)
    {
        if (userId == Guid.Empty) throw new ArgumentException("A request belongs to a signed-in user.", nameof(userId));
        if (action == OrderAction.Expire) throw new ArgumentException("Only the system expires orders, with a key of its own.", nameof(action));
        if (!IsValidClientKey(clientKey)) throw new ArgumentException("The key was not validated.", nameof(clientKey));
        return ClientPrefix + OrderHash.Of($"{userId:N}|order_{OrderActionCodes.Of(action)}|{clientKey}");
    }
}

/// <summary>
/// Tells whether a repeated key came with the same request: the operation, the order and the submitted fields, trimmed, blank as
/// absent. <c>If-Match</c> is not part of it. A permanent contract, like the key.
/// </summary>
public static class OrderActionFingerprint
{
    public static string Of(OrderAction action, Guid orderId, string? reason = null, string? note = null)
    {
        var text = new StringBuilder($"order_{OrderActionCodes.Of(action)}|{orderId:N}");
        foreach (var (name, value) in new[] { ("reason", reason), ("note", note) })
        {
            var trimmed = value?.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;
            text.Append(CultureInfo.InvariantCulture, $"|{name}={trimmed.Length}:{trimmed}");
        }
        return OrderHash.Of(text.ToString());
    }
}

internal static class OrderHash
{
    /// <summary>SHA-256 as 64 lower-case hexadecimal digits.</summary>
    public static string Of(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}

/// <summary>Staff cancellation reasons (doc 28 §10.4) and field limits.</summary>
public static class OrderCancellationRules
{
    public const int NoteMaxLength = 500;
    public const string CustomerRequest = "customer_request";
    public const string Other = "other";
    /// <summary>The reason of the system's expiry. Staff cannot choose it.</summary>
    public const string ReservationExpired = "reservation_expired";
    /// <summary>The reason when the system closes a pending order of an inactive shop. Staff cannot choose it.</summary>
    public const string ShopInactive = "shop_inactive";

    public static readonly IReadOnlySet<string> Reasons =
        new HashSet<string>(StringComparer.Ordinal) { CustomerRequest, "out_of_stock", "address_not_served", "suspected_abuse", Other };
}
