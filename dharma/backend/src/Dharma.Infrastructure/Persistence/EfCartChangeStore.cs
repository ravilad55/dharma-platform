using Dharma.Order.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// Changes the cart that the caller's transaction has locked (doc 28-C §8.3). The cart row is locked by the same statement as in
/// <see cref="EfOrderCheckoutStore"/>, so a change and a checkout of one cart run one after the other. Lines need no lock of their own,
/// because everything that writes them holds the cart row.
/// </summary>
internal sealed class EfCartChangeStore(DharmaDbContext dbContext, TransactionLockRegistry locks) : ICartChangeStore
{
    private CartRecord? lockedCart;

    public async Task<LockedCartHeader?> LockCartAsync(Guid customerId, CancellationToken cancellationToken)
    {
        BeforeCartLock();
        return await ReadLockedAsync(customerId, cancellationToken) is { } cart ? new LockedCartHeader(cart.ShopId) : null;
    }

    /// <remarks>
    /// There is no row to lock before the insert, and <c>READ COMMITTED</c> locks no gap. The unique index decides: a second insert waits
    /// for the first transaction and then fails, and nothing of it remains.
    /// </remarks>
    public async Task CreateCartAsync(Guid customerId, Guid shopId, string currency, CancellationToken cancellationToken)
    {
        BeforeCartLock();
        var now = DateTimeOffset.UtcNow;
        var cart = new CartRecord { Id = Guid.NewGuid(), CustomerId = customerId, ShopId = shopId, Currency = currency, CreatedAtUtc = now, UpdatedAtUtc = now };
        dbContext.Carts.Add(cart);
        try { await dbContext.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception) when (exception.InnerException is MySqlException { ErrorCode: MySqlErrorCode.DuplicateKeyEntry })
        {
            throw new DuplicateKeyException("Another request has created the cart of this customer.", exception);
        }
        // As for a new order (doc 28-C §5): the insert holds the row already, but only a locking read shows that it exists.
        if ((await ReadLockedAsync(customerId, cancellationToken))?.Id != cart.Id)
            throw new InvalidOperationException("The new cart was saved, but cannot be read back in its transaction.");
    }

    public Task<Guid?> GetItemProductIdAsync(Guid itemId, CancellationToken cancellationToken) =>
        Lines().Where(line => line.Id == itemId).Select(line => (Guid?)line.ProductId).SingleOrDefaultAsync(cancellationToken);

    public async Task<bool> TryBindEmptyCartAsync(Guid shopId, string currency, CancellationToken cancellationToken)
    {
        if (await Lines().AnyAsync(cancellationToken)) return false;
        (lockedCart!.ShopId, lockedCart.Currency, lockedCart.UpdatedAtUtc) = (shopId, currency, DateTimeOffset.UtcNow);
        return true;
    }

    public async Task AddOrIncreaseItemAsync(CartProductData product, int quantity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(product);
        var item = await Lines().SingleOrDefaultAsync(line => line.ProductId == product.Id, cancellationToken);
        var (cart, now) = (lockedCart!, DateTimeOffset.UtcNow);
        if (item is null) dbContext.CartItems.Add(new CartItemRecord { Id = Guid.NewGuid(), CartId = cart.Id, ProductId = product.Id, Quantity = quantity, UnitPrice = product.Price, Currency = product.Currency, CreatedAtUtc = now, UpdatedAtUtc = now });
        else { item.Quantity += quantity; item.UpdatedAtUtc = now; }
        cart.UpdatedAtUtc = now;
    }

    public async Task UpdateItemAsync(Guid itemId, int quantity, CancellationToken cancellationToken)
    {
        var item = await Lines().SingleAsync(line => line.Id == itemId, cancellationToken);
        (item.Quantity, item.UpdatedAtUtc) = (quantity, DateTimeOffset.UtcNow);
    }

    public async Task AcceptPriceAsync(Guid itemId, decimal unitPrice, CancellationToken cancellationToken)
    {
        var item = await Lines().SingleAsync(line => line.Id == itemId, cancellationToken);
        if (item.UnitPrice != unitPrice) (item.UnitPrice, item.UpdatedAtUtc) = (unitPrice, DateTimeOffset.UtcNow);
    }

    public async Task RemoveItemAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var lines = await Lines().ToListAsync(cancellationToken);
        dbContext.CartItems.Remove(lines.Single(line => line.Id == itemId));
        if (lines.Count == 1) UnbindShop();
    }

    public async Task ClearItemsAsync(CancellationToken cancellationToken)
    {
        dbContext.CartItems.RemoveRange(await Lines().ToListAsync(cancellationToken));
        UnbindShop();
    }

    /// <summary>For a cart that this transaction empties. Both are saved together or not at all.</summary>
    private void UnbindShop()
    {
        if (lockedCart!.ShopId is null) return;
        (lockedCart.ShopId, lockedCart.UpdatedAtUtc) = (null, DateTimeOffset.UtcNow);
    }

    private void BeforeCartLock()
    {
        locks.RequireReadCommitted();
        locks.BeforeCartLock();
        // EF keeps the values of a record that it already tracks, so the values read under the lock would be ignored.
        if (dbContext.ChangeTracker.Entries<CartRecord>().Any() || dbContext.ChangeTracker.Entries<CartItemRecord>().Any())
            throw new InvalidOperationException("The cart must not be loaded before it is locked.");
    }

    private async Task<CartRecord?> ReadLockedAsync(Guid customerId, CancellationToken cancellationToken)
    {
        var customer = customerId.ToString();
        if (await dbContext.Carts.FromSql($"SELECT * FROM `carts` WHERE `CustomerId` = {customer} FOR UPDATE").ToListAsync(cancellationToken) is not [var cart]) return null;
        locks.CartLocked(cart.Id);
        return lockedCart = cart;
    }

    /// <summary>The only way to a line: the registry must confirm first that this transaction holds the cart.</summary>
    private IQueryable<CartItemRecord> Lines()
    {
        if (lockedCart is not { Id: var cart } || !locks.HoldsCart(cart)) throw new InvalidOperationException("The cart must be locked in this transaction before its lines are read or changed.");
        return dbContext.CartItems.Where(line => line.CartId == cart);
    }
}
