using Dharma.SharedKernel.Abstractions;

namespace Dharma.PoojaSamagri.Application;

/// <summary>A product category as administrators see it, inactive ones included.</summary>
public sealed record AdminCategoryDto(
    Guid Id,
    string Name,
    string? Description,
    int SortOrder,
    bool IsActive,
    int ProductCount,
    int ActiveProductCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string Version);

/// <summary>Create or replace request. <c>IsActive</c> is read on create only; use activate/deactivate afterwards.</summary>
public sealed record CategoryInput(string? Name, string? Description, int? SortOrder, bool? IsActive = null);

/// <summary>A row of <c>product_categories</c> with its product counts.</summary>
public sealed record CategorySnapshot(
    Guid Id,
    string Name,
    string? Description,
    int SortOrder,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    int ProductCount = 0,
    int ActiveProductCount = 0);

public enum CategoryStatusFilter { All, Active, Inactive }

public enum CategorySort { SortOrder, NameAscending, NameDescending, UpdatedNewest }

public sealed record AdminCategoryQuery
{
    public int Page { get; }
    public int PageSize { get; }
    public string? Search { get; }
    public CategoryStatusFilter Status { get; }
    public CategorySort Sort { get; }
    public int Skip => (Page - 1) * PageSize;

    private AdminCategoryQuery(int page, int pageSize, string? search, CategoryStatusFilter status, CategorySort sort)
    {
        Page = page;
        PageSize = pageSize;
        Search = search;
        Status = status;
        Sort = sort;
    }

    private static readonly Dictionary<string, CategorySort> SortNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sortOrder"] = CategorySort.SortOrder,
        ["name"] = CategorySort.NameAscending,
        ["-name"] = CategorySort.NameDescending,
        ["-updatedAt"] = CategorySort.UpdatedNewest
    };

    private static readonly Dictionary<string, CategoryStatusFilter> StatusNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["all"] = CategoryStatusFilter.All,
        ["active"] = CategoryStatusFilter.Active,
        ["inactive"] = CategoryStatusFilter.Inactive
    };

    /// <summary>
    /// search: part of the name; status: all (default), active or inactive; sort: sortOrder (default),
    /// name, -name or -updatedAt.
    /// </summary>
    public static AdminCategoryQuery Create(int page = 1, int pageSize = 20, string? search = null, string? status = null, string? sort = null)
    {
        CatalogPaging.Validate(page, pageSize, search, "categories_query_invalid");
        var parsedStatus = CategoryStatusFilter.All;
        if (!string.IsNullOrWhiteSpace(status) && !StatusNames.TryGetValue(status.Trim(), out parsedStatus))
            throw new CatalogAdminException("categories_query_invalid", 400, "Use status all, active or inactive.");
        var parsedSort = CategorySort.SortOrder;
        if (!string.IsNullOrWhiteSpace(sort) && !SortNames.TryGetValue(sort.Trim(), out parsedSort))
            throw new CatalogAdminException("categories_query_invalid", 400, "Use sort sortOrder, name, -name or -updatedAt.");
        return new AdminCategoryQuery(page, pageSize, string.IsNullOrWhiteSpace(search) ? null : search.Trim(), parsedStatus, parsedSort);
    }
}

public interface ICategoryAdminStore
{
    Task<PagedResult<CategorySnapshot>> ListCategoriesAsync(AdminCategoryQuery query, CancellationToken cancellationToken = default);
    Task<CategorySnapshot?> GetCategoryAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>Whether another category already uses the name (compared case-insensitively).</summary>
    Task<bool> CategoryNameExistsAsync(string name, Guid? excludingId, CancellationToken cancellationToken = default);
    Task StageCategoryCreateAsync(CategorySnapshot category, CancellationToken cancellationToken = default);
    /// <summary>
    /// Stages the change so that it is saved only if the row still has <paramref name="original"/>'s
    /// <c>UpdatedAtUtc</c> (the concurrency token); otherwise the save fails with a conflict.
    /// </summary>
    Task StageCategoryUpdateAsync(CategorySnapshot original, CategorySnapshot updated, CancellationToken cancellationToken = default);
}

public interface ICategoryAdministrationService
{
    Task<PagedResult<AdminCategoryDto>> ListAsync(AdminCategoryQuery query, CancellationToken cancellationToken = default);
    Task<AdminCategoryDto?> GetAsync(Guid id, CancellationToken cancellationToken = default);
    Task<AdminCategoryDto> CreateAsync(AuditActor actor, CategoryInput input, CancellationToken cancellationToken = default);
    Task<AdminCategoryDto> UpdateAsync(AuditActor actor, Guid id, CategoryInput input, string? ifMatch, CancellationToken cancellationToken = default);
    Task<AdminCategoryDto> SetActiveAsync(AuditActor actor, Guid id, bool active, string? ifMatch, CancellationToken cancellationToken = default);
}

/// <summary>
/// Category management for central administrators (shop owners only pick from active categories).
/// Categories are never deleted (products reference them with a restricting foreign key):
/// deactivating one hides its products from customers until it is activated again.
/// </summary>
public sealed class CategoryAdministrationService(ICategoryAdminStore store, AuditedCatalogOperation operation) : ICategoryAdministrationService
{
    public const string TargetType = "product_category";
    public const string CreateAction = "catalog.category.create";
    public const string UpdateAction = "catalog.category.update";
    public const string ActivateAction = "catalog.category.activate";
    public const string DeactivateAction = "catalog.category.deactivate";
    public const int MaxNameLength = 100;
    public const int MaxDescriptionLength = 500;
    public const int MaxSortOrder = 9999;

