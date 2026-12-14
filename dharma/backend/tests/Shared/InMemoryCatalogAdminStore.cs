using System.Collections.Concurrent;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Tests.Catalog;

/// <summary>
/// Catalog administration store for database-free tests. Like MySQL it rejects a staged change
/// whose concurrency token (<c>UpdatedAtUtc</c>) no longer matches, and duplicate category names
/// (case-insensitive) or SKUs within a shop.
/// </summary>
public sealed partial class InMemoryCatalogAdminStore : ICategoryAdminStore
{
    private readonly object gate = new();
    private readonly ConcurrentDictionary<Guid, CategorySnapshot> categories = new();

    public CategorySnapshot AddCategory(string name, bool active = true, int sortOrder = 0)
    {
        var now = EntityVersion.Truncate(DateTimeOffset.UtcNow);
        var category = new CategorySnapshot(Guid.NewGuid(), name, null, sortOrder, active, now, now);
        categories[category.Id] = category;
        return category;
    }

    public CategorySnapshot? Category(Guid id) => categories.GetValueOrDefault(id);

    public Task<PagedResult<CategorySnapshot>> ListCategoriesAsync(AdminCategoryQuery query, CancellationToken cancellationToken = default)
    {
        IEnumerable<CategorySnapshot> items = categories.Values.Select(WithCounts);
        if (query.Status == CategoryStatusFilter.Active) items = items.Where(c => c.IsActive);
        if (query.Status == CategoryStatusFilter.Inactive) items = items.Where(c => !c.IsActive);
        if (query.Search is { } search) items = items.Where(c => c.Name.Contains(search, StringComparison.OrdinalIgnoreCase));
        items = query.Sort switch
        {
            CategorySort.NameAscending => items.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase),
            CategorySort.NameDescending => items.OrderByDescending(c => c.Name, StringComparer.OrdinalIgnoreCase),
            CategorySort.UpdatedNewest => items.OrderByDescending(c => c.UpdatedAtUtc),
            _ => items.OrderBy(c => c.SortOrder).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
        };
        var all = items.ToArray();
        return Task.FromResult(new PagedResult<CategorySnapshot>(all.Skip(query.Skip).Take(query.PageSize).ToArray(), query.Page, query.PageSize, all.Length));
    }

    public Task<CategorySnapshot?> GetCategoryAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(categories.TryGetValue(id, out var category) ? WithCounts(category) : null);

    public Task<bool> CategoryNameExistsAsync(string name, Guid? excludingId, CancellationToken cancellationToken = default) =>
        Task.FromResult(categories.Values.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase) && c.Id != excludingId));

    public Task StageCategoryCreateAsync(CategorySnapshot category, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (categories.Values.Any(c => string.Equals(c.Name, category.Name, StringComparison.OrdinalIgnoreCase)))
                throw new DuplicateKeyException("Duplicate category name.");
            categories[category.Id] = category with { ProductCount = 0, ActiveProductCount = 0 };
        }
        return Task.CompletedTask;
    }

    public Task StageCategoryUpdateAsync(CategorySnapshot original, CategorySnapshot updated, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (!categories.TryGetValue(original.Id, out var current) || current.UpdatedAtUtc != original.UpdatedAtUtc)
                throw new ConcurrencyConflictException("Stale category.");
            if (categories.Values.Any(c => c.Id != updated.Id && string.Equals(c.Name, updated.Name, StringComparison.OrdinalIgnoreCase)))
                throw new DuplicateKeyException("Duplicate category name.");
            categories[original.Id] = updated with { ProductCount = 0, ActiveProductCount = 0 };
        }
        return Task.CompletedTask;
    }

    private CategorySnapshot WithCounts(CategorySnapshot category)
    {
        var (total, active) = CountProducts(category.Id);
        return category with { ProductCount = total, ActiveProductCount = active };
    }

    private partial (int Total, int Active) CountProducts(Guid categoryId);
}
