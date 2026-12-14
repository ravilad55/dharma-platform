using Dharma.PoojaSamagri.Application;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <summary>Category administration over <c>product_categories</c>, inactive rows included.</summary>
public sealed class EfCategoryAdminStore(DharmaDbContext dbContext) : ICategoryAdminStore
{
    public async Task<PagedResult<CategorySnapshot>> ListCategoriesAsync(AdminCategoryQuery query, CancellationToken cancellationToken = default)
    {
        var categories = dbContext.ProductCategories.AsNoTracking();
        if (query.Status == CategoryStatusFilter.Active) categories = categories.Where(category => category.IsActive);
        if (query.Status == CategoryStatusFilter.Inactive) categories = categories.Where(category => !category.IsActive);
        if (query.Search is { } search)
        {
            var pattern = CatalogPaging.ContainsPattern(search);
            categories = categories.Where(category => EF.Functions.Like(category.Name, pattern, "\\"));
        }

        var totalCount = await categories.CountAsync(cancellationToken);
        var ordered = query.Sort switch
        {
            CategorySort.NameAscending => categories.OrderBy(category => category.Name).ThenBy(category => category.Id),
            CategorySort.NameDescending => categories.OrderByDescending(category => category.Name).ThenBy(category => category.Id),
            CategorySort.UpdatedNewest => categories.OrderByDescending(category => category.UpdatedAtUtc).ThenBy(category => category.Id),
            _ => categories.OrderBy(category => category.SortOrder).ThenBy(category => category.Name).ThenBy(category => category.Id)
        };
        var items = await Project(ordered.Skip(query.Skip).Take(query.PageSize)).ToListAsync(cancellationToken);
        return new PagedResult<CategorySnapshot>(items, query.Page, query.PageSize, totalCount);
    }

    public Task<CategorySnapshot?> GetCategoryAsync(Guid id, CancellationToken cancellationToken = default) =>
        Project(dbContext.ProductCategories.AsNoTracking().Where(category => category.Id == id)).SingleOrDefaultAsync(cancellationToken);

    // MySQL's default collation compares case-insensitively, matching the unique Name index.
    public Task<bool> CategoryNameExistsAsync(string name, Guid? excludingId, CancellationToken cancellationToken = default) =>
        dbContext.ProductCategories.AsNoTracking()
            .AnyAsync(category => category.Name == name && (excludingId == null || category.Id != excludingId), cancellationToken);

    public Task StageCategoryCreateAsync(CategorySnapshot category, CancellationToken cancellationToken = default)
    {
        dbContext.ProductCategories.Add(new ProductCategoryRecord
        {
            Id = category.Id,
            Name = category.Name,
            Description = category.Description,
            SortOrder = category.SortOrder,
            IsActive = category.IsActive,
            CreatedAtUtc = category.CreatedAtUtc,
            UpdatedAtUtc = category.UpdatedAtUtc
        });
        return Task.CompletedTask;
    }

    public async Task StageCategoryUpdateAsync(CategorySnapshot original, CategorySnapshot updated, CancellationToken cancellationToken = default)
    {
        var record = await dbContext.ProductCategories.SingleOrDefaultAsync(category => category.Id == original.Id, cancellationToken)
            ?? throw new Dharma.SharedKernel.Abstractions.ConcurrencyConflictException("The category no longer exists.");
        // The UPDATE only matches the row while it still has the version the caller read.
        dbContext.Entry(record).Property(category => category.UpdatedAtUtc).OriginalValue = original.UpdatedAtUtc;
        record.Name = updated.Name;
        record.Description = updated.Description;
        record.SortOrder = updated.SortOrder;
        record.IsActive = updated.IsActive;
        record.UpdatedAtUtc = updated.UpdatedAtUtc;
    }

    private IQueryable<CategorySnapshot> Project(IQueryable<ProductCategoryRecord> categories) =>
        categories.Select(category => new CategorySnapshot(
            category.Id, category.Name, category.Description, category.SortOrder, category.IsActive,
            category.CreatedAtUtc, category.UpdatedAtUtc,
            dbContext.Products.Count(product => product.CategoryId == category.Id),
            dbContext.Products.Count(product => product.CategoryId == category.Id && product.IsActive)));
}
