using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dharma.Order.Application;

public sealed record AddCartItemRequest(Guid ProductId, int Quantity);
public sealed record UpdateCartItemRequest(int Quantity);
/// <param name="UnitPrice">The new price that the customer was shown and accepts.</param>
public sealed record AcceptCartPriceRequest(decimal? UnitPrice);

/// <param name="Id">The line.</param>
/// <param name="ProductId">Its product; a cart has one line per product.</param>
/// <param name="Name">As it is in the catalogue now.</param>
/// <param name="ImageUrl">As it is in the catalogue now.</param>
/// <param name="Quantity">Units.</param>
/// <param name="UnitPrice">The price that the customer has accepted. Only this price is ever charged (doc 28-C §8.4).</param>
/// <param name="Subtotal">At the accepted price.</param>
/// <param name="Available">Whether the product can be ordered, apart from its stock and price.</param>
/// <param name="PriceChanged">The catalogue has another price now. Checkout refuses the cart until the customer accepts it.</param>
/// <param name="CurrentUnitPrice">The price in the catalogue.</param>
/// <param name="UnitPriceDifference">What one unit costs more, or less if negative, than the accepted price.</param>
/// <param name="CurrentSubtotal">At the price in the catalogue.</param>
public sealed record CartItemDto(Guid Id, Guid ProductId, string Name, string? ImageUrl, int Quantity, decimal UnitPrice, decimal Subtotal, bool Available,
    bool PriceChanged, decimal CurrentUnitPrice, decimal UnitPriceDifference, decimal CurrentSubtotal);

public sealed record CartDto(Guid Id, Guid? ShopId, string? ShopName, string Currency, IReadOnlyList<CartItemDto> Items, decimal Subtotal, decimal DeliveryCharge, decimal ServiceCharge, decimal Total, int ItemCount,
    bool HasPriceChanges, decimal CurrentSubtotal, decimal CurrentTotal);
public sealed record CartProductData(Guid Id, Guid ShopId, string ShopName, string Name, string? ImageUrl, decimal Price, string Currency, bool IsAvailable);

public interface ICartService
{
    Task<CartDto> GetAsync(Guid customerId, CancellationToken cancellationToken = default);
    Task<CartDto> AddItemAsync(Guid customerId, AddCartItemRequest request, CancellationToken cancellationToken = default);
    Task<CartDto> UpdateItemAsync(Guid customerId, Guid itemId, UpdateCartItemRequest request, CancellationToken cancellationToken = default);
    /// <summary>The customer agrees to a changed price. Refused unless it still is the price in the catalogue; a repetition changes nothing.</summary>
    Task<CartDto> AcceptPriceAsync(Guid customerId, Guid itemId, AcceptCartPriceRequest request, CancellationToken cancellationToken = default);
    Task<CartDto> RemoveItemAsync(Guid customerId, Guid itemId, CancellationToken cancellationToken = default);
    Task<CartDto> ClearAsync(Guid customerId, CancellationToken cancellationToken = default);
}

/// <summary>Reads without a lock. What a change relies on is read by <see cref="ICartChangeStore"/>.</summary>
public interface ICartStore
{
    Task<CartDto> ReadAsync(Guid customerId, CancellationToken cancellationToken);
    Task<CartProductData?> GetProductAsync(Guid productId, CancellationToken cancellationToken);
    Task<bool> CartExistsAsync(Guid customerId, CancellationToken cancellationToken);
}

/// <param name="ShopId">The shop of the products in the cart. Null once it was emptied; carts emptied before stage C7 still have one.</param>
public sealed record LockedCartHeader(Guid? ShopId);

/// <summary>
/// Every change of a cart except checkout's (doc 28-C §8.3). All methods need the caller's open <c>READ COMMITTED</c> transaction, and all after
/// the first two work only on the cart that this transaction has locked. The caller's transaction saves the changes.
/// </summary>
public interface ICartChangeStore
{
    /// <summary>Locks the customer's cart row. Null if the customer has no cart; nothing is locked then.</summary>
    Task<LockedCartHeader?> LockCartAsync(Guid customerId, CancellationToken cancellationToken);

    /// <summary>
    /// Inserts the cart, which locks its row. If another request was first, the unique index on the customer refuses this one with
    /// <see cref="DuplicateKeyException"/>; a new transaction then locks the cart of the other.
    /// </summary>
    Task CreateCartAsync(Guid customerId, Guid shopId, string currency, CancellationToken cancellationToken);

