using System.Data;
using System.Security.Cryptography;
using System.Text;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// The only class that touches the tables of the food cart. Every change holds the lock on the cart row, so the changes of one cart run one after the other.
/// Of outlets and menus it reads nothing but names; whether something can be ordered is decided elsewhere.
/// </summary>
internal sealed class EfFoodCartStore(DharmaDbContext dbContext) : IFoodCartStore
{
    private FoodCartRecord? locked;
    private List<FoodCartItemRecord> lines = [];
    private bool versionIsNew;

    public async Task<StoredFoodCart?> FindAsync(Guid customerId, CancellationToken cancellationToken) =>
        await dbContext.FoodCarts.AsNoTracking().SingleOrDefaultAsync(cart => cart.CustomerId == customerId, cancellationToken) is { } cart
            ? await ReadAsync(cart, await dbContext.FoodCartItems.AsNoTracking().Where(line => line.CartId == cart.Id).ToListAsync(cancellationToken), cancellationToken)
            : null;

    public async Task<StoredFoodCart?> LockAsync(Guid customerId, CancellationToken cancellationToken)
    {
        // With REPEATABLE READ, the lines read after the lock could still be the old ones.
        if (dbContext.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("A food cart is locked only inside a READ COMMITTED transaction.");
        // EF keeps the values of a record that it already tracks, so the values read under the lock would be ignored.
        if (dbContext.ChangeTracker.Entries().Any()) throw new InvalidOperationException("The food cart must be the first thing that a transaction reads.");
        var customer = customerId.ToString();
        if (await dbContext.FoodCarts.FromSql($"SELECT * FROM `food_carts` WHERE `CustomerId` = {customer} FOR UPDATE").ToListAsync(cancellationToken) is not [var cart]) return null;
        locked = cart;
        lines = await dbContext.FoodCartItems.Where(line => line.CartId == cart.Id).ToListAsync(cancellationToken);
        return await ReadAsync(cart, lines, cancellationToken);
    }

    public void StageNewCart(Guid customerId, Guid outletId, DateTimeOffset now)
    {
        if (locked is not null) throw new InvalidOperationException("This customer has a cart already.");
        locked = new FoodCartRecord { Id = Guid.NewGuid(), CustomerId = customerId, OutletId = outletId, Version = 1, LastActivityAtUtc = now, CreatedAtUtc = now };
        versionIsNew = true;
        dbContext.FoodCarts.Add(locked);
    }

    public void StageLine(Guid itemId, Guid variantId, IReadOnlyCollection<Guid> addOnIds, int quantity, FoodMoney unitPrice, DateTimeOffset now)
    {
        var line = new FoodCartItemRecord
        {
            Id = Guid.NewGuid(), CartId = Changed(now).Id, ItemId = itemId, VariantId = variantId, ChoiceKey = KeyOf(variantId, addOnIds), Quantity = quantity,
            AddedUnitPriceMinor = unitPrice.MinorUnits, CreatedAtUtc = now, UpdatedAtUtc = now
        };
        lines.Add(line);
        dbContext.FoodCartItems.Add(line);
        dbContext.FoodCartItemAddOns.AddRange(addOnIds.Select(addOnId => new FoodCartItemAddOnRecord { CartItemId = line.Id, AddOnId = addOnId }));
    }

    public void StageQuantity(Guid lineId, int quantity, DateTimeOffset now)
    {
        Changed(now);
        var line = lines.Single(line => line.Id == lineId);
        (line.Quantity, line.UpdatedAtUtc) = (quantity, now);
    }

    public void StageRemoval(Guid lineId, DateTimeOffset now)
    {
        var cart = Changed(now);
        var line = lines.Single(line => line.Id == lineId);
        lines.Remove(line);
        // The database removes its add-ons with it.
        dbContext.FoodCartItems.Remove(line);
        if (lines.Count == 0) cart.OutletId = null;
    }

    public void StageReset(Guid? outletId, DateTimeOffset now)
    {
        Changed(now).OutletId = outletId;
        dbContext.FoodCartItems.RemoveRange(lines);
        lines = [];
    }

    /// <summary>Every change counts as activity. The version grows once for each transaction.</summary>
    private FoodCartRecord Changed(DateTimeOffset now)
    {
        var cart = locked ?? throw new InvalidOperationException("The food cart must be locked in this transaction before it is changed.");
        if (!versionIsNew) (cart.Version, versionIsNew) = (cart.Version + 1, true);
        cart.LastActivityAtUtc = now;
        return cart;
    }

    private async Task<StoredFoodCart> ReadAsync(FoodCartRecord cart, List<FoodCartItemRecord> rows, CancellationToken cancellationToken)
    {
        if (cart.OutletId is not { } outletId) return new StoredFoodCart(null, null, cart.Version, cart.LastActivityAtUtc, []);
        var outletName = await dbContext.FoodOutlets.AsNoTracking().Where(outlet => outlet.Id == outletId).Select(outlet => outlet.Name).SingleAsync(cancellationToken);
        var names = await (from line in dbContext.FoodCartItems.AsNoTracking()
                           join item in dbContext.FoodMenuItems on line.ItemId equals item.Id
                           join variant in dbContext.FoodItemVariants on line.VariantId equals variant.Id
                           where line.CartId == cart.Id
                           select new { line.Id, Item = item.Name, Variant = variant.Name }).ToDictionaryAsync(name => name.Id, cancellationToken);
        var addOns = (await (from choice in dbContext.FoodCartItemAddOns.AsNoTracking()
                             join line in dbContext.FoodCartItems on choice.CartItemId equals line.Id
                             join addOn in dbContext.FoodAddOns on choice.AddOnId equals addOn.Id
                             where line.CartId == cart.Id
                             orderby addOn.Name, addOn.Id
                             select new { choice.CartItemId, addOn.Id, addOn.Name }).ToListAsync(cancellationToken)).ToLookup(addOn => addOn.CartItemId);
        return new StoredFoodCart(outletId, outletName, cart.Version, cart.LastActivityAtUtc, [.. rows.OrderBy(row => row.CreatedAtUtc).ThenBy(row => row.Id).Select(row =>
            new StoredFoodCartLine(row.Id, row.ItemId, names[row.Id].Item, row.VariantId, names[row.Id].Variant,
                [.. addOns[row.Id].Select(addOn => new FoodCartAddOn(addOn.Id, addOn.Name))], row.Quantity, FoodMoney.FromMinorUnits(row.AddedUnitPriceMinor)))]);
    }

    private static string KeyOf(Guid variantId, IReadOnlyCollection<Guid> addOnIds) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(string.Join(',', addOnIds.Order().Prepend(variantId)))));
}
