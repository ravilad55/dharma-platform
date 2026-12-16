using System.Collections.Concurrent;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Tests.Catalog;

public sealed partial class InMemoryCatalogAdminStore : IProductAdminStore
{
    private readonly ConcurrentDictionary<Guid, ProductSnapshot> products = new();

    public ProductSnapshot AddProduct(Guid shopId, string shopName, CategorySnapshot category, string name, string sku,
        decimal price = 10m, ProductApprovalStatus approval = ProductApprovalStatus.Approved, bool active = true, string? imageUrl = null)
    {
        ArgumentNullException.ThrowIfNull(category);
        var now = EntityVersion.Truncate(DateTimeOffset.UtcNow);
        var product = new ProductSnapshot(Guid.NewGuid(), shopId, shopName, true, category.Id, category.Name, category.IsActive,
            name, null, sku, price, "INR", imageUrl, active, true, approval, now, now);
        products[product.Id] = product;
        return product;
    }

    public ProductSnapshot? Product(Guid id) => products.TryGetValue(id, out var product) ? WithCategory(product) : null;

    /// <summary>Every product of the shop, whatever its state: the count the admin shop list shows.</summary>
    public int ProductCountOf(Guid shopId) => products.Values.Count(p => p.ShopId == shopId);

    public Task<PagedResult<ProductSnapshot>> ListProductsAsync(AdminProductQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        IEnumerable<ProductSnapshot> items = products.Values.Select(WithCategory);
        if (query.ShopId is { } shopId) items = items.Where(p => p.ShopId == shopId);
        if (query.CategoryId is { } categoryId) items = items.Where(p => p.CategoryId == categoryId);
        if (query.Status == ProductStatusFilter.Active) items = items.Where(p => p.IsActive);
        if (query.Status == ProductStatusFilter.Inactive) items = items.Where(p => !p.IsActive);
        if (query.Approval is { } approval) items = items.Where(p => p.ApprovalStatus == approval);
        if (query.Search is { } search)
            items = items.Where(p => p.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || p.Sku.Contains(search, StringComparison.OrdinalIgnoreCase));
        items = query.Sort switch
        {
            ProductSort.NameAscending => items.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            ProductSort.NameDescending => items.OrderByDescending(p => p.Name, StringComparer.OrdinalIgnoreCase),
            ProductSort.PriceAscending => items.OrderBy(p => p.Price),
            ProductSort.PriceDescending => items.OrderByDescending(p => p.Price),
            ProductSort.SkuAscending => items.OrderBy(p => p.Sku, StringComparer.OrdinalIgnoreCase),
            _ => items.OrderByDescending(p => p.UpdatedAtUtc)
        };
        var all = items.ToArray();
        return Task.FromResult(new PagedResult<ProductSnapshot>(all.Skip(query.Skip).Take(query.PageSize).ToArray(), query.Page, query.PageSize, all.Length));
    }

    public Task<ProductSnapshot?> GetProductAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(Product(id));

    public Task<bool> SkuExistsAsync(Guid shopId, string sku, Guid? excludingId, CancellationToken cancellationToken = default) =>
        Task.FromResult(products.Values.Any(p => p.ShopId == shopId && string.Equals(p.Sku, sku, StringComparison.OrdinalIgnoreCase) && p.Id != excludingId));

    public Task StageProductCreateAsync(ProductSnapshot product, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(product);
        lock (gate)
        {
            EnsureUniqueSku(product);
            products[product.Id] = product;
        }
        return Task.CompletedTask;
    }

    public Task StageProductUpdateAsync(ProductSnapshot original, ProductSnapshot updated, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(updated);
        lock (gate)
        {
            if (!products.TryGetValue(original.Id, out var current) || current.UpdatedAtUtc != original.UpdatedAtUtc)
                throw new ConcurrencyConflictException("Stale product.");
            EnsureUniqueSku(updated);
            products[original.Id] = updated;
        }
        return Task.CompletedTask;
    }

    private void EnsureUniqueSku(ProductSnapshot product)
    {
        if (products.Values.Any(p => p.Id != product.Id && p.ShopId == product.ShopId && string.Equals(p.Sku, product.Sku, StringComparison.OrdinalIgnoreCase)))
            throw new DuplicateKeyException("Duplicate SKU in shop.");
    }

    private ProductSnapshot WithCategory(ProductSnapshot product) =>
        categories.TryGetValue(product.CategoryId, out var category)
            ? product with { CategoryName = category.Name, CategoryIsActive = category.IsActive }
            : product;

    private partial (int Total, int Active) CountProducts(Guid categoryId)
    {
        var inCategory = products.Values.Where(p => p.CategoryId == categoryId).ToArray();
        return (inCategory.Length, inCategory.Count(p => p.IsActive));
    }
}
