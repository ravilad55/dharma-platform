using Dharma.SharedKernel.Abstractions;

namespace Dharma.PoojaSamagri.Application;

/// <summary>
/// A row of the administrators' shop list (<c>GET api/v1/admin/shops</c>).
/// <list type="bullet">
/// <item><see cref="OperatedBy"/> is <c>dharma</c> or <c>partner</c>.</item>
/// <item>The owner fields are null for a Dharma-operated shop. <see cref="OwnerMaskedPhone"/> shows
/// only the country code and last four digits; the shop's own contact details are not listed.</item>
/// <item><see cref="ProductCount"/> counts every product of the shop, whatever its state.</item>
/// <item><see cref="Version"/> is the value to send in <c>If-Match</c> when changing the shop.</item>
/// </list>
/// </summary>
public sealed record AdminShopDto(
    Guid Id,
    string Name,
    string OperatedBy,
    bool IsActive,
    string? City,
    Guid? OwnerUserId,
    string? OwnerDisplayName,
    string? OwnerMaskedPhone,
    bool? OwnerIsActive,
    int ProductCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string Version);

/// <summary>
/// One shop for the administrators' shop page (<c>GET api/v1/admin/shops/{id}</c>): every field of
/// <see cref="AdminShopDetailDto"/>, which the shop commands return, under the same names, plus the
/// owner summary (null for a Dharma-operated shop; phone masked) and the product count.
/// <see cref="ContactPhone"/> and <see cref="ContactEmail"/> are the shop's business contact details,
/// shown unmasked only here because administrators edit them.
/// </summary>
public sealed record AdminShopViewDto(
    Guid Id,
    string Name,
    string OperatedBy,
    Guid? OwnerUserId,
    string? Description,
    string? ContactPhone,
    string? ContactEmail,
    string? City,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string Version,
    string? OwnerDisplayName,
    string? OwnerMaskedPhone,
    bool? OwnerIsActive,
    int ProductCount);

/// <summary>A shop and its number of products, as <see cref="IShopStore"/> reads them for administrators.</summary>
public sealed record ShopOverview(ShopSnapshot Shop, int ProductCount);

/// <summary>A pooja shop as its owner sees it.</summary>
public sealed record OwnedShopDto(Guid Id, string Name, bool IsActive, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc);

/// <summary>
/// A row of <c>pooja_shops</c> as read and written by <see cref="IShopStore"/>.
/// <see cref="OwnerUserId"/> is null exactly when <see cref="OperatedBy"/> is <see cref="ShopOperatedBy.Dharma"/>
/// (see <see cref="ShopRules.IsValidOwnership"/>). <see cref="UpdatedAtUtc"/> is the concurrency token.
/// </summary>
public sealed record ShopSnapshot(
    Guid Id,
    Guid? OwnerUserId,
    string Name,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    ShopOperatedBy OperatedBy = ShopOperatedBy.Partner,
    string? Description = null,
    string? ContactPhone = null,
    string? ContactEmail = null,
    string? City = null);

public enum ShopStatusFilter { All, Active, Inactive }

public enum ShopSortField { Name, CreatedAt, UpdatedAt }

/// <summary>
/// The administrators' shop list query. Every filter is applied in the database before paging, and
/// every sort ends with the shop id so that pages never overlap or skip shops.
/// </summary>
public sealed record ShopListQuery
{
    public const int MaxPageSize = 100;
    public const int DefaultPageSize = 20;
    public const int MaxSearchLength = 100;

    private const string InvalidCode = "shops_query_invalid";

