using Dharma.PoojaSamagri.Application;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

public sealed class EfShopStore(DharmaDbContext dbContext) : IShopStore
{
    public Task<ShopSnapshot?> GetShopAsync(Guid shopId, CancellationToken cancellationToken = default) =>
        Project(dbContext.PoojaShops.AsNoTracking().Where(shop => shop.Id == shopId))
            .SingleOrDefaultAsync(cancellationToken);

    /// <remarks>
    /// Three queries whatever the page size: the filtered count, the page (ORDER BY … LIMIT), and one
    /// grouped product count for the page's shops (an index range on <c>products (PoojaShopId, Sku)</c>).
    /// </remarks>
    public async Task<PagedResult<ShopOverview>> ListShopsAsync(ShopListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var shops = dbContext.PoojaShops.AsNoTracking();
        if (query.OperatedBy is { } operatedBy) shops = shops.Where(shop => shop.OperatedBy == operatedBy);
        if (query.Status != ShopStatusFilter.All)
        {
            // Compared with a parameter so that MySQL sees IsActive = @active (an equality, which keeps
            // IX_pooja_shops_OperatedBy_IsActive_Name in name order) rather than the range 0 <> IsActive.
            var active = query.Status == ShopStatusFilter.Active;
            shops = shops.Where(shop => shop.IsActive == active);
        }
        if (query.OwnerUserId is { } ownerUserId) shops = shops.Where(shop => shop.OwnerUserId == ownerUserId);
        if (query.Search is { } search)
        {
            var pattern = CatalogPaging.ContainsPattern(search);
            shops = shops.Where(shop => EF.Functions.Like(shop.Name, pattern, "\\"));
        }

        var totalCount = await shops.CountAsync(cancellationToken);
        if (totalCount <= query.Skip) return new PagedResult<ShopOverview>([], query.Page, query.PageSize, totalCount);

        var ordered = (query.SortBy, query.Descending) switch
        {
            (ShopSortField.CreatedAt, false) => shops.OrderBy(shop => shop.CreatedAtUtc),
            (ShopSortField.CreatedAt, true) => shops.OrderByDescending(shop => shop.CreatedAtUtc),
            (ShopSortField.UpdatedAt, false) => shops.OrderBy(shop => shop.UpdatedAtUtc),
            (ShopSortField.UpdatedAt, true) => shops.OrderByDescending(shop => shop.UpdatedAtUtc),
            (_, true) => shops.OrderByDescending(shop => shop.Name),
            _ => shops.OrderBy(shop => shop.Name)
        };
        var page = await Project(ordered.ThenBy(shop => shop.Id).Skip(query.Skip).Take(query.PageSize)).ToListAsync(cancellationToken);
        var productCounts = await ProductCountsAsync(page.Select(shop => shop.Id).ToArray(), cancellationToken);
        return new PagedResult<ShopOverview>(
            page.Select(shop => new ShopOverview(shop, productCounts.GetValueOrDefault(shop.Id))).ToArray(),
            query.Page, query.PageSize, totalCount);
    }

    public async Task<ShopOverview?> GetShopOverviewAsync(Guid shopId, CancellationToken cancellationToken = default)
    {
        var shop = await GetShopAsync(shopId, cancellationToken);
        if (shop is null) return null;
        var productCounts = await ProductCountsAsync([shop.Id], cancellationToken);
        return new ShopOverview(shop, productCounts.GetValueOrDefault(shop.Id));
    }

    public async Task<IReadOnlyList<ShopSnapshot>> ListShopsOwnedByAsync(Guid ownerUserId, CancellationToken cancellationToken = default) =>
        await Project(dbContext.PoojaShops.AsNoTracking()
                .Where(shop => shop.OwnerUserId == ownerUserId)
                .OrderBy(shop => shop.Name)
                .ThenBy(shop => shop.Id))
            .ToListAsync(cancellationToken);

    public Task StageShopCreateAsync(ShopSnapshot shop, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(shop);
        dbContext.PoojaShops.Add(new PoojaShopRecord
        {
            Id = shop.Id,
            OperatedBy = shop.OperatedBy,
            OwnerUserId = shop.OwnerUserId,
            Name = shop.Name,
            Description = shop.Description,
            ContactPhone = shop.ContactPhone,
            ContactEmail = shop.ContactEmail,
            City = shop.City,
            IsActive = shop.IsActive,
            CreatedAtUtc = shop.CreatedAtUtc,
            UpdatedAtUtc = shop.UpdatedAtUtc
        });
        return Task.CompletedTask;
    }

    public async Task StageShopUpdateAsync(ShopSnapshot original, ShopSnapshot updated, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(updated);
        var record = await dbContext.PoojaShops.SingleOrDefaultAsync(shop => shop.Id == original.Id, cancellationToken)
            ?? throw new Dharma.SharedKernel.Abstractions.ConcurrencyConflictException("The shop no longer exists.");
        // The UPDATE only matches the row while it still has the version the caller read.
        dbContext.Entry(record).Property(shop => shop.UpdatedAtUtc).OriginalValue = original.UpdatedAtUtc;
        record.OperatedBy = updated.OperatedBy;
        record.OwnerUserId = updated.OwnerUserId;
        record.Name = updated.Name;
        record.Description = updated.Description;
        record.ContactPhone = updated.ContactPhone;
        record.ContactEmail = updated.ContactEmail;
        record.City = updated.City;
        record.IsActive = updated.IsActive;
        record.UpdatedAtUtc = updated.UpdatedAtUtc;
    }

    /// <summary>Products per shop, counted in the database (no product rows are loaded); shops without products are absent.</summary>
    private async Task<Dictionary<Guid, int>> ProductCountsAsync(Guid[] shopIds, CancellationToken cancellationToken)
    {
        if (shopIds.Length == 0) return [];
        return await dbContext.Products.AsNoTracking()
            .Where(product => shopIds.Contains(product.PoojaShopId))
            .GroupBy(product => product.PoojaShopId)
            .Select(group => new { ShopId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.ShopId, row => row.Count, cancellationToken);
    }

    private static IQueryable<ShopSnapshot> Project(IQueryable<PoojaShopRecord> shops) =>
        shops.Select(shop => new ShopSnapshot(
            shop.Id, shop.OwnerUserId, shop.Name, shop.IsActive, shop.CreatedAtUtc, shop.UpdatedAtUtc,
            shop.OperatedBy, shop.Description, shop.ContactPhone, shop.ContactEmail, shop.City));
}
