using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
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
        // Names the two hidden types rather than the visible ones, so a type this version does not know is shown and not lost.
        if (!query.IncludeReservations)
            movements = movements.Where(movement => movement.Type != InventoryMovementType.Reserved && movement.Type != InventoryMovementType.Released);
        if (query.From is { } from) movements = movements.Where(movement => movement.OccurredAtUtc >= from);
        if (query.To is { } to) movements = movements.Where(movement => movement.OccurredAtUtc < to);

        var totalCount = await movements.CountAsync(cancellationToken);
        // Unique (ProductId, MovementNumber): a total order, so pages never overlap, served by that index.
        var page = movements.OrderByDescending(movement => movement.MovementNumber).Skip(query.Skip).Take(query.PageSize);
        // Type and actor type are read as the stored text: converting to the enum in the query would throw for a value that a later
        // version wrote, and the whole history would answer 500. Of an order only its number is read, and of a user only the name of staff.
        var rows = await (from movement in page
                          from order in dbContext.Orders.AsNoTracking().Where(order => order.Id == movement.OrderId).DefaultIfEmpty()
                          from user in dbContext.IdentityUsers.AsNoTracking().Where(user => includeActorNames && user.Id == movement.ActorUserId
                              && (movement.ActorType == InventoryActorType.Admin || movement.ActorType == InventoryActorType.Partner)).DefaultIfEmpty()
                          orderby movement.MovementNumber descending
                          select new
                          {
                              movement.Id, movement.MovementNumber, Type = (string)(object)movement.Type, movement.ReasonCode,
                              movement.OnHandBefore, movement.OnHandDelta, movement.OnHandAfter, movement.ReservedDelta, movement.ReservedAfter,
                              movement.ReferenceNumber, movement.Note, ActorType = (string)(object)movement.ActorType,
                              ActorName = user == null ? null : user.DisplayName, movement.OccurredAtUtc,
                              movement.OrderId, OrderNumber = order == null ? null : order.OrderNumber
                          }).ToListAsync(cancellationToken);
        var items = rows.Select(row => new InventoryMovementView(row.Id, row.MovementNumber, InventoryMovementTypeCodes.FromStored(row.Type), row.ReasonCode,
            row.OnHandBefore, row.OnHandDelta, row.OnHandAfter, row.ReservedDelta, row.ReservedAfter, row.ReferenceNumber, row.Note,
            InventoryActorTypeCodes.FromStored(row.ActorType), row.ActorName, row.OccurredAtUtc, row.OrderId, row.OrderNumber)).ToArray();
        return new PagedResult<InventoryMovementView>(items, query.Page, query.PageSize, totalCount);
    }
}