    private static readonly Dictionary<string, ShopSortField> SortFields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = ShopSortField.Name,
        ["createdAt"] = ShopSortField.CreatedAt,
        ["updatedAt"] = ShopSortField.UpdatedAt
    };

    public int Page { get; }
    public int PageSize { get; }
    /// <summary>Part of the shop name, matched case-insensitively; wildcards are matched literally. Null: no name filter.</summary>
    public string? Search { get; }
    public ShopOperatedBy? OperatedBy { get; }
    public ShopStatusFilter Status { get; }
    public Guid? OwnerUserId { get; }
    public ShopSortField SortBy { get; }
    public bool Descending { get; }
    public int Skip => (Page - 1) * PageSize;

    private ShopListQuery(int page, int pageSize, string? search, ShopOperatedBy? operatedBy, ShopStatusFilter status, Guid? ownerUserId,
        ShopSortField sortBy, bool descending)
    {
        Page = page;
        PageSize = pageSize;
        Search = search;
        OperatedBy = operatedBy;
        Status = status;
        OwnerUserId = ownerUserId;
        SortBy = sortBy;
        Descending = descending;
    }

    /// <summary>
    /// page ≥ 1; pageSize 1–100 (default 20); search: part of the name, at most 100 characters (blank:
    /// none); operatedBy: dharma or partner (blank: both); status: all (default), active or inactive;
    /// ownerUserId: a user id (a user with no shops gives an empty page); sortBy: name (default),
    /// createdAt or updatedAt; sortDirection: asc (default) or desc. Values are case-insensitive.
    /// </summary>
    public static ShopListQuery Create(int page = 1, int pageSize = DefaultPageSize, string? search = null, string? operatedBy = null,
        string? status = null, string? ownerUserId = null, string? sortBy = null, string? sortDirection = null)
    {
        if (page < 1 || pageSize is < 1 or > MaxPageSize)
            throw Invalid("Use page >= 1 and pageSize between 1 and 100.");
        if (!Paging.OffsetFits(page, pageSize))
            throw Invalid(Paging.PageTooLargeMessage);

        var term = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        if (term?.Length > MaxSearchLength)
            throw Invalid("Use a search term of at most 100 characters.");

        ShopOperatedBy? parsedOperatedBy = null;
        if (!string.IsNullOrWhiteSpace(operatedBy))
        {
            if (!ShopOperatedByCodes.TryParse(operatedBy, out var value))
                throw Invalid("Use operatedBy dharma or partner.");
            parsedOperatedBy = value;
        }

        var parsedStatus = status?.Trim().ToLowerInvariant() switch
        {
            null or "" or "all" => ShopStatusFilter.All,
            "active" => ShopStatusFilter.Active,
            "inactive" => ShopStatusFilter.Inactive,
            _ => throw Invalid("Use status all, active or inactive.")
        };

        Guid? owner = null;
        if (!string.IsNullOrWhiteSpace(ownerUserId))
        {
            if (!Guid.TryParse(ownerUserId.Trim(), out var id) || id == Guid.Empty)
                throw Invalid("Use ownerUserId as a user id.");
            owner = id;
        }

        var sortField = ShopSortField.Name;
        if (!string.IsNullOrWhiteSpace(sortBy) && !SortFields.TryGetValue(sortBy.Trim(), out sortField))
            throw Invalid("Use sortBy name, createdAt or updatedAt.");

        var descending = sortDirection?.Trim().ToLowerInvariant() switch
        {
            null or "" or "asc" => false,
            "desc" => true,
            _ => throw Invalid("Use sortDirection asc or desc.")
        };

        return new ShopListQuery(page, pageSize, term, parsedOperatedBy, parsedStatus, owner, sortField, descending);
    }

    private static ShopQueryException Invalid(string message) => new(InvalidCode, 400, message);
}

public sealed class ShopQueryException(string code, int status, string message) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
}

