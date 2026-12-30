using Dharma.Restaurant.Domain;

namespace Dharma.Restaurant.Application;

/// <summary>The part of an order that a payment works with. Only <c>Status</c> and what follows it change.</summary>
/// <param name="DueAt">Null for cash.</param>
/// <param name="NextCheckAt">When the worker looks at it. Null: never again.</param>
/// <param name="NeedsReview">Whether somebody must look at the money.</param>
internal sealed record FoodOrderPayment(
    Guid OrderId, string Reference, Guid CustomerId, Guid BusinessId, Guid OutletId, FulfilmentType Fulfilment, FoodPaymentMethod Method, FoodMoney Total, DateTimeOffset? DueAt,
    FoodOrderStatus Status, FoodPaymentStatus PaymentStatus, DateTimeOffset? NextCheckAt, bool NeedsReview)
{
    /// <summary>Set together with the payment that passes the order to the outlet.</summary>
    public DateTimeOffset? AcceptBefore { get; init; }
}

/// <summary>What was paid, as the provider says. It is kept also if it is not what was asked for.</summary>
internal sealed record FoodPaymentReceipt(string GatewayPaymentId, long AmountMinor, string Currency, DateTimeOffset PaidAt);

/// <param name="Number">1 for the first of an order.</param>
/// <param name="Provider">Its code.</param>
/// <param name="Amount">What was asked for.</param>
/// <param name="GatewayOrderId">Null until the provider has answered.</param>
/// <param name="Receipt">Exactly if money has arrived.</param>
/// <param name="Review">A value of <see cref="FoodPaymentReview"/>.</param>
/// <param name="CheckedAt">When the provider was asked last.</param>
internal sealed record FoodPaymentAttempt(
    Guid Id, Guid OrderId, int Number, string Provider, FoodPaymentStatus Status, FoodMoney Amount, string? GatewayOrderId, string? FailureCode, FoodPaymentReceipt? Receipt, string? Review,
    DateTimeOffset? CheckedAt, DateTimeOffset CreatedAt);

/// <summary>Who or what has caused a change.</summary>
internal enum FoodPaymentSource { Customer = 1, Provider = 2, System = 3 }

/// <param name="PayloadHash">SHA-256 of the body. The body itself can contain personal data and is not kept.</param>
internal sealed record FoodPaymentNotification(string Provider, string EventId, string Kind, Guid? AttemptId, string PayloadHash, DateTimeOffset? OccurredAt, DateTimeOffset ReceivedAt);

/// <summary>The tables of the payments. Whoever stages something about an attempt holds the lock on its order.</summary>
internal interface IFoodPaymentStore
{
    /// <summary>By number.</summary>
    Task<IReadOnlyList<FoodPaymentAttempt>> ListAsync(Guid orderId, CancellationToken cancellationToken);
    /// <summary>By our reference, otherwise by that of the provider.</summary>
    Task<(Guid AttemptId, Guid OrderId)?> FindAsync(string provider, Guid? attemptId, string? gatewayOrderId, CancellationToken cancellationToken);
    /// <summary>A new or a changed attempt. A change of its status is recorded as an event.</summary>
    Task StageAsync(FoodPaymentAttempt attempt, FoodPaymentSource source, string correlationId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> HasNotificationAsync(string provider, string eventId, CancellationToken cancellationToken);
    /// <summary>The database refuses a second one with the same event id.</summary>
    void Stage(FoodPaymentNotification notification);
}

/// <summary>What a payment works with, all in one transaction.</summary>
internal sealed record FoodPaymentUnit(FoodOrderUnit Order, IFoodPaymentStore Payments);
