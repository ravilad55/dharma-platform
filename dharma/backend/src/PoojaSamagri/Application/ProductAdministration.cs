using System.Globalization;
using System.Text.RegularExpressions;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.Logging;

namespace Dharma.PoojaSamagri.Application;

/// <summary>
/// Moderation state of a product (products.ApprovalStatus). Customers only see Approved products.
/// See docs/architecture/26-catalog-administration.md for the transitions.
/// </summary>
public enum ProductApprovalStatus
{
    /// <summary>Waiting for a central administrator. Not visible to customers.</summary>
    PendingReview,
    /// <summary>Visible to customers when it is also active, available, and its category and shop are active.</summary>
    Approved,
    /// <summary>Refused by an administrator. Not visible; the owner can edit it, which resubmits it.</summary>
    Rejected
}

public static class ProductApprovalStatusCodes
{
    public static string Of(ProductApprovalStatus status) => status switch
    {
        ProductApprovalStatus.PendingReview => "pending_review",
        ProductApprovalStatus.Approved => "approved",
        _ => "rejected"
    };

    public static bool TryParse(string? value, out ProductApprovalStatus status)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "pending_review": status = ProductApprovalStatus.PendingReview; return true;
            case "approved": status = ProductApprovalStatus.Approved; return true;
            case "rejected": status = ProductApprovalStatus.Rejected; return true;
            default: status = default; return false;
        }
    }
}

/// <summary>A product as administrators and its shop's owner see it, whatever its state.</summary>
public sealed record AdminProductDto(
    Guid Id,
    Guid ShopId,
    string ShopName,
    bool ShopIsActive,
    Guid CategoryId,
    string CategoryName,
    bool CategoryIsActive,
    string Name,
    string? Description,
    string Sku,
    decimal Price,
    string Currency,
    string? ImageUrl,
    bool IsActive,
    bool IsAvailable,
    string ApprovalStatus,
    bool IsCustomerVisible,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string Version);

/// <summary>
/// Create or replace request. <c>ShopId</c> is read only when an administrator creates a product
/// (owners use the shop in the route); <c>IsActive</c> only on create (use activate/deactivate
/// afterwards). A product never moves to another shop.
/// </summary>
public sealed record ProductInput(
    Guid? CategoryId,
    string? Name,
    string? Description,
    string? Sku,
    decimal? Price,
    bool? IsAvailable,
    Guid? ShopId = null,
    bool? IsActive = null);

/// <summary>A row of <c>products</c> with its shop and category.</summary>
public sealed record ProductSnapshot(
    Guid Id,
    Guid ShopId,
    string ShopName,
    bool ShopIsActive,
    Guid CategoryId,
    string CategoryName,
    bool CategoryIsActive,
    string Name,
    string? Description,
    string Sku,
    decimal Price,
    string Currency,
    string? ImageUrl,
    bool IsActive,
    bool IsAvailable,
    ProductApprovalStatus ApprovalStatus,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc)
{
    public bool IsCustomerVisible => IsActive && IsAvailable && ApprovalStatus == ProductApprovalStatus.Approved && CategoryIsActive && ShopIsActive;
}

public enum ProductStatusFilter { All, Active, Inactive }

public enum ProductSort { UpdatedNewest, NameAscending, NameDescending, PriceAscending, PriceDescending, SkuAscending }

public sealed record AdminProductQuery
{
    public int Page { get; }
    public int PageSize { get; }
    public string? Search { get; }
    public Guid? ShopId { get; init; }
    public Guid? CategoryId { get; }
    public ProductStatusFilter Status { get; }
    public ProductApprovalStatus? Approval { get; }
    public ProductSort Sort { get; }
    public int Skip => (Page - 1) * PageSize;

    private AdminProductQuery(int page, int pageSize, string? search, Guid? shopId, Guid? categoryId, ProductStatusFilter status, ProductApprovalStatus? approval, ProductSort sort)
    {
        Page = page;
        PageSize = pageSize;
        Search = search;
        ShopId = shopId;
        CategoryId = categoryId;
        Status = status;
        Approval = approval;
        Sort = sort;
    }

