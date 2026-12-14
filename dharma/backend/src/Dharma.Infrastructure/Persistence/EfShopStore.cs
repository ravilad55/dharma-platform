using Dharma.PoojaSamagri.Application;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

public sealed class EfShopStore(DharmaDbContext dbContext) : IShopStore
{
    public Task<ShopSnapshot?> GetShopAsync(Guid shopId, CancellationToken cancellationToken = default) =>
        dbContext.PoojaShops.AsNoTracking()
            .Where(shop => shop.Id == shopId)
            .Select(shop => new ShopSnapshot(shop.Id, shop.OwnerUserId, shop.Name, shop.IsActive, shop.CreatedAtUtc, shop.UpdatedAtUtc))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<PagedResult<ShopSnapshot>> ListShopsAsync(ShopListQuery query, CancellationToken cancellationToken = default)
    {
        var shops = dbContext.PoojaShops.AsNoTracking();
        var totalCount = await shops.CountAsync(cancellationToken);
        var items = await shops
            .OrderBy(shop => shop.Name)
            .ThenBy(shop => shop.Id)
            .Skip(query.Skip)
            .Take(query.PageSize)
            .Select(shop => new ShopSnapshot(shop.Id, shop.OwnerUserId, shop.Name, shop.IsActive, shop.CreatedAtUtc, shop.UpdatedAtUtc))
            .ToListAsync(cancellationToken);
        return new PagedResult<ShopSnapshot>(items, query.Page, query.PageSize, totalCount);
    }

    public async Task<IReadOnlyList<ShopSnapshot>> ListShopsOwnedByAsync(Guid ownerUserId, CancellationToken cancellationToken = default) =>
        await dbContext.PoojaShops.AsNoTracking()
            .Where(shop => shop.OwnerUserId == ownerUserId)
            .OrderBy(shop => shop.Name)
            .ThenBy(shop => shop.Id)
            .Select(shop => new ShopSnapshot(shop.Id, shop.OwnerUserId, shop.Name, shop.IsActive, shop.CreatedAtUtc, shop.UpdatedAtUtc))
            .ToListAsync(cancellationToken);
}