    /// <summary>The product of a line; null if the line is not, or no longer, in the locked cart.</summary>
    Task<Guid?> GetItemProductIdAsync(Guid itemId, CancellationToken cancellationToken);

    /// <summary>Gives an empty cart the shop of its next product. False, and nothing is changed, if the cart has lines.</summary>
    Task<bool> TryBindEmptyCartAsync(Guid shopId, string currency, CancellationToken cancellationToken);

    /// <summary>A new line has the product's price. A line that exists keeps the price that the customer has accepted.</summary>
    Task AddOrIncreaseItemAsync(CartProductData product, int quantity, CancellationToken cancellationToken);

    /// <summary>The price stays as the customer has accepted it.</summary>
    Task UpdateItemAsync(Guid itemId, int quantity, CancellationToken cancellationToken);

    /// <summary>The only way to change the price of a line.</summary>
    Task AcceptPriceAsync(Guid itemId, decimal unitPrice, CancellationToken cancellationToken);
    /// <summary>With the last line, the cart loses its shop.</summary>
    Task RemoveItemAsync(Guid itemId, CancellationToken cancellationToken);

    /// <summary>Removes every line and the shop.</summary>
    Task ClearItemsAsync(CancellationToken cancellationToken);
}

public sealed class CartException(string code, int status, string message) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
}

/// <summary>
/// Reads and changes the customer's cart. Every change locks the cart row first, as checkout does, and decides on what it reads afterwards
/// (doc 28-C §8.3). The Redis lock only turns simultaneous requests away early.
/// <para>
/// A lost race is repeated in a new scope, and so with a new context. An unconfirmed commit is not: the change may have been saved, and adding
/// a product twice would be wrong.
/// </para>
/// </summary>
public sealed partial class CartService(ICartStore store, IServiceScopeFactory scopes, IDistributedLock distributedLock, ILogger<CartService> logger) : ICartService
{
    public const int MaxAttempts = OrderActionService.MaxAttempts;

    public Task<CartDto> GetAsync(Guid customerId, CancellationToken cancellationToken = default) => store.ReadAsync(customerId, cancellationToken);

