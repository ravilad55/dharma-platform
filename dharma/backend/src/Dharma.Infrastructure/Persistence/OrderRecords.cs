using Dharma.Order.Domain;

namespace Dharma.Infrastructure.Persistence;

public sealed class OrderRecord
{
    public Guid Id { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public Guid CustomerId { get; set; }
    public Guid ShopId { get; set; }
    public OrderStatus Status { get; set; }
    public string Currency { get; set; } = "INR";
    public decimal Subtotal { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal DeliveryFee { get; set; }
    public decimal TotalAmount { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    /// <summary>
    /// Concurrency version (doc 28 §20.2): 1 for a new order, +1 on every saved status change. The concurrency token, and sent as
    /// <c>"o{Version}"</c> in <c>ETag</c> and <c>If-Match</c>.
    /// </summary>
    public long Version { get; set; } = 1;
    /// <summary>
    /// When an unconfirmed order loses its reserved stock (doc 28-B §6.1). Only a <c>Pending</c> order has one. Null for every order from
    /// before reservations existed: no deadline is ever made up for them.
    /// </summary>
    public DateTimeOffset? ReservationExpiresAtUtc { get; set; }
}

/// <summary>
/// One accepted order action (doc 28 §20.2, §20.4): the request key and fingerprint that make a repetition return the same outcome,
/// and the outcome itself. Nothing updates or deletes these rows.
/// </summary>
public sealed class OrderActionRequestRecord
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    /// <summary><c>confirm</c>, <c>start_processing</c>, <c>ready</c>, <c>dispatch</c>, <c>cancel</c>, or <c>expire</c> (only by the system).</summary>
    public string Operation { get; set; } = string.Empty;
    public string RequestKey { get; set; } = string.Empty;
    public string RequestFingerprint { get; set; } = string.Empty;
    /// <summary><c>Admin</c>, <c>Partner</c>, <c>Customer</c> or <c>System</c>.</summary>
    public string ActorType { get; set; } = string.Empty;
    public Guid? ActorUserId { get; set; }
    public OrderStatus FromStatus { get; set; }
    public OrderStatus ToStatus { get; set; }
    public long ResultVersion { get; set; }
    /// <summary>The history row this action wrote; null exactly when the status did not change.</summary>
    public Guid? StatusHistoryId { get; set; }
    public string? ReasonCode { get; set; }
    public string? Note { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public DateTimeOffset OccurredAtUtc { get; set; }
}

public sealed class OrderItemRecord
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public Guid ProductId { get; set; }
    public string ProductNameSnapshot { get; set; } = string.Empty;
    public string SkuSnapshot { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal LineTotal { get; set; }
    public string Currency { get; set; } = "INR";
}

public sealed class OrderAddressRecord
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public string ContactName { get; set; } = string.Empty;
    public string ContactPhone { get; set; } = string.Empty;
    public string AddressLine1 { get; set; } = string.Empty;
    public string? AddressLine2 { get; set; }
    public string City { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string PostalCode { get; set; } = string.Empty;
    public string Country { get; set; } = "IN";
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
}

public sealed class OrderStatusHistoryRecord
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public OrderStatus? FromStatus { get; set; }
    public OrderStatus ToStatus { get; set; }
    public string Actor { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}