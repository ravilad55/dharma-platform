using Dharma.Order.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OrderAggregate = Dharma.Order.Domain.Order;

namespace Dharma.Order.Application;

public sealed record CreateOrderRequest(Guid AddressId);
public sealed record OrderCreatedDto(Guid Id, string OrderNumber, OrderStatus Status, decimal Subtotal, decimal DeliveryFee, decimal ServiceCharge, decimal Total, string Currency, DateTimeOffset CreatedAtUtc);

/// <param name="Id">The cart, whose row is locked.</param>
/// <param name="CustomerId">Its customer.</param>
/// <param name="ShopId">Null for an empty cart; carts emptied before stage C7 still have one.</param>
/// <param name="ItemIds">Its lines, all of them locked.</param>
public sealed record LockedCart(Guid Id, Guid CustomerId, Guid? ShopId, IReadOnlyCollection<Guid> ItemIds);

/// <param name="Key">As it was stored. The database finds keys without regard to case, so the caller compares it.</param>
/// <param name="RequestFingerprint">What the request asked for.</param>
/// <param name="Result">The answer as it was given when the order was created.</param>
public sealed record RecordedCheckout(string Key, string RequestFingerprint, OrderCreatedDto Result);

public sealed record NewOrderLine(Guid OrderItemId, OrderItemSnapshot Item);
public sealed record NewOrder(OrderAggregate Order, string OrderNumber, IReadOnlyList<NewOrderLine> Lines, OrderAddressSnapshot Address, DateTimeOffset ReservationDeadlineUtc, string IdempotencyKey, string RequestFingerprint);

/// <summary>Checkout's part of the database (doc 28-C §2). Every method needs the caller's open <c>READ COMMITTED</c> transaction.</summary>
public interface IOrderCheckoutStore
{
    /// <summary>Locks the customer's cart row, then its lines. Null if the customer has no cart.</summary>
    Task<LockedCart?> LockCartAsync(Guid customerId, CancellationToken cancellationToken);

    /// <summary>The order that this customer created with this key. Conclusive only while the cart is locked.</summary>
    Task<RecordedCheckout?> FindCheckoutAsync(Guid customerId, string key, CancellationToken cancellationToken);

    /// <summary>Locks the shop row, shared with other orders.</summary>
    Task<LockedOrderShop?> LockShopAsync(Guid shopId, CancellationToken cancellationToken);

    /// <summary>Saves the order with its lines, address, history and idempotency record, then proves and registers its lock (doc 28-C §5).</summary>
    Task InsertOrderAsync(NewOrder order, CancellationToken cancellationToken);

    /// <summary>Stages the deletion of exactly the lines that were locked, and of the cart's shop. The caller's transaction saves it.</summary>
    void StageCartConsumed(LockedCart cart, DateTimeOffset now);
}

/// <param name="ProductId">The product that could not be reserved.</param>
/// <param name="Reason">Too few units, or no inventory configured.</param>
/// <param name="Requested">Units in the cart.</param>
/// <param name="Available">Units that no order holds.</param>
public sealed record OrderCheckoutShortage(Guid ProductId, OrderStockRefusal Reason, int Requested, int Available);

public sealed class OrderCheckoutException(string code, int status, string message, IReadOnlyList<OrderCheckoutShortage>? shortages = null) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
    /// <summary>Every product that could not be reserved; empty for any other refusal.</summary>
    public IReadOnlyList<OrderCheckoutShortage> Shortages { get; } = shortages ?? [];
}

/// <summary>The client's <c>Idempotency-Key</c> for creating an order.</summary>
public static class OrderCheckoutKey
{
    public const int MaxLength = 250;

    /// <summary>1 to 250 visible ASCII characters, without spaces and commas.</summary>
    public static bool IsValid(string? key) => key is { Length: >= 1 and <= MaxLength } && key.All(character => character is > ' ' and <= '~' and not ',');

    /// <summary>What was accepted before the characters were restricted. Such a key may still be stored with an order.</summary>
    public static bool MayBeStored(string? key) => !string.IsNullOrWhiteSpace(key) && key.Length <= MaxLength;
}

public interface IOrderCheckoutService
{
    /// <param name="customerId">From the access token.</param>
    /// <param name="request">What the customer asks for.</param>
    /// <param name="idempotencyKey">Identifies the request. A repetition returns the first answer.</param>
    /// <param name="correlationId">Of the HTTP request; written to the log and to the stock ledger.</param>
    /// <param name="cancellationToken">Ignored once the outcome of a commit is unknown.</param>
    Task<OrderCreatedDto> CreateAsync(Guid customerId, CreateOrderRequest request, string idempotencyKey, string correlationId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Creates an order from the customer's cart and reserves its stock, both in one transaction or not at all (doc 28-C §3).
/// <para>
/// Lock order: cart, shop (shared), the new order, inventory records by product. The cart row decides between simultaneous requests; the
/// Redis lock only turns double taps away early.
/// </para>
/// <para>
/// Every attempt has a scope, and so a context, of its own, and uses the client's key. After an unconfirmed commit the next attempt waits for
/// the cart row and looks up the key. Only finding it or not finding it settles the outcome.
/// </para>
/// </summary>
public sealed partial class OrderCheckoutService(IServiceScopeFactory scopes, IDistributedLock distributedLock, TimeProvider clock, ILogger<OrderCheckoutService> logger) : IOrderCheckoutService
{
    public const int MaxAttempts = OrderActionService.MaxAttempts;
    /// <summary>The most units of one line that can be reserved.</summary>
    public const int MaxLineQuantity = 1_000_000;

    private sealed record Command(Guid CustomerId, Guid AddressId, string Key, string CorrelationId)
    {
        /// <summary>A permanent contract: it is compared with stored records.</summary>
        public string Fingerprint => AddressId.ToString("N");
    }

    public async Task<OrderCreatedDto> CreateAsync(Guid customerId, CreateOrderRequest request, string idempotencyKey, string correlationId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        if (customerId == Guid.Empty || request.AddressId == Guid.Empty) throw new OrderCheckoutException("order_validation", 422, "A delivery address is required.");
        if (!OrderCheckoutKey.MayBeStored(idempotencyKey)) throw InvalidKey();

        var cartLock = await distributedLock.TryAcquireAsync($"cart:customer:{customerId}", TimeSpan.FromSeconds(10), cancellationToken)
            ?? throw new OrderCheckoutException("cart_concurrent", 409, "The cart is being updated. Please try again.");
        try
        {
            return await RunAsync(new Command(customerId, request.AddressId, idempotencyKey, AuditRedaction.Truncate(correlationId, 128)), cancellationToken);
        }
        finally
        {
            // It expires on its own, and must not replace the answer.
            try { await cartLock.DisposeAsync(); }
            catch (Exception exception) { LogReleaseFailed(logger, exception); }
        }
    }

    private async Task<OrderCreatedDto> RunAsync(Command command, CancellationToken cancellationToken)
    {
        // True from an unconfirmed commit until a later attempt has looked up the key under the cart lock.
        var outcomeUnknown = false;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await AttemptAsync(command, () => outcomeUnknown = false, cancellationToken);
            }
            catch (Exception exception) when (exception is CommitOutcomeUnknownException || outcomeUnknown)
            {
                // An error before the key was looked up says nothing about the earlier commit. A refusal at that point would be refused
                // again, so it is not repeated, but it must not claim that no order was saved either.
                outcomeUnknown = true;
                cancellationToken = CancellationToken.None;
                if (attempt == MaxAttempts || exception is OrderCheckoutException or CartRevalidationException)
                {
                    LogOutcomeUnknown(logger, command.CustomerId, command.Key, command.CorrelationId, attempt, exception);
                    throw new OrderCheckoutException("order_outcome_unknown", 503,
                        "The database did not confirm whether the order was saved. Send the same request again with the same Idempotency-Key.");
                }
                LogRepeating(logger, command.CustomerId, command.CorrelationId, attempt, exception);
            }
            catch (Exception exception) when (exception is LockConflictException or ConcurrencyConflictException or DuplicateKeyException && attempt < MaxAttempts)
            {
                LogRepeating(logger, command.CustomerId, command.CorrelationId, attempt, exception);
            }
            catch (Exception exception) when (exception is LockConflictException or ConcurrencyConflictException)
            {
                LogBusy(logger, command.CustomerId, command.CorrelationId, attempt, exception);
                throw new OrderCheckoutException("order_busy", 409, "The order could not be placed right now. Send the same request again with the same Idempotency-Key.");
            }
        }
    }

    private async Task<OrderCreatedDto> AttemptAsync(Command command, Action keyLookedUp, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        try
        {
            var boundary = scope.ServiceProvider.GetRequiredService<ITransactionBoundary>();
            OrderCreatedDto? answer = null;
            await boundary.ExecuteAsync(async ct => answer = await ExecuteAsync(command, keyLookedUp, scope.ServiceProvider, ct), OrderActionService.Settings, cancellationToken);
            return answer!;
        }
        finally
        {
            try { await scope.DisposeAsync(); }
            catch (Exception exception) { LogCleanUpFailed(logger, exception); }
        }
    }

    /// <summary>Every refusal is thrown, so the transaction is rolled back and the cart stays as it was.</summary>
    private async Task<OrderCreatedDto> ExecuteAsync(Command command, Action keyLookedUp, IServiceProvider services, CancellationToken cancellationToken)
    {
        var store = services.GetRequiredService<IOrderCheckoutStore>();
        var cart = await store.LockCartAsync(command.CustomerId, cancellationToken);

        var earlier = await store.FindCheckoutAsync(command.CustomerId, command.Key, cancellationToken);
        // An unconfirmed commit held the cart row until it was saved or rolled back, so this lookup has settled it.
        keyLookedUp();
        var sameKey = earlier is not null && string.Equals(earlier.Key, command.Key, StringComparison.Ordinal);
        // A key from before the characters were restricted is good only for the order that it created.
        if (!sameKey && !OrderCheckoutKey.IsValid(command.Key)) throw InvalidKey();
        if (earlier is not null)
        {
            return sameKey && string.Equals(earlier.RequestFingerprint, command.Fingerprint, StringComparison.Ordinal)
                ? earlier.Result
                : throw new OrderCheckoutException("idempotency_conflict", 409, "The idempotency key was already used for a different request.");
        }

        if (cart is { ItemIds.Count: 0 }) throw new CartRevalidationException("cart_empty", "The cart is empty.");
        if (cart?.ShopId is not { } shopId) throw new CartRevalidationException("cart_not_found", "The cart was not found.");
        // Before the products are checked: a deactivation is then either saved and seen, or it waits for this order.
        if (await store.LockShopAsync(shopId, cancellationToken) is null) throw new CartRevalidationException("product_unavailable", "A cart product is currently unavailable.");

        var checkedCart = await services.GetRequiredService<IOrderCartRevalidationService>().RevalidateUnderCartLockAsync(command.CustomerId, cancellationToken);
        if (checkedCart.CustomerId != command.CustomerId || checkedCart.CartId != cart.Id || checkedCart.ShopId != shopId
            || checkedCart.Items.Count != cart.ItemIds.Count || !checkedCart.Items.Select(item => item.CartItemId).ToHashSet().SetEquals(cart.ItemIds))
            throw new InvalidOperationException("The revalidated cart is not the locked one.");
        if (checkedCart.Items.Any(item => item.Quantity > MaxLineQuantity)) throw new CartRevalidationException("invalid_quantity", "The cart contains an invalid quantity.");
        var address = await SnapshotAddressAsync(command, services.GetRequiredService<IOrderAddressSnapshotSource>(), cancellationToken);

        // Truncated as MySQL stores it, so that a repetition gives the same answer.
        var now = EntityVersion.Truncate(clock.GetUtcNow());
        var order = new OrderAggregate(command.CustomerId, shopId, now, checkedCart.Currency, "customer");
        var lines = checkedCart.Items.Select(item => new NewOrderLine(Guid.NewGuid(), OrderItemSnapshotFactory.Create(item.Product, item.Quantity))).ToArray();
        var number = CreateOrderNumber();
        await store.InsertOrderAsync(new NewOrder(order, number, lines, address, OrderExpiry.DeadlineFor(now), command.Key, command.Fingerprint), cancellationToken);

        var reserved = await services.GetRequiredService<IOrderInventory>().ReserveAsync(
            new OrderStockContext(order.Id, shopId, new OrderStockActor(OrderStockActorType.Customer, command.CustomerId), command.CorrelationId, now),
            lines.Select(line => new OrderStockLine(line.OrderItemId, line.Item.ProductId, line.Item.Quantity)).ToArray(), cancellationToken);
        if (reserved.Refused.Count > 0) throw Refuse(command, reserved.Refused, lines);

        store.StageCartConsumed(cart, now);
        // The fee with two decimals, as MySQL returns it, so that a repetition gives the same answer to the byte.
        return new OrderCreatedDto(order.Id, number, order.Status, checkedCart.Subtotal, checkedCart.DeliveryFee + 0.00m, checkedCart.ServiceCharge, checkedCart.Total, checkedCart.Currency, now);
    }

    private static async Task<OrderAddressSnapshot> SnapshotAddressAsync(Command command, IOrderAddressSnapshotSource addresses, CancellationToken cancellationToken)
    {
        var address = await addresses.GetAsync(command.CustomerId, command.AddressId, cancellationToken) ?? throw new OrderCheckoutException("address_not_found", 404, "The address was not found.");
        try { return OrderAddressSnapshotFactory.Create(address); }
        catch (ArgumentException) { throw new OrderCheckoutException("order_validation", 422, "The delivery address is incomplete or invalid."); }
    }

    private OrderCheckoutException Refuse(Command command, IReadOnlyList<OrderStockRefusalLine> refused, NewOrderLine[] lines)
    {
        var shortages = refused.Select(line => new OrderCheckoutShortage(line.ProductId, line.Reason, lines.Single(item => item.Item.ProductId == line.ProductId).Item.Quantity, line.Available)).ToArray();
        var unconfigured = shortages.Where(shortage => shortage.Reason == OrderStockRefusal.NotConfigured).Select(shortage => shortage.ProductId).ToArray();
        if (unconfigured.Length == 0)
            return new OrderCheckoutException("insufficient_stock", 409, "Some products are not available in the quantity you want.", shortages);
        // Fewer units would not help the customer, and only staff can enter opening stock. So this code wins if both reasons apply.
        LogNotConfigured(logger, string.Join(", ", unconfigured), command.CorrelationId);
        return new OrderCheckoutException("inventory_not_configured", 409, "Some products cannot be ordered yet.", shortages);
    }

    private static OrderCheckoutException InvalidKey() => new("idempotency_key_invalid", 422, "A valid Idempotency-Key is required.");

    private static string CreateOrderNumber() => $"DRM-{Guid.NewGuid():N}"[..32];

    [LoggerMessage(EventId = 3231, Level = LogLevel.Warning, Message = "Attempt {Attempt} of a checkout for customer {CustomerId} did not complete and is repeated. Correlation id: {CorrelationId}.")]
    private static partial void LogRepeating(ILogger logger, Guid customerId, string correlationId, int attempt, Exception exception);

    [LoggerMessage(EventId = 3232, Level = LogLevel.Error, Message = "It is unknown whether the order of customer {CustomerId} was saved, after {Attempt} attempts. Idempotency-Key: {Key}. Correlation id: {CorrelationId}.")]
    private static partial void LogOutcomeUnknown(ILogger logger, Guid customerId, string key, string correlationId, int attempt, Exception exception);

    [LoggerMessage(EventId = 3233, Level = LogLevel.Warning, Message = "A checkout for customer {CustomerId} was given up after {Attempt} attempts; nothing was saved. Correlation id: {CorrelationId}.")]
    private static partial void LogBusy(ILogger logger, Guid customerId, string correlationId, int attempt, Exception exception);

    [LoggerMessage(EventId = 3234, Level = LogLevel.Warning, Message = "A checkout was refused because these products have no configured inventory: {Products}. Correlation id: {CorrelationId}.")]
    private static partial void LogNotConfigured(ILogger logger, string products, string correlationId);

    [LoggerMessage(EventId = 3235, Level = LogLevel.Warning, Message = "The cart lock in Redis could not be released and will expire. The result of the checkout is not affected.")]
    private static partial void LogReleaseFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3236, Level = LogLevel.Warning, Message = "Closing the scope of a checkout failed. The result of the checkout is not affected.")]
    private static partial void LogCleanUpFailed(ILogger logger, Exception exception);
}
