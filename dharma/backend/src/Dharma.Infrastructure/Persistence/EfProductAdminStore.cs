using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <summary>Product administration over <c>products</c>: every state, filterable by shop.</summary>
public sealed class EfProductAdminStore(DharmaDbContext dbContext) : IProductAdminStore
{
    public async Task<PagedResult<ProductSnapshot>> ListProductsAsync(AdminProductQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var products = dbContext.Products.AsNoTracking();
        if (query.ShopId is { } shopId) products = products.Where(product => product.PoojaShopId == shopId);
        if (query.CategoryId is { } categoryId) products = products.Where(product => product.CategoryId == categoryId);
        if (query.Status == ProductStatusFilter.Active) products = products.Where(product => product.IsActive);
        if (query.Status == ProductStatusFilter.Inactive) products = products.Where(product => !product.IsActive);
        if (query.Approval is { } approval) products = products.Where(product => product.ApprovalStatus == approval);
        if (query.Search is { } search)
        {
            var pattern = CatalogPaging.ContainsPattern(search);
            products = products.Where(product => EF.Functions.Like(product.Name, pattern, "\\") || EF.Functions.Like(product.Sku, pattern, "\\"));
        }

        var totalCount = await products.CountAsync(cancellationToken);
        var ordered = query.Sort switch
        {
            ProductSort.NameAscending => products.OrderBy(product => product.Name).ThenBy(product => product.Id),
            ProductSort.NameDescending => products.OrderByDescending(product => product.Name).ThenBy(product => product.Id),
            ProductSort.PriceAscending => products.OrderBy(product => product.Price).ThenBy(product => product.Id),
            ProductSort.PriceDescending => products.OrderByDescending(product => product.Price).ThenBy(product => product.Id),
            ProductSort.SkuAscending => products.OrderBy(product => product.Sku).ThenBy(product => product.Id),
            _ => products.OrderByDescending(product => product.UpdatedAtUtc).ThenBy(product => product.Id)
        };
        var items = await Project(ordered.Skip(query.Skip).Take(query.PageSize)).ToListAsync(cancellationToken);
        return new PagedResult<ProductSnapshot>(items, query.Page, query.PageSize, totalCount);
    }

    public Task<ProductSnapshot?> GetProductAsync(Guid id, CancellationToken cancellationToken = default) =>
        Project(dbContext.Products.AsNoTracking().Where(product => product.Id == id)).SingleOrDefaultAsync(cancellationToken);

    public Task<bool> SkuExistsAsync(Guid shopId, string sku, Guid? excludingId, CancellationToken cancellationToken = default) =>
        dbContext.Products.AsNoTracking()
            .AnyAsync(product => product.PoojaShopId == shopId && product.Sku == sku && (excludingId == null || product.Id != excludingId), cancellationToken);

    public Task StageProductCreateAsync(ProductSnapshot product, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(product);
        dbContext.Products.Add(new ProductRecord
        {
            Id = product.Id,
            PoojaShopId = product.ShopId,
            CategoryId = product.CategoryId,
            Name = product.Name,
            Description = product.Description,
            Price = product.Price,
            Currency = product.Currency,
            Sku = product.Sku,
            ImageUrl = product.ImageUrl,
            IsActive = product.IsActive,
            IsAvailable = product.IsAvailable,
            ApprovalStatus = product.ApprovalStatus,
            CreatedAtUtc = product.CreatedAtUtc,
            UpdatedAtUtc = product.UpdatedAtUtc
        });
        return Task.CompletedTask;
    }

    public async Task StageProductUpdateAsync(ProductSnapshot original, ProductSnapshot updated, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(updated);
        var record = await dbContext.Products.SingleOrDefaultAsync(product => product.Id == original.Id, cancellationToken)
            ?? throw new ConcurrencyConflictException("The product no longer exists.");
        // The UPDATE only matches the row while it still has the version the caller read.
        dbContext.Entry(record).Property(product => product.UpdatedAtUtc).OriginalValue = original.UpdatedAtUtc;
        record.CategoryId = updated.CategoryId;
        record.Name = updated.Name;
        record.Description = updated.Description;
        record.Price = updated.Price;
        record.Sku = updated.Sku;
        record.ImageUrl = updated.ImageUrl;
        record.IsActive = updated.IsActive;
        record.IsAvailable = updated.IsAvailable;
        record.ApprovalStatus = updated.ApprovalStatus;
        record.UpdatedAtUtc = updated.UpdatedAtUtc;
    }

    private static IQueryable<ProductSnapshot> Project(IQueryable<ProductRecord> products) =>
        products.Select(product => new ProductSnapshot(
            product.Id, product.PoojaShopId, product.Shop.Name, product.Shop.IsActive,
            product.CategoryId, product.Category.Name, product.Category.IsActive,
            product.Name, product.Description, product.Sku, product.Price, product.Currency, product.ImageUrl,
            product.IsActive, product.IsAvailable, product.ApprovalStatus, product.CreatedAtUtc, product.UpdatedAtUtc));
}