    private static readonly Dictionary<string, ProductSort> SortNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["-updatedAt"] = ProductSort.UpdatedNewest,
        ["name"] = ProductSort.NameAscending,
        ["-name"] = ProductSort.NameDescending,
        ["price"] = ProductSort.PriceAscending,
        ["-price"] = ProductSort.PriceDescending,
        ["sku"] = ProductSort.SkuAscending
    };

    /// <summary>
    /// search: part of the name or SKU; status: all (default), active or inactive; approval:
    /// pending_review, approved or rejected; sort: -updatedAt (default), name, -name, price, -price or sku.
    /// </summary>
    public static AdminProductQuery Create(int page = 1, int pageSize = 20, string? search = null, Guid? shopId = null, Guid? categoryId = null,
        string? status = null, string? approval = null, string? sort = null)
    {
        CatalogPaging.Validate(page, pageSize, search, "products_query_invalid");
        var parsedStatus = status?.Trim().ToLowerInvariant() switch
        {
            null or "" or "all" => ProductStatusFilter.All,
            "active" => ProductStatusFilter.Active,
            "inactive" => ProductStatusFilter.Inactive,
            _ => throw new CatalogAdminException("products_query_invalid", 400, "Use status all, active or inactive.")
        };
        ProductApprovalStatus? parsedApproval = null;
        if (!string.IsNullOrWhiteSpace(approval))
        {
            if (!ProductApprovalStatusCodes.TryParse(approval, out var value))
                throw new CatalogAdminException("products_query_invalid", 400, "Use approval pending_review, approved or rejected.");
            parsedApproval = value;
        }
        var parsedSort = ProductSort.UpdatedNewest;
        if (!string.IsNullOrWhiteSpace(sort) && !SortNames.TryGetValue(sort.Trim(), out parsedSort))
            throw new CatalogAdminException("products_query_invalid", 400, "Use sort -updatedAt, name, -name, price, -price or sku.");
        return new AdminProductQuery(page, pageSize, string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            shopId == Guid.Empty ? null : shopId, categoryId == Guid.Empty ? null : categoryId, parsedStatus, parsedApproval, parsedSort);
    }
}

public interface IProductAdminStore
{
    Task<PagedResult<ProductSnapshot>> ListProductsAsync(AdminProductQuery query, CancellationToken cancellationToken = default);
    Task<ProductSnapshot?> GetProductAsync(Guid id, CancellationToken cancellationToken = default);
    Task<bool> SkuExistsAsync(Guid shopId, string sku, Guid? excludingId, CancellationToken cancellationToken = default);
    Task StageProductCreateAsync(ProductSnapshot product, CancellationToken cancellationToken = default);
    /// <summary>
    /// Stages the change so that it is saved only if the row still has <paramref name="original"/>'s
    /// <c>UpdatedAtUtc</c> (the concurrency token); otherwise the save fails with a conflict.
    /// Shop, id and creation time never change.
    /// </summary>
    Task StageProductUpdateAsync(ProductSnapshot original, ProductSnapshot updated, CancellationToken cancellationToken = default);
}

/// <summary>
/// Who is acting on products. The shop of an owner comes from the route and is checked against
/// <c>pooja_shops.OwnerUserId</c> on every call; nothing the client sends decides it.
/// </summary>
public sealed record ProductAccess
{
    public AuditActor Actor { get; }
    /// <summary>Null for a central administrator; the route's shop for a shop owner.</summary>
    public Guid? OwnerShopId { get; }
    public bool IsAdministrator => OwnerShopId is null;

    private ProductAccess(AuditActor actor, Guid? ownerShopId)
    {
        Actor = actor;
        OwnerShopId = ownerShopId;
    }

    public static ProductAccess Administrator(AuditActor actor) => new(actor ?? throw new ArgumentNullException(nameof(actor)), null);

    public static ProductAccess ShopOwner(AuditActor actor, Guid shopId) => new(actor ?? throw new ArgumentNullException(nameof(actor)), shopId);
}

