using System.Data;
using System.Globalization;
using Dharma.Order.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OrderAggregate = Dharma.Order.Domain.Order;

namespace Dharma.Order.Application;

/// <summary>The order actions of doc 28 §20 and 28-B §8, for staff on the Admin API and for customers on the customer API.</summary>
public interface IOrderActionService
{
    /// <summary>
    /// <c>Pending</c> → <c>Confirmed</c>. Staff only; the shop must be active (B9) and the stock reserved. After the deadline it cancels the
    /// order and releases the stock instead, and answers <c>order_expired</c> once that is saved (doc 28-B §8.1).
    /// </summary>
    Task<OrderActionDto> ConfirmAsync(OrderActionAccess access, Guid orderId, string? ifMatch, string? idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary><c>Confirmed</c> → <c>Processing</c>. Staff only.</summary>
    Task<OrderActionDto> StartProcessingAsync(OrderActionAccess access, Guid orderId, string? ifMatch, string? idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary><c>Processing</c> → <c>ReadyForDelivery</c>. Staff only.</summary>
    Task<OrderActionDto> MarkReadyAsync(OrderActionAccess access, Guid orderId, string? ifMatch, string? idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// <c>ReadyForDelivery</c> → <c>OutForDelivery</c>. Staff only; always the whole order. Takes the reserved units off the stock. Unlike the
    /// other actions, a second dispatch with another key is refused (doc 28-B D3).
    /// </summary>
    Task<OrderActionDto> DispatchAsync(OrderActionAccess access, Guid orderId, string? ifMatch, string? idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// <c>OutForDelivery</c> → <c>Delivered</c>, for good. Staff only. It says that the parcel was handed over, and nothing about payment. No stock
    /// is read or changed: dispatching has settled it (doc 28 §20.8).
    /// </summary>
    Task<OrderActionDto> DeliverAsync(OrderActionAccess access, Guid orderId, string? ifMatch, string? idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>Staff: from <c>Pending</c> up to <c>ReadyForDelivery</c> (T9), with a reason. Releases the reserved stock.</summary>
    Task<OrderActionDto> CancelAsync(OrderActionAccess access, Guid orderId, OrderCancellationInput input, string? ifMatch, string? idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>The customer who placed the order, only while it is <c>Pending</c> (B1, B4). Releases the reserved stock. No <c>If-Match</c>.</summary>
    Task<OrderActionDto> CancelByCustomerAsync(OrderActionAccess access, Guid orderId, string? idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>One order for staff, with its version.</summary>
    Task<StaffOrderDto> GetAsync(OrderActionAccess access, Guid orderId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs every order action in one <c>READ COMMITTED</c> transaction (doc 28 §20.3): lock the shop (shared), check access, lock the
/// order, look up the request key, then decide and save the status, version, stock, history, action record and success audit together.
/// <see cref="IOrderInventory"/> locks the inventory records after the order and works in the same transaction.
/// Deadlocks, lock timeouts and duplicate keys are repeated, at most <see cref="MaxAttempts"/> attempts, each in a new
/// dependency-injection scope. A commit that was not confirmed is never treated as a failure: the next attempt looks the key up
/// under the order lock, and only finding it or not finding it settles the outcome.
/// </summary>
public sealed partial class OrderActionService(IServiceScopeFactory scopes, IStaffOrderReadStore reads, TimeProvider clock, ILogger<OrderActionService> logger) : IOrderActionService
{
    public const int MaxAttempts = 3;
    public const string TargetType = "order";
    public static readonly TransactionSettings Settings = new(IsolationLevel.ReadCommitted, LockWaitSeconds: 5);

    public const string BusyMessage = "This order is being changed by someone else right now. Send the same request again with the same Idempotency-Key.";

    private sealed record Command(OrderActionAccess Access, Guid OrderId, OrderAction Action, string RequestKey, string Fingerprint, string? IfMatch, string? ReasonCode, string? Note)
    {
        public string AuditAction => OrderActionCodes.AuditActionOf(Action);
    }

    public Task<OrderActionDto> ConfirmAsync(OrderActionAccess access, Guid orderId, string? ifMatch, string? idempotencyKey, CancellationToken cancellationToken = default) =>
        StaffAsync(access, orderId, OrderAction.Confirm, ifMatch, idempotencyKey, cancellationToken);

    public Task<OrderActionDto> StartProcessingAsync(OrderActionAccess access, Guid orderId, string? ifMatch, string? idempotencyKey, CancellationToken cancellationToken = default) =>
        StaffAsync(access, orderId, OrderAction.StartProcessing, ifMatch, idempotencyKey, cancellationToken);

    public Task<OrderActionDto> MarkReadyAsync(OrderActionAccess access, Guid orderId, string? ifMatch, string? idempotencyKey, CancellationToken cancellationToken = default) =>
        StaffAsync(access, orderId, OrderAction.MarkReady, ifMatch, idempotencyKey, cancellationToken);

    public Task<OrderActionDto> DispatchAsync(OrderActionAccess access, Guid orderId, string? ifMatch, string? idempotencyKey, CancellationToken cancellationToken = default) =>
        StaffAsync(access, orderId, OrderAction.Dispatch, ifMatch, idempotencyKey, cancellationToken);

    public Task<OrderActionDto> DeliverAsync(OrderActionAccess access, Guid orderId, string? ifMatch, string? idempotencyKey, CancellationToken cancellationToken = default) =>
        StaffAsync(access, orderId, OrderAction.Deliver, ifMatch, idempotencyKey, cancellationToken);

    public Task<OrderActionDto> CancelAsync(OrderActionAccess access, Guid orderId, OrderCancellationInput input, string? ifMatch, string? idempotencyKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        RequireStaff(access);
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var reason = input.Reason?.Trim().ToLowerInvariant();
        var note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
        if (string.IsNullOrEmpty(reason))
            errors["reason"] = [$"A reason is required. Choose one of: {ReasonList}."];
        else if (!OrderCancellationRules.Reasons.Contains(reason))
            errors["reason"] = [$"Choose one of: {ReasonList}."];
        if (note is { Length: > OrderCancellationRules.NoteMaxLength })
            errors["note"] = [$"The note can have at most {OrderCancellationRules.NoteMaxLength} characters."];
        else if (note is null && reason == OrderCancellationRules.Other)
            errors["note"] = ["A note is required for the reason other."];
        else if (note is not null && ContactDetails.HasForbiddenControlCharacters(note))
            errors["note"] = ["Remove control characters; only line breaks and tabs are allowed."];
        else if (note is not null && ContactDetails.AreIn(note))
            errors["note"] = [$"Leave out phone numbers and email addresses: the note is kept permanently. {ContactDetails.PhoneLikeDigitCount} or more digits in a row, even with spaces, hyphens or brackets between them, count as a phone number."];
        if (errors.Count > 0) throw new OrderActionException("order_invalid", 400, "Some fields are invalid.", errors: errors);

        var key = RequireKey(access, OrderAction.Cancel, idempotencyKey);
        RequireIfMatch(ifMatch);
        return RunAsync(new Command(access, orderId, OrderAction.Cancel, key, OrderActionFingerprint.Of(OrderAction.Cancel, orderId, reason, note), ifMatch, reason, note), cancellationToken);
    }

    public Task<OrderActionDto> CancelByCustomerAsync(OrderActionAccess access, Guid orderId, string? idempotencyKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (access.ActorType != OrderActorType.Customer) throw new ArgumentException("Only a customer cancels through this route.", nameof(access));
        var key = RequireKey(access, OrderAction.Cancel, idempotencyKey);
        return RunAsync(new Command(access, orderId, OrderAction.Cancel, key, OrderActionFingerprint.Of(OrderAction.Cancel, orderId), null,
            OrderCancellationRules.CustomerRequest, null), cancellationToken);
    }

    public async Task<StaffOrderDto> GetAsync(OrderActionAccess access, Guid orderId, CancellationToken cancellationToken = default)
    {
        await RequireReadAccessAsync(access, reads, cancellationToken);
        // The store reads nothing of an order of another shop, not even the customer's contact data.
        return await reads.GetAsync(orderId, access.RouteShopId, cancellationToken) ?? throw OrderNotFound();
    }

    /// <summary>For every staff read: administrators reach every shop, a shop owner only the shop of the route, if it is theirs.</summary>
    internal static async Task RequireReadAccessAsync(OrderActionAccess access, IStaffOrderReadStore reads, CancellationToken cancellationToken)
    {
        RequireStaff(access);
        if (access.RouteShopId is not { } shopId) return;
        var (exists, owner) = await reads.GetShopOwnerAsync(shopId, cancellationToken);
        if (!exists || owner != access.Actor.UserId) throw ShopNotFound();
    }

    private Task<OrderActionDto> StaffAsync(OrderActionAccess access, Guid orderId, OrderAction action, string? ifMatch, string? idempotencyKey, CancellationToken cancellationToken)
    {
        RequireStaff(access);
        var key = RequireKey(access, action, idempotencyKey);
        RequireIfMatch(ifMatch);
        return RunAsync(new Command(access, orderId, action, key, OrderActionFingerprint.Of(action, orderId), ifMatch, null, null), cancellationToken);
    }

    private async Task<OrderActionDto> RunAsync(Command command, CancellationToken cancellationToken)
    {
        // True from an unconfirmed commit until a later attempt has looked up the request key under the order lock.
        var outcomeUnknown = false;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await AttemptAsync(command, () => outcomeUnknown = false, cancellationToken);
            }
            catch (Exception exception) when (exception is CommitOutcomeUnknownException || outcomeUnknown)
            {
                // Any error before the key was looked up says nothing about the earlier commit. A refusal at that point would be
                // refused again, so it is not repeated, but it must not claim that nothing was saved either.
                outcomeUnknown = true;
                cancellationToken = CancellationToken.None;
                if (attempt == MaxAttempts || exception is OrderActionException)
                {
                    LogOutcomeUnknown(logger, command.AuditAction, command.OrderId, command.RequestKey, command.Access.Actor.CorrelationId, attempt, exception);
                    throw new OrderActionException("order_outcome_unknown", 503,
                        "The database did not confirm whether the change was saved. Send the same request again with the same Idempotency-Key.");
                }
                LogRepeating(logger, command.AuditAction, command.OrderId, command.Access.Actor.CorrelationId, attempt, exception);
            }
            catch (OrderActionException refusal)
            {
                if (refusal.Audited) await WriteOutcomeAsync(command, AdminAuditOutcome.Denied, refusal.AuditReason);
                throw;
            }
            catch (Exception exception) when (exception is LockConflictException or DuplicateKeyException && attempt < MaxAttempts)
            {
                LogRepeating(logger, command.AuditAction, command.OrderId, command.Access.Actor.CorrelationId, attempt, exception);
            }
            catch (LockConflictException)
            {
                await WriteOutcomeAsync(command, AdminAuditOutcome.Failed, "order_busy");
                throw new OrderActionException("order_busy", 409, BusyMessage);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await WriteOutcomeAsync(command, AdminAuditOutcome.Failed, "unexpected_error");
                throw;
            }
        }
    }

    private async Task<OrderActionDto> AttemptAsync(Command command, Action keyLookedUp, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        try
        {
            var boundary = scope.ServiceProvider.GetRequiredService<ITransactionBoundary>();
            var store = scope.ServiceProvider.GetRequiredService<IOrderActionStore>();
            var audit = scope.ServiceProvider.GetRequiredService<IAdminAuditTrail>();
            var stock = scope.ServiceProvider.GetRequiredService<IOrderInventory>();
            Decision? decision = null;
            await boundary.ExecuteAsync(async ct => decision = await ExecuteAsync(command, keyLookedUp, store, stock, audit, ct), Settings, cancellationToken);
            // Only now is the change saved that this refusal reports. Thrown inside the transaction, it would have undone it.
            return decision!.Answer ?? throw decision.RefusalAfterCommit!;
        }
        finally
        {
            try { await scope.DisposeAsync(); }
            catch (Exception exception) { LogCleanUpFailed(logger, exception); }
        }
    }

    /// <summary>What a transaction that is to be committed leads to: the answer, or a refusal that is given once it is committed.</summary>
    private sealed record Decision(OrderActionDto? Answer, OrderActionException? RefusalAfterCommit = null);

    private async Task<Decision> ExecuteAsync(Command command, Action keyLookedUp, IOrderActionStore store, IOrderInventory stock, IAdminAuditTrail audit, CancellationToken cancellationToken)
    {
        var access = command.Access;
        var isPartner = access.ActorType == OrderActorType.Partner;

        // Lock order (doc 28 §13.1): shop (shared), then the order. Administrators and customers name no shop; orders never move.
        var shopId = access.RouteShopId ?? await store.GetOrderShopAsync(command.OrderId, cancellationToken) ?? throw OrderNotFound();
        var shop = await store.LockShopAsync(shopId, cancellationToken) ?? throw (isPartner ? ShopNotFound() : OrderNotFound());
        if (isPartner && shop.OwnerUserId != access.Actor.UserId) throw ShopNotFound(audited: true);

        var order = await store.LockOrderAsync(command.OrderId, cancellationToken) ?? throw OrderNotFound();
        // An owner who names an order of another shop is recorded, as for products.
        if (order.ShopId != shopId) throw OrderNotFound(audited: isPartner);
        if (access.ActorType == OrderActorType.Customer && order.CustomerId != access.Actor.UserId) throw OrderNotFound();

        var earlier = await store.FindActionAsync(order.Id, command.RequestKey, cancellationToken);
        // An unconfirmed commit held the order lock until it was saved or rolled back, so this lookup has settled it.
        keyLookedUp();
        if (earlier is not null)
        {
            if (!string.Equals(earlier.RequestFingerprint, command.Fingerprint, StringComparison.Ordinal))
                throw new OrderActionException("idempotency_conflict", 409, "This Idempotency-Key was already used for a different request.", audited: true);
            return new Decision(ToDto(order, earlier));
        }

        var target = OrderActionCodes.TargetOf(command.Action);
        var now = EntityVersion.Truncate(clock.GetUtcNow());
        if (order.Status == target)
        {
            // Dispatched by another request. Answering 200 could send the parcel out twice (doc 28-B D3).
            if (command.Action == OrderAction.Dispatch) throw StateConflict(command.Action, order.Status, access.ActorType);
            // Already done, by another request: nothing changes, but the key is recorded so that a repetition answers the same.
            var unchanged = Record(command, order.Status, target, order.Version, null, now);
            store.Stage(null, unchanged);
            return new Decision(ToDto(order, unchanged));
        }

        // Before If-Match: a page loaded before the expiry gets the useful answer.
        if (command.Action == OrderAction.Confirm)
        {
            if (OrderExpiry.IsDue(order, now))
            {
                // As the system (doc 28-B §8.1), exactly as the expiry worker does it.
                await OrderExpiry.CloseAsync(order, OrderExpiryCause.DeadlinePassed, now, CorrelationIdOf(access), store, stock, cancellationToken);
                return new Decision(null, RefusalAfterCommit: Expired());
            }
            if (order.Status == OrderStatus.Cancelled && await store.FindActionAsync(order.Id, OrderActionRequestKey.SystemExpire, cancellationToken) is not null)
                throw Expired();
        }

        if (access.IsStaff && !OrderVersion.Matches(command.IfMatch, order.Version))
            throw new OrderActionException("version_mismatch", 412, "The order has changed since you loaded it. Reload it and try again.", audited: true);
        if (!OrderAggregate.IsAllowed(order.Status, target) || (access.ActorType == OrderActorType.Customer && order.Status != OrderStatus.Pending))
            throw StateConflict(command.Action, order.Status, access.ActorType);
        if (command.Action == OrderAction.Confirm && !shop.IsActive)
            throw new OrderActionException("shop_inactive", 409, "The shop is inactive, so its orders cannot be confirmed.", audited: true);
        if (command.Action is OrderAction.Confirm or OrderAction.Dispatch && await stock.GetStateAsync(order.Id, cancellationToken) != OrderStockState.Held)
            throw new OrderActionException("reservation_missing", 409, "No stock is reserved for this order.", audited: true);

        var version = checked(order.Version + 1);
        var change = new OrderStatusChange(order.Id, order.Status, target, version, EntityVersion.Next(order.UpdatedAtUtc, now), Guid.NewGuid(),
            OrderActionCodes.HistoryActorOf(access.ActorType), command.ReasonCode);
        var recorded = Record(command, order.Status, target, version, change.HistoryId, change.UpdatedAtUtc);
        var after = AuditValues(order.ShopId, target, version);
        // Confirming keeps the reservation as it is. An order from before reservations existed has nothing to release.
        if (command.Action is OrderAction.Cancel or OrderAction.Dispatch)
        {
            var context = StockContext(order, new OrderStockActor(StockActorOf(access.ActorType), access.Actor.UserId), access, change.UpdatedAtUtc);
            var settled = command.Action == OrderAction.Dispatch
                ? await stock.DispatchAsync(context, cancellationToken)
                : await stock.ReleaseAsync(context, OrderStockReleaseReason.OrderCancelled, cancellationToken);
            after["stockLines"] = settled.Lines.ToString(CultureInfo.InvariantCulture);
            after["stockUnits"] = settled.Units.ToString(CultureInfo.InvariantCulture);
        }
        if (access.IsStaff)
        {
            audit.Stage(AdminAuditEntry.Create(access.Actor, command.AuditAction, TargetType, order.Id.ToString(), AdminAuditOutcome.Succeeded, clock.GetUtcNow(),
                reason: command.ReasonCode,
                before: AuditValues(order.ShopId, order.Status, order.Version),
                after: after));
        }
        store.Stage(change, recorded);
        return new Decision(ToDto(order, recorded));
    }

    private static OrderStockContext StockContext(LockedOrder order, OrderStockActor actor, OrderActionAccess access, DateTimeOffset occurredAtUtc) =>
        new(order.Id, order.ShopId, actor, CorrelationIdOf(access), occurredAtUtc);

    private static OrderStockActorType StockActorOf(OrderActorType actorType) => actorType switch
    {
        OrderActorType.Admin => OrderStockActorType.Admin,
        OrderActorType.Partner => OrderStockActorType.Partner,
        OrderActorType.Customer => OrderStockActorType.Customer,
        _ => throw new ArgumentOutOfRangeException(nameof(actorType), actorType, "Not a user.")
    };

    private static string CorrelationIdOf(OrderActionAccess access) => AuditRedaction.Truncate(access.Actor.CorrelationId, 128);

    private static RecordedOrderAction Record(Command command, OrderStatus from, OrderStatus to, long version, Guid? historyId, DateTimeOffset occurredAtUtc) =>
        new(Guid.NewGuid(), command.OrderId, command.Action, command.RequestKey, command.Fingerprint, command.Access.ActorType, command.Access.Actor.UserId,
            from, to, version, historyId, command.ReasonCode, command.Note, CorrelationIdOf(command.Access), occurredAtUtc);

    private static OrderActionDto ToDto(LockedOrder order, RecordedOrderAction action) =>
        new(order.Id, order.OrderNumber, order.ShopId, OrderActionCodes.Of(action.Action), action.FromStatus, action.ToStatus,
            action.StatusHistoryId is not null, OrderVersion.Of(action.ResultVersion), action.OccurredAtUtc);

    private static OrderActionException Expired() =>
        new("order_expired", 409, "The order was not confirmed in time. It is cancelled and its stock is available again.", audited: true);

    private static OrderActionException StateConflict(OrderAction action, OrderStatus status, OrderActorType actorType) =>
        new("order_state_conflict", 409, actorType == OrderActorType.Customer
            ? "This order can no longer be cancelled. Contact the shop."
            : $"An order in status {status} cannot be {action switch
            {
                OrderAction.Confirm => "confirmed",
                OrderAction.StartProcessing => "moved to processing",
                OrderAction.MarkReady => "marked ready",
                OrderAction.Dispatch => "dispatched",
                OrderAction.Deliver => "marked delivered",
                _ => "cancelled"
            }}.", audited: true);

    private static Dictionary<string, string?> AuditValues(Guid shopId, OrderStatus status, long version) => new()
    {
        ["shopId"] = shopId.ToString(),
        ["status"] = status.ToString(),
        ["version"] = version.ToString(CultureInfo.InvariantCulture)
    };

    private static void RequireStaff(OrderActionAccess access)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (!access.IsStaff) throw new ArgumentException("Only administrators and shop owners use this action.", nameof(access));
    }

    private static string RequireKey(OrderActionAccess access, OrderAction action, string? idempotencyKey) =>
        OrderActionRequestKey.IsValidClientKey(idempotencyKey)
            ? OrderActionRequestKey.Of(access.Actor.UserId, action, idempotencyKey!)
            : throw new OrderActionException("idempotency_key_invalid", 400,
                $"Send an Idempotency-Key header with 1 to {OrderActionRequestKey.ClientKeyMaxLength} visible ASCII characters, without spaces and commas.");

    private static void RequireIfMatch(string? ifMatch)
    {
        if (string.IsNullOrWhiteSpace(EntityVersion.FromIfMatch(ifMatch)))
            throw new OrderActionException("precondition_required", 428, "Send the order's version in If-Match.");
    }

    private static OrderActionException OrderNotFound(bool audited = false) =>
        new("order_not_found", 404, "The order was not found.", audited, audited ? "shop_not_owned" : null);

    private static OrderActionException ShopNotFound(bool audited = false) =>
        new("shop_not_found", 404, "The shop was not found.", audited, audited ? "shop_not_owned" : null);

    private static readonly string ReasonList = string.Join(", ", OrderCancellationRules.Reasons.Order(StringComparer.Ordinal));

    /// <summary>Staff only, and only for attempts that certainly saved nothing. Customers are not audited (doc 28 §10.4).</summary>
    private async Task WriteOutcomeAsync(Command command, AdminAuditOutcome outcome, string reason)
    {
        if (!command.Access.IsStaff) return;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IAdminAuditTrail>().WriteIndependentlyAsync(
                AdminAuditEntry.Create(command.Access.Actor, command.AuditAction, TargetType, command.OrderId.ToString(), outcome, clock.GetUtcNow(), reason),
                CancellationToken.None);
        }
        catch (Exception exception)
        {
            LogAuditWriteFailed(logger, outcome, command.AuditAction, command.OrderId, reason, command.Access.Actor.CorrelationId, exception);
        }
    }

    [LoggerMessage(EventId = 3201, Level = LogLevel.Warning, Message = "Attempt {Attempt} of {Action} for order {OrderId} did not complete and is repeated. Correlation id: {CorrelationId}.")]
    private static partial void LogRepeating(ILogger logger, string action, Guid orderId, string correlationId, int attempt, Exception exception);

    [LoggerMessage(EventId = 3202, Level = LogLevel.Error, Message = "It is unknown whether {Action} for order {OrderId} was saved, after {Attempt} attempts. Request key: {RequestKey}. Correlation id: {CorrelationId}.")]
    private static partial void LogOutcomeUnknown(ILogger logger, string action, Guid orderId, string requestKey, string correlationId, int attempt, Exception exception);

    [LoggerMessage(EventId = 3203, Level = LogLevel.Error, Message = "Could not write the {Outcome} audit record for {Action} on order {OrderId} ({Reason}). Correlation id: {CorrelationId}.")]
    private static partial void LogAuditWriteFailed(ILogger logger, AdminAuditOutcome outcome, string action, Guid orderId, string reason, string correlationId, Exception exception);

    [LoggerMessage(EventId = 3204, Level = LogLevel.Warning, Message = "Closing the scope of an order action failed. The result of the action is not affected.")]
    private static partial void LogCleanUpFailed(ILogger logger, Exception exception);
}