    public async Task<CartDto> AddItemAsync(Guid customerId, AddCartItemRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Quantity <= 0) throw InvalidQuantity();
        // Refused before any lock. What counts is the second look, under the cart lock.
        await GetAvailableProductAsync(store, request.ProductId, cancellationToken);
        return await ChangeAsync(customerId, async (products, carts, ct) =>
        {
            var cart = await carts.LockCartAsync(customerId, ct);
            var product = await GetAvailableProductAsync(products, request.ProductId, ct);
            if (cart is null)
                await carts.CreateCartAsync(customerId, product.ShopId, product.Currency, ct);
            else if (cart.ShopId != product.ShopId && !await carts.TryBindEmptyCartAsync(product.ShopId, product.Currency, ct))
                throw new CartException("cart_shop_conflict", 409, "Your cart contains products from another shop. Clear your cart before adding this product.");
            await carts.AddOrIncreaseItemAsync(product, request.Quantity, ct);
        }, cancellationToken);
    }

    public async Task<CartDto> UpdateItemAsync(Guid customerId, Guid itemId, UpdateCartItemRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Quantity <= 0) throw InvalidQuantity();
        return await ChangeAsync(customerId, async (products, carts, ct) =>
        {
            var productId = await LockItemAsync(carts, customerId, itemId, ct);
            await GetAvailableProductAsync(products, productId, ct);
            await carts.UpdateItemAsync(itemId, request.Quantity, ct);
        }, cancellationToken);
    }

    public async Task<CartDto> AcceptPriceAsync(Guid customerId, Guid itemId, AcceptCartPriceRequest request, CancellationToken cancellationToken = default)
    {
        if (request.UnitPrice is not { } accepted || accepted <= 0m) throw new CartException("invalid_price", 422, "The price that you accept is required.");
        return await ChangeAsync(customerId, async (products, carts, ct) =>
        {
            var product = await GetAvailableProductAsync(products, await LockItemAsync(carts, customerId, itemId, ct), ct);
            // Never store a price that the customer has not seen.
            if (product.Price != accepted) throw new CartException("cart_price_changed", 409, "The price has changed again. Please check the new price.");
            await carts.AcceptPriceAsync(itemId, accepted, ct);
        }, cancellationToken);
    }

    public Task<CartDto> RemoveItemAsync(Guid customerId, Guid itemId, CancellationToken cancellationToken = default) =>
        ChangeAsync(customerId, async (_, carts, ct) =>
        {
            await LockItemAsync(carts, customerId, itemId, ct);
            await carts.RemoveItemAsync(itemId, ct);
        }, cancellationToken);

    public Task<CartDto> ClearAsync(Guid customerId, CancellationToken cancellationToken = default) =>
        ChangeAsync(customerId, async (_, carts, ct) =>
        {
            if (await carts.LockCartAsync(customerId, ct) is not null) await carts.ClearItemsAsync(ct);
        }, cancellationToken);

    /// <summary>Locks the cart and returns the line's product. A line that a checkout or another request has just taken is not found.</summary>
    private static async Task<Guid> LockItemAsync(ICartChangeStore carts, Guid customerId, Guid itemId, CancellationToken cancellationToken) =>
        (await carts.LockCartAsync(customerId, cancellationToken) is null ? null : await carts.GetItemProductIdAsync(itemId, cancellationToken))
        ?? throw new CartException("cart_item_not_found", 404, "The cart item was not found.");

    private static async Task<CartProductData> GetAvailableProductAsync(ICartStore products, Guid productId, CancellationToken cancellationToken)
    {
        var product = await products.GetProductAsync(productId, cancellationToken) ?? throw new CartException("product_not_found", 404, "The product was not found.");
        return product.IsAvailable ? product : throw new CartException("product_unavailable", 422, "The product is currently unavailable.");
    }

    private async Task<CartDto> ChangeAsync(Guid customerId, Func<ICartStore, ICartChangeStore, CancellationToken, Task> change, CancellationToken cancellationToken)
    {
        var cartLock = await distributedLock.TryAcquireAsync($"cart:customer:{customerId}", TimeSpan.FromSeconds(10), cancellationToken) ?? throw Busy();
        try
        {
            return await RunAsync(customerId, change, cancellationToken);
        }
        finally
        {
            // It expires on its own, and must not replace the answer: the change may be saved, and the customer would repeat it.
            try { await cartLock.DisposeAsync(); }
            catch (Exception exception) { LogReleaseFailed(logger, exception); }
        }
    }

    private async Task<CartDto> RunAsync(Guid customerId, Func<ICartStore, ICartChangeStore, CancellationToken, Task> change, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var (products, carts) = (scope.ServiceProvider.GetRequiredService<ICartStore>(), scope.ServiceProvider.GetRequiredService<ICartChangeStore>());
                await scope.ServiceProvider.GetRequiredService<ITransactionBoundary>().ExecuteAsync(ct => change(products, carts, ct), OrderActionService.Settings, cancellationToken);
                break;
            }
            // The transaction was rolled back, so nothing has changed.
            catch (Exception exception) when (exception is LockConflictException or ConcurrencyConflictException or DuplicateKeyException)
            {
                if (attempt == MaxAttempts)
                {
                    LogBusy(logger, customerId, attempt, exception);
                    throw Busy();
                }
                LogRepeating(logger, customerId, attempt, exception);
            }
        }
        return await store.ReadAsync(customerId, cancellationToken);
    }

    private static CartException InvalidQuantity() => new("invalid_quantity", 422, "Quantity must be greater than zero.");

    private static CartException Busy() => new("cart_concurrent", 409, "The cart is being updated. Please try again.");

    [LoggerMessage(EventId = 3241, Level = LogLevel.Warning, Message = "Attempt {Attempt} of a cart change for customer {CustomerId} did not complete and is repeated.")]
    private static partial void LogRepeating(ILogger logger, Guid customerId, int attempt, Exception exception);

    [LoggerMessage(EventId = 3242, Level = LogLevel.Warning, Message = "A cart change for customer {CustomerId} was given up after {Attempt} attempts; nothing was saved.")]
    private static partial void LogBusy(ILogger logger, Guid customerId, int attempt, Exception exception);

    [LoggerMessage(EventId = 3243, Level = LogLevel.Warning, Message = "The cart lock in Redis could not be released and will expire. The result of the cart change is not affected.")]
    private static partial void LogReleaseFailed(ILogger logger, Exception exception);
}