public interface IProductAdministrationService
{
    Task<PagedResult<AdminProductDto>> ListAsync(ProductAccess access, AdminProductQuery query, CancellationToken cancellationToken = default);
    Task<AdminProductDto?> GetAsync(ProductAccess access, Guid productId, CancellationToken cancellationToken = default);
    Task<AdminProductDto> CreateAsync(ProductAccess access, ProductInput input, CancellationToken cancellationToken = default);
    Task<AdminProductDto> UpdateAsync(ProductAccess access, Guid productId, ProductInput input, string? ifMatch, CancellationToken cancellationToken = default);
    Task<AdminProductDto> SetActiveAsync(ProductAccess access, Guid productId, bool active, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>Approve or reject. Central administrators only.</summary>
    Task<AdminProductDto> ReviewAsync(ProductAccess access, Guid productId, bool approve, string? ifMatch, CancellationToken cancellationToken = default);
    Task<AdminProductDto> SetImageAsync(ProductAccess access, Guid productId, ProductImageUpload upload, string? ifMatch, CancellationToken cancellationToken = default);
    Task<AdminProductDto> RemoveImageAsync(ProductAccess access, Guid productId, string? ifMatch, CancellationToken cancellationToken = default);
    Task<StoredProductImage?> OpenImageAsync(ProductAccess access, Guid productId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Product management for central administrators (any shop) and shop owners (their own shops only).
/// <list type="bullet">
/// <item>Every product belongs to exactly one shop (<c>products.PoojaShopId</c>) and never moves.</item>
/// <item>Owners' changes go through moderation; administrators' do not (see <see cref="ProductApprovalStatus"/>).</item>
/// <item>Every change needs the current version (If-Match) and is audited.</item>
/// </list>
/// </summary>
public sealed partial class ProductAdministrationService(
    IProductAdminStore store,
    IShopStore shops,
    ICategoryAdminStore categories,
    IProductImageStorage imageStorage,
    AuditedCatalogOperation operation,
    ILogger<ProductAdministrationService> logger) : IProductAdministrationService
{
    public const string TargetType = "product";
    public const string CreateAction = "catalog.product.create";
    public const string UpdateAction = "catalog.product.update";
    public const string ActivateAction = "catalog.product.activate";
    public const string DeactivateAction = "catalog.product.deactivate";
    public const string ApproveAction = "catalog.product.approve";
    public const string RejectAction = "catalog.product.reject";
    public const string ImageSetAction = "catalog.product.image_set";
    public const string ImageRemoveAction = "catalog.product.image_remove";
    public const int MaxNameLength = 200;
    public const int MaxDescriptionLength = 2000;
    public const int MaxSkuLength = 100;
    public const decimal MaxPrice = 1_000_000m;
    public const string Currency = "INR";

    public async Task<PagedResult<AdminProductDto>> ListAsync(ProductAccess access, AdminProductQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(query);
        if (!access.IsAdministrator)
        {
            await RequireOwnedShopAsync(access, cancellationToken);
            query = query with { ShopId = access.OwnerShopId }; // owners never choose the shop
        }
        var page = await store.ListProductsAsync(query, cancellationToken);
        return new PagedResult<AdminProductDto>(page.Items.Select(product => ToDto(product, access)).ToArray(), query.Page, query.PageSize, page.TotalCount);
    }

    public async Task<AdminProductDto?> GetAsync(ProductAccess access, Guid productId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (!access.IsAdministrator) await RequireOwnedShopAsync(access, cancellationToken);
        var product = await store.GetProductAsync(productId, cancellationToken);
        return product is not null && CanSee(access, product) ? ToDto(product, access) : null;
    }

    /// <summary>
    /// The product's stored image, for a caller allowed to see the product (administrators: any;
    /// owners: products of their own shop, in any review state). Null when the product is not
    /// visible to the caller, has no stored image, or its file is missing.
    /// </summary>
    public async Task<StoredProductImage?> OpenImageAsync(ProductAccess access, Guid productId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (!access.IsAdministrator) await RequireOwnedShopAsync(access, cancellationToken);
        var product = await store.GetProductAsync(productId, cancellationToken);
        if (product is null || !CanSee(access, product) || !ProductImageKeys.IsStorageKey(product.ImageUrl)) return null;
        return await imageStorage.OpenAsync(product.ImageUrl!, cancellationToken);
    }

    public async Task<AdminProductDto> CreateAsync(ProductAccess access, ProductInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        var id = Guid.NewGuid();
        var values = Validate(input);
        Guid shopId;
        if (access.IsAdministrator)
        {
            if (input.ShopId is not { } requested || requested == Guid.Empty)
                throw FieldError("shopId", "Choose the shop that sells this product.");
            shopId = requested;
        }
        else
        {
            await RequireOwnedShopAsync(access, cancellationToken, audit: (CreateAction, id));
            shopId = access.OwnerShopId!.Value;
        }

        return await operation.RunAsync(access.Actor, CreateAction, TargetType, id, "sku_taken", async (audit, ct) =>
        {
            var shop = await shops.GetShopAsync(shopId, ct) ?? throw FieldError("shopId", "Choose an existing shop.");
            var category = await RequireAssignableCategoryAsync(values.CategoryId, null, ct);
            await EnsureSkuAvailableAsync(shopId, values.Sku, null, ct);

            var now = EntityVersion.Truncate(audit.Now);
            var created = new ProductSnapshot(id, shop.Id, shop.Name, shop.IsActive, category.Id, category.Name, category.IsActive,
                values.Name, values.Description, values.Sku, values.Price, Currency, null, input.IsActive ?? true, values.IsAvailable,
                access.IsAdministrator ? ProductApprovalStatus.Approved : ProductApprovalStatus.PendingReview, now, now);
            await store.StageProductCreateAsync(created, ct);
            audit.Succeeded(null, AuditValues(created));
            return ToDto(created, access);
        }, cancellationToken);
    }

    public async Task<AdminProductDto> UpdateAsync(ProductAccess access, Guid productId, ProductInput input, string? ifMatch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        CategoryAdministrationService.RequireIfMatch(ifMatch);
        var values = Validate(input);
        if (!access.IsAdministrator) await RequireOwnedShopAsync(access, cancellationToken, audit: (UpdateAction, productId));

        return await operation.RunAsync(access.Actor, UpdateAction, TargetType, productId, "sku_taken", async (audit, ct) =>
        {
            var current = await LoadForChangeAsync(access, productId, ifMatch, ct);
            var category = current.CategoryId == values.CategoryId
                ? null
                : await RequireAssignableCategoryAsync(values.CategoryId, current.CategoryId, ct);
            if (!string.Equals(current.Sku, values.Sku, StringComparison.Ordinal))
                await EnsureSkuAvailableAsync(current.ShopId, values.Sku, productId, ct);

            var contentChanged = current.Name != values.Name || current.Description != values.Description || current.CategoryId != values.CategoryId;
            var anyChange = contentChanged || current.Sku != values.Sku || current.Price != values.Price || current.IsAvailable != values.IsAvailable;
            if (!anyChange) return ToDto(current, access);

            var updated = current with
            {
                CategoryId = values.CategoryId,
                CategoryName = category?.Name ?? current.CategoryName,
                CategoryIsActive = category?.IsActive ?? current.CategoryIsActive,
                Name = values.Name,
                Description = values.Description,
                Sku = values.Sku,
                Price = values.Price,
                IsAvailable = values.IsAvailable,
                ApprovalStatus = ApprovalAfterChange(access, current.ApprovalStatus, contentChanged),
                UpdatedAtUtc = EntityVersion.Next(current.UpdatedAtUtc, audit.Now)
            };
            await store.StageProductUpdateAsync(current, updated, ct);
            audit.Succeeded(AuditValues(current), AuditValues(updated));
            return ToDto(updated, access);
        }, cancellationToken);
    }

    public async Task<AdminProductDto> SetActiveAsync(ProductAccess access, Guid productId, bool active, string? ifMatch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        CategoryAdministrationService.RequireIfMatch(ifMatch);
        var action = active ? ActivateAction : DeactivateAction;
        if (!access.IsAdministrator) await RequireOwnedShopAsync(access, cancellationToken, audit: (action, productId));

        return await operation.RunAsync(access.Actor, action, TargetType, productId, "sku_taken", async (audit, ct) =>
        {
            var current = await LoadForChangeAsync(access, productId, ifMatch, ct);
            if (current.IsActive == active) return ToDto(current, access);
            var updated = current with { IsActive = active, UpdatedAtUtc = EntityVersion.Next(current.UpdatedAtUtc, audit.Now) };
            await store.StageProductUpdateAsync(current, updated, ct);
            audit.Succeeded(AuditValues(current), AuditValues(updated));
            return ToDto(updated, access);
        }, cancellationToken);
    }

    public async Task<AdminProductDto> ReviewAsync(ProductAccess access, Guid productId, bool approve, string? ifMatch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        var action = approve ? ApproveAction : RejectAction;
        if (!access.IsAdministrator)
        {
            // Not reachable through the API (partner routes have no review endpoint); kept as defence in depth.
            await operation.RecordDeniedAsync(access.Actor, action, TargetType, productId, "review_forbidden");
            throw new CatalogAdminException("review_forbidden", 403, "Only Dharma administrators can approve or reject products.");
        }
        CategoryAdministrationService.RequireIfMatch(ifMatch);

        return await operation.RunAsync(access.Actor, action, TargetType, productId, "sku_taken", async (audit, ct) =>
        {
            var current = await LoadForChangeAsync(access, productId, ifMatch, ct);
            var target = approve ? ProductApprovalStatus.Approved : ProductApprovalStatus.Rejected;
            if (current.ApprovalStatus == target) return ToDto(current, access);
            var updated = current with { ApprovalStatus = target, UpdatedAtUtc = EntityVersion.Next(current.UpdatedAtUtc, audit.Now) };
            await store.StageProductUpdateAsync(current, updated, ct);
            audit.Succeeded(AuditValues(current), AuditValues(updated));
            return ToDto(updated, access);
        }, cancellationToken);
    }

    public async Task<AdminProductDto> SetImageAsync(ProductAccess access, Guid productId, ProductImageUpload upload, string? ifMatch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(upload);
        CategoryAdministrationService.RequireIfMatch(ifMatch);
        var image = await ProductImageRules.ReadAndValidateAsync(upload, cancellationToken);
        if (!imageStorage.IsAvailable)
            throw new CatalogAdminException("image_storage_unavailable", 503, "Image uploads are not available right now.");
        if (!access.IsAdministrator) await RequireOwnedShopAsync(access, cancellationToken, audit: (ImageSetAction, productId));

        // Checked before the upload so that obvious refusals leave no stored object behind.
        await LoadForChangeAsync(access, productId, ifMatch, cancellationToken, auditDenials: false);
        var key = ProductImageKeys.New(productId, image.Extension);
        try
        {
            await imageStorage.SaveAsync(key, image.Content, image.ContentType, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Disk full, permissions, a key collision...: nothing was referenced, so nothing to undo.
            LogImageStoreFailed(logger, exception);
            throw new CatalogAdminException("image_storage_unavailable", 503, "Image uploads are not available right now.");
        }

        string? replaced = null;
        AdminProductDto result;
        try
        {
            result = await operation.RunAsync(access.Actor, ImageSetAction, TargetType, productId, "sku_taken", async (audit, ct) =>
            {
                var current = await LoadForChangeAsync(access, productId, ifMatch, ct);
                replaced = current.ImageUrl;
                var updated = current with
                {
                    ImageUrl = key,
                    ApprovalStatus = ApprovalAfterChange(access, current.ApprovalStatus, contentChanged: true),
                    UpdatedAtUtc = EntityVersion.Next(current.UpdatedAtUtc, audit.Now)
                };
                await store.StageProductUpdateAsync(current, updated, ct);
                audit.Succeeded(AuditValues(current), AuditValues(updated));
                return ToDto(updated, access);
            }, cancellationToken);
        }
        catch
        {
            await DeleteImageQuietlyAsync(key); // the change was not saved: remove the new object
            throw;
        }

        if (replaced is not null) await DeleteImageQuietlyAsync(replaced);
        return result;
    }

    public async Task<AdminProductDto> RemoveImageAsync(ProductAccess access, Guid productId, string? ifMatch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        CategoryAdministrationService.RequireIfMatch(ifMatch);
        if (!access.IsAdministrator) await RequireOwnedShopAsync(access, cancellationToken, audit: (ImageRemoveAction, productId));

        string? removed = null;
        var result = await operation.RunAsync(access.Actor, ImageRemoveAction, TargetType, productId, "sku_taken", async (audit, ct) =>
        {
            var current = await LoadForChangeAsync(access, productId, ifMatch, ct);
            if (current.ImageUrl is null) return ToDto(current, access);
            removed = current.ImageUrl;
            var updated = current with
            {
                ImageUrl = null,
                ApprovalStatus = ApprovalAfterChange(access, current.ApprovalStatus, contentChanged: true),
                UpdatedAtUtc = EntityVersion.Next(current.UpdatedAtUtc, audit.Now)
            };
            await store.StageProductUpdateAsync(current, updated, ct);
            audit.Succeeded(AuditValues(current), AuditValues(updated));
            return ToDto(updated, access);
        }, cancellationToken);

        if (removed is not null) await DeleteImageQuietlyAsync(removed);
        return result;
    }

    /// <summary>
    /// Moderation after a change. Administrators' changes never change the state. An owner's change
    /// resubmits a rejected product, and a change to what customers read (name, description,
    /// category, image) sends an approved product back for review. Price, SKU and availability
    /// changes keep an approved product live.
    /// </summary>
    public static ProductApprovalStatus ApprovalAfterChange(ProductAccess access, ProductApprovalStatus current, bool contentChanged)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (access.IsAdministrator) return current;
        return current switch
        {
            ProductApprovalStatus.Rejected => ProductApprovalStatus.PendingReview,
            ProductApprovalStatus.Approved when contentChanged => ProductApprovalStatus.PendingReview,
            _ => current
        };
    }

    private static bool CanSee(ProductAccess access, ProductSnapshot product) =>
        access.IsAdministrator || product.ShopId == access.OwnerShopId;

    /// <summary>
    /// The owner's shop from the route must exist and belong to the caller. Another owner's shop is
    /// answered exactly like a missing one (404), so shop ids cannot be probed; write attempts are
    /// still recorded as Denied.
    /// </summary>
    private async Task RequireOwnedShopAsync(ProductAccess access, CancellationToken cancellationToken, (string Action, Guid TargetId)? audit = null)
    {
        var shop = await shops.GetShopAsync(access.OwnerShopId!.Value, cancellationToken);
        if (shop is not null && shop.OwnerUserId == access.Actor.UserId && access.Actor.UserId != Guid.Empty) return;
        if (audit is { } attempt)
            await operation.RecordDeniedAsync(access.Actor, attempt.Action, TargetType, attempt.TargetId, "shop_not_owned");
        throw new CatalogAdminException("shop_not_found", 404, "The shop was not found.");
    }

    private async Task<ProductSnapshot> LoadForChangeAsync(ProductAccess access, Guid productId, string? ifMatch, CancellationToken cancellationToken, bool auditDenials = true)
    {
        var current = await store.GetProductAsync(productId, cancellationToken);
        if (current is null)
            throw new CatalogAdminException("product_not_found", 404, "The product was not found.");
        if (!CanSee(access, current))
            // A product of another shop: same answer as a missing one, but recorded.
            throw new CatalogAdminException("product_not_found", 404, "The product was not found.", audited: auditDenials, auditReason: "shop_not_owned");
        if (!EntityVersion.Matches(ifMatch, current.UpdatedAtUtc))
            throw new CatalogAdminException("version_mismatch", 412, "This product was changed by someone else. Reload it and try again.", audited: auditDenials);
        return current;
    }

    private async Task<CategorySnapshot> RequireAssignableCategoryAsync(Guid categoryId, Guid? currentCategoryId, CancellationToken cancellationToken)
    {
        var category = await categories.GetCategoryAsync(categoryId, cancellationToken) ?? throw FieldError("categoryId", "Choose an existing category.");
        if (!category.IsActive && category.Id != currentCategoryId) throw FieldError("categoryId", "This category is inactive. Choose an active category.");
        return category;
    }

    private async Task EnsureSkuAvailableAsync(Guid shopId, string sku, Guid? excludingId, CancellationToken cancellationToken)
    {
        if (await store.SkuExistsAsync(shopId, sku, excludingId, cancellationToken))
            throw new CatalogAdminException("sku_taken", 409, "Another product of this shop already uses this SKU.", audited: true,
                errors: new Dictionary<string, string[]>(StringComparer.Ordinal) { ["sku"] = ["Another product of this shop already uses this SKU."] });
    }

    private static CatalogAdminException FieldError(string field, string message) =>
        new("product_invalid", 400, "Some fields are invalid.", errors: new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });

    private sealed record ValidInput(Guid CategoryId, string Name, string? Description, string Sku, decimal Price, bool IsAvailable);

    private static ValidInput Validate(ProductInput input)
    {
        var errors = new FieldErrors("product_invalid");
        var name = errors.RequiredText("name", input.Name, MaxNameLength, "Name");
        var description = errors.OptionalText("description", input.Description, MaxDescriptionLength, "Description");
        var sku = errors.RequiredText("sku", input.Sku, MaxSkuLength, "SKU");
        if (sku.Length > 0 && sku.Length <= MaxSkuLength && !SkuPattern().IsMatch(sku))
            errors.Add("sku", "Use letters, digits, '-', '_' or '.', starting with a letter or digit.");
        if (input.CategoryId is not { } categoryId || categoryId == Guid.Empty) { errors.Add("categoryId", "Choose a category."); categoryId = Guid.Empty; }
        var price = input.Price ?? 0m;
        if (input.Price is null) errors.Add("price", "Price is required.");
        else if (price <= 0m || price > MaxPrice) errors.Add("price", $"Price must be more than 0 and at most {MaxPrice.ToString("N0", CultureInfo.InvariantCulture)}.");
        else if (decimal.Round(price, 2) != price) errors.Add("price", "Use at most two decimal places.");
        errors.ThrowIfAny();
        return new ValidInput(categoryId, name, description, sku, price, input.IsAvailable ?? true);
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]*$")]
    private static partial Regex SkuPattern();

    private static Dictionary<string, string?> AuditValues(ProductSnapshot product) => new(StringComparer.Ordinal)
    {
        ["shopId"] = product.ShopId.ToString(),
        ["categoryId"] = product.CategoryId.ToString(),
        ["name"] = product.Name,
        ["sku"] = product.Sku,
        ["price"] = product.Price.ToString("0.00", CultureInfo.InvariantCulture),
        ["isActive"] = product.IsActive ? "true" : "false",
        ["isAvailable"] = product.IsAvailable ? "true" : "false",
        ["approvalStatus"] = ProductApprovalStatusCodes.Of(product.ApprovalStatus),
        ["image"] = product.ImageUrl is null ? "none" : "set"
    };

    /// <summary>
    /// The product as the caller sees it. The image is given as the URL of the caller's own image
    /// endpoint (admin or the owner's shop route), never as a storage key or file path.
    /// </summary>
    public static AdminProductDto ToDto(ProductSnapshot product, ProductAccess access)
    {
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(access);
        var imageUrl = access.IsAdministrator
            ? ProductImageKeys.AdminUrl(product.Id, product.ImageUrl)
            : ProductImageKeys.PartnerUrl(product.ShopId, product.Id, product.ImageUrl);
        return new(
        product.Id, product.ShopId, product.ShopName, product.ShopIsActive, product.CategoryId, product.CategoryName, product.CategoryIsActive,
        product.Name, product.Description, product.Sku, product.Price, product.Currency, imageUrl, product.IsActive, product.IsAvailable,
        ProductApprovalStatusCodes.Of(product.ApprovalStatus), product.IsCustomerVisible, product.CreatedAtUtc, product.UpdatedAtUtc,
        EntityVersion.Of(product.UpdatedAtUtc));
    }

    /// <summary>Deletes a stored object no longer referenced. Values that are not storage keys (seed references, URLs) are left alone.</summary>
    private async Task DeleteImageQuietlyAsync(string? stored)
    {
        if (!ProductImageKeys.IsStorageKey(stored)) return;
        try { await imageStorage.DeleteAsync(stored!, CancellationToken.None); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogImageDeleteFailed(logger, exception);
        }
    }

    [LoggerMessage(EventId = 3003, Level = LogLevel.Warning, Message = "A product image that is no longer referenced could not be deleted from storage.")]
    private static partial void LogImageDeleteFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3004, Level = LogLevel.Error, Message = "A product image could not be written to storage.")]
    private static partial void LogImageStoreFailed(ILogger logger, Exception exception);
}
