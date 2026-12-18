using Dharma.PoojaSamagri.Application;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// The inventory reads of the staff endpoints, without tracking and without locks. Writing belongs to <c>EfInventoryStore</c>, behind
/// the transaction runner; this class only queries.
/// </summary>
internal sealed class EfInventoryReadStore(DharmaDbContext dbContext) : IInventoryReadStore
{
    public Task<InventoryItemView?> GetItemAsync(Guid productId, CancellationToken cancellationToken = default) =>
        (from product in dbContext.Products.AsNoTracking()
         join shop in dbContext.PoojaShops.AsNoTracking() on product.PoojaShopId equals shop.Id
         join item in dbContext.InventoryItems.AsNoTracking() on product.Id equals item.ProductId into items
         from item in items.DefaultIfEmpty()
         where product.Id == productId
         select new InventoryItemView(product.Id, product.Name, product.Sku, shop.Id, shop.Name,
             item == null ? null : new InventoryRecordView(item.OnHandQuantity, item.ReservedQuantity, item.Unit, item.LowStockThreshold, item.UpdatedAtUtc)))
        .SingleOrDefaultAsync(cancellationToken);

    public async Task<PagedResult<InventoryMovementView>> ListMovementsAsync(Guid productId, InventoryMovementQuery query, bool includeActorNames, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var movements = dbContext.InventoryMovements.AsNoTracking().Where(movement => movement.ProductId == productId);
        if (query.Types.Count > 0)
        {
            var types = query.Types.ToArray();
            movements = movements.Where(movement => types.Contains(movement.Type));
        }
        if (query.From is { } from) movements = movements.Where(movement => movement.OccurredAtUtc >= from);
        if (query.To is { } to) movements = movements.Where(movement => movement.OccurredAtUtc < to);

        var totalCount = await movements.CountAsync(cancellationToken);
        // Unique (ProductId, MovementNumber): a total order, so pages never overlap, served by that index.
        var page = movements.OrderByDescending(movement => movement.MovementNumber).Skip(query.Skip).Take(query.PageSize);
        var items = includeActorNames
            ? await (from movement in page
                     join user in dbContext.IdentityUsers.AsNoTracking() on movement.ActorUserId equals (Guid?)user.Id into users
                     from user in users.DefaultIfEmpty()
                     orderby movement.MovementNumber descending
                     select new InventoryMovementView(movement.Id, movement.MovementNumber, movement.Type, movement.ReasonCode,
                         movement.OnHandBefore, movement.OnHandDelta, movement.OnHandAfter, movement.ReservedDelta, movement.ReservedAfter,
                         movement.ReferenceNumber, movement.Note, movement.ActorType, user == null ? null : user.DisplayName, movement.OccurredAtUtc))
                .ToListAsync(cancellationToken)
            : await page.Select(movement => new InventoryMovementView(movement.Id, movement.MovementNumber, movement.Type, movement.ReasonCode,
                    movement.OnHandBefore, movement.OnHandDelta, movement.OnHandAfter, movement.ReservedDelta, movement.ReservedAfter,
                    movement.ReferenceNumber, movement.Note, movement.ActorType, null, movement.OccurredAtUtc))
                .ToListAsync(cancellationToken);
        return new PagedResult<InventoryMovementView>(items, query.Page, query.PageSize, totalCount);
    }
}