    public async Task<PagedResult<AdminCategoryDto>> ListAsync(AdminCategoryQuery query, CancellationToken cancellationToken = default)
    {
        var page = await store.ListCategoriesAsync(query, cancellationToken);
        return new PagedResult<AdminCategoryDto>(page.Items.Select(ToDto).ToArray(), query.Page, query.PageSize, page.TotalCount);
    }

    public async Task<AdminCategoryDto?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        await store.GetCategoryAsync(id, cancellationToken) is { } category ? ToDto(category) : null;

    public Task<AdminCategoryDto> CreateAsync(AuditActor actor, CategoryInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var (name, description, sortOrder) = Validate(input);
        var id = Guid.NewGuid();
        return operation.RunAsync(actor, CreateAction, TargetType, id, "category_name_taken", async (audit, ct) =>
        {
            await EnsureNameAvailableAsync(name, null, ct);
            var now = EntityVersion.Truncate(audit.Now);
            var created = new CategorySnapshot(id, name, description, sortOrder, input.IsActive ?? true, now, now);
            await store.StageCategoryCreateAsync(created, ct);
            audit.Succeeded(null, AuditValues(created));
            return ToDto(created);
        }, cancellationToken);
    }

    public Task<AdminCategoryDto> UpdateAsync(AuditActor actor, Guid id, CategoryInput input, string? ifMatch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        RequireIfMatch(ifMatch);
        var (name, description, sortOrder) = Validate(input);
        return operation.RunAsync(actor, UpdateAction, TargetType, id, "category_name_taken", async (audit, ct) =>
        {
            var current = await LoadForChangeAsync(id, ifMatch, ct);
            if (!string.Equals(current.Name, name, StringComparison.Ordinal))
                await EnsureNameAvailableAsync(name, id, ct);
            if (current.Name == name && current.Description == description && current.SortOrder == sortOrder)
                return ToDto(current); // nothing changed: no write, no audit record

            var updated = current with { Name = name, Description = description, SortOrder = sortOrder, UpdatedAtUtc = EntityVersion.Next(current.UpdatedAtUtc, audit.Now) };
            await store.StageCategoryUpdateAsync(current, updated, ct);
            audit.Succeeded(AuditValues(current), AuditValues(updated));
            return ToDto(updated);
        }, cancellationToken);
    }

    public Task<AdminCategoryDto> SetActiveAsync(AuditActor actor, Guid id, bool active, string? ifMatch, CancellationToken cancellationToken = default)
    {
        RequireIfMatch(ifMatch);
        return operation.RunAsync(actor, active ? ActivateAction : DeactivateAction, TargetType, id, "category_name_taken", async (audit, ct) =>
        {
            var current = await LoadForChangeAsync(id, ifMatch, ct);
            if (current.IsActive == active) return ToDto(current);

            var updated = current with { IsActive = active, UpdatedAtUtc = EntityVersion.Next(current.UpdatedAtUtc, audit.Now) };
            await store.StageCategoryUpdateAsync(current, updated, ct);
            audit.Succeeded(AuditValues(current), AuditValues(updated));
            return ToDto(updated);
        }, cancellationToken);
    }

    private async Task<CategorySnapshot> LoadForChangeAsync(Guid id, string? ifMatch, CancellationToken cancellationToken)
    {
        var current = await store.GetCategoryAsync(id, cancellationToken)
            ?? throw new CatalogAdminException("category_not_found", 404, "The category was not found.");
        if (!EntityVersion.Matches(ifMatch, current.UpdatedAtUtc))
            throw new CatalogAdminException("version_mismatch", 412, "This category was changed by someone else. Reload it and try again.", audited: true);
        return current;
    }

    private async Task EnsureNameAvailableAsync(string name, Guid? excludingId, CancellationToken cancellationToken)
    {
        if (await store.CategoryNameExistsAsync(name, excludingId, cancellationToken))
            throw new CatalogAdminException("category_name_taken", 409, "Another category already uses this name.", audited: true,
                errors: new Dictionary<string, string[]>(StringComparer.Ordinal) { ["name"] = ["Another category already uses this name."] });
    }

    internal static void RequireIfMatch(string? ifMatch)
    {
        if (EntityVersion.FromIfMatch(ifMatch) is null)
            throw new CatalogAdminException("precondition_required", 428, "Send the current version in the If-Match header.");
    }

    private static (string Name, string? Description, int SortOrder) Validate(CategoryInput input)
    {
        var errors = new FieldErrors("category_invalid");
        var name = errors.RequiredText("name", input.Name, MaxNameLength, "Name");
        var description = errors.OptionalText("description", input.Description, MaxDescriptionLength, "Description");
        var sortOrder = input.SortOrder ?? 0;
        if (sortOrder is < 0 or > MaxSortOrder) errors.Add("sortOrder", $"Sort order must be between 0 and {MaxSortOrder}.");
        errors.ThrowIfAny();
        return (name, description, sortOrder);
    }

    private static Dictionary<string, string?> AuditValues(CategorySnapshot category) => new(StringComparer.Ordinal)
    {
        ["name"] = category.Name,
        ["sortOrder"] = category.SortOrder.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["isActive"] = category.IsActive ? "true" : "false"
    };

    public static AdminCategoryDto ToDto(CategorySnapshot category) => new(
        category.Id, category.Name, category.Description, category.SortOrder, category.IsActive,
        category.ProductCount, category.ActiveProductCount, category.CreatedAtUtc, category.UpdatedAtUtc,
        EntityVersion.Of(category.UpdatedAtUtc));
}