public interface IShopStore
{
    Task<ShopSnapshot?> GetShopAsync(Guid shopId, CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of shops, filtered, sorted and paged in the database, each with its product count.
    /// A bounded number of queries whatever the page size; never reads all shops.
    /// </summary>
    Task<PagedResult<ShopOverview>> ListShopsAsync(ShopListQuery query, CancellationToken cancellationToken = default);

    /// <summary>One shop with its product count, or null.</summary>
    Task<ShopOverview?> GetShopOverviewAsync(Guid shopId, CancellationToken cancellationToken = default);

    /// <summary>Shops owned by the user, by name. A user owns at most a handful of shops.</summary>
    Task<IReadOnlyList<ShopSnapshot>> ListShopsOwnedByAsync(Guid ownerUserId, CancellationToken cancellationToken = default);

    /// <summary>Stages a new shop; it is saved with the caller's transaction.</summary>
    Task StageShopCreateAsync(ShopSnapshot shop, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stages the change so that it is saved only if the row still has <paramref name="original"/>'s
    /// <c>UpdatedAtUtc</c> (the concurrency token); otherwise the save fails with a conflict.
    /// Id and creation time never change. Shops are never deleted.
    /// </summary>
    Task StageShopUpdateAsync(ShopSnapshot original, ShopSnapshot updated, CancellationToken cancellationToken = default);
}

/// <summary>
/// Shop reads for the admin portal. Callers must already have passed the matching authorization
/// policy; ownership is decided here, from <c>pooja_shops.OwnerUserId</c> and the authenticated
/// user's id, never from anything the client sends.
/// </summary>
public interface IShopAccessService
{
    /// <summary>All shops, active or not, as one page of <paramref name="query"/>. ADMIN only.</summary>
    Task<PagedResult<AdminShopDto>> ListShopsAsync(ShopListQuery query, CancellationToken cancellationToken = default);

    /// <summary>Any shop, active or not, or null when it does not exist. ADMIN only.</summary>
    Task<AdminShopViewDto?> GetShopAsync(Guid shopId, CancellationToken cancellationToken = default);

    /// <summary>One shop, if it exists and <paramref name="ownerUserId"/> owns it; otherwise null.</summary>
    Task<OwnedShopDto?> GetOwnedShopAsync(Guid ownerUserId, Guid shopId, CancellationToken cancellationToken = default);

    /// <summary>The shops <paramref name="ownerUserId"/> owns. Never includes anyone else's shop.</summary>
    Task<IReadOnlyList<OwnedShopDto>> ListOwnedShopsAsync(Guid ownerUserId, CancellationToken cancellationToken = default);
}

/// <remarks>
/// Owner names, masked phones and active flags come from Identity through
/// <see cref="IUserSummaryQuery"/>, one batch per page; this module never reads Identity's tables.
/// </remarks>
public sealed class ShopAccessService(IShopStore store, IUserSummaryQuery users) : IShopAccessService, IShopOwnershipQuery
{
    public async Task<IReadOnlyList<OwnedShopDto>> ListOwnedShopsAsync(Guid ownerUserId, CancellationToken cancellationToken = default)
    {
        if (ownerUserId == Guid.Empty) return [];
        var shops = await store.ListShopsOwnedByAsync(ownerUserId, cancellationToken);
        return shops.Where(shop => shop.OwnerUserId == ownerUserId)
            .Select(shop => new OwnedShopDto(shop.Id, shop.Name, shop.IsActive, shop.CreatedAtUtc, shop.UpdatedAtUtc))
            .ToArray();
    }

    public async Task<int> CountShopsOwnedByAsync(Guid userId, CancellationToken cancellationToken = default) =>
        userId == Guid.Empty ? 0 : (await store.ListShopsOwnedByAsync(userId, cancellationToken)).Count;

    public async Task<PagedResult<AdminShopDto>> ListShopsAsync(ShopListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = await store.ListShopsAsync(query, cancellationToken);
        var owners = await OwnersOfAsync(page.Items.Select(item => item.Shop), cancellationToken);
        return new PagedResult<AdminShopDto>(
            page.Items.Select(item =>
            {
                var shop = item.Shop;
                var owner = OwnerOf(shop, owners);
                return new AdminShopDto(shop.Id, shop.Name, ShopOperatedByCodes.Of(shop.OperatedBy), shop.IsActive, shop.City,
                    shop.OwnerUserId, owner?.DisplayName, owner?.MaskedPhone, owner?.IsActive, item.ProductCount,
                    shop.CreatedAtUtc, shop.UpdatedAtUtc, EntityVersion.Of(shop.UpdatedAtUtc));
            }).ToArray(),
            page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<AdminShopViewDto?> GetShopAsync(Guid shopId, CancellationToken cancellationToken = default)
    {
        if (shopId == Guid.Empty) return null;
        var overview = await store.GetShopOverviewAsync(shopId, cancellationToken);
        if (overview is null) return null;
        var owner = OwnerOf(overview.Shop, await OwnersOfAsync([overview.Shop], cancellationToken));
        // The same fields, formatted the same way, as the shop commands return.
        var shop = ShopAdministrationService.ToDto(overview.Shop);
        return new AdminShopViewDto(shop.Id, shop.Name, shop.OperatedBy, shop.OwnerUserId, shop.Description, shop.ContactPhone,
            shop.ContactEmail, shop.City, shop.IsActive, shop.CreatedAtUtc, shop.UpdatedAtUtc, shop.Version,
            owner?.DisplayName, owner?.MaskedPhone, owner?.IsActive, overview.ProductCount);
    }

    private async Task<IReadOnlyDictionary<Guid, UserSummary>> OwnersOfAsync(IEnumerable<ShopSnapshot> shops, CancellationToken cancellationToken)
    {
        var ownerIds = shops.Where(shop => shop.OwnerUserId is not null).Select(shop => shop.OwnerUserId!.Value).Distinct().ToArray();
        return ownerIds.Length == 0 ? NoOwners : await users.GetUserSummariesAsync(ownerIds, cancellationToken);
    }

    /// <summary>The owner of a partner shop; always null for a Dharma-operated shop.</summary>
    private static UserSummary? OwnerOf(ShopSnapshot shop, IReadOnlyDictionary<Guid, UserSummary> owners) =>
        shop.OperatedBy == ShopOperatedBy.Partner && shop.OwnerUserId is { } ownerId ? owners.GetValueOrDefault(ownerId) : null;

    private static readonly IReadOnlyDictionary<Guid, UserSummary> NoOwners = new Dictionary<Guid, UserSummary>();

    public async Task<OwnedShopDto?> GetOwnedShopAsync(Guid ownerUserId, Guid shopId, CancellationToken cancellationToken = default)
    {
        if (ownerUserId == Guid.Empty) return null;
        var shop = await store.GetShopAsync(shopId, cancellationToken);
        // A shop owned by someone else is reported exactly like a missing one, so owners cannot
        // probe which shop ids exist.
        if (shop is null || shop.OwnerUserId != ownerUserId) return null;
        return new OwnedShopDto(shop.Id, shop.Name, shop.IsActive, shop.CreatedAtUtc, shop.UpdatedAtUtc);
    }
}
