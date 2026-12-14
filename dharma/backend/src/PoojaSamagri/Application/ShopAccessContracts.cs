using Dharma.SharedKernel.Abstractions;

namespace Dharma.PoojaSamagri.Application;

/// <summary>A pooja shop as administrators see it, including its owner.</summary>
public sealed record AdminShopDto(Guid Id, string Name, Guid OwnerUserId, bool IsActive, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc);

/// <summary>A pooja shop as its owner sees it.</summary>
public sealed record OwnedShopDto(Guid Id, string Name, bool IsActive, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc);

/// <summary>A row of <c>pooja_shops</c> as read by <see cref="IShopStore"/>.</summary>
public sealed record ShopSnapshot(Guid Id, Guid OwnerUserId, string Name, bool IsActive, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc);

public sealed record ShopListQuery
{
    public const int MaxPageSize = 100;
    public const int DefaultPageSize = 20;

    public int Page { get; }
    public int PageSize { get; }
    public int Skip => (Page - 1) * PageSize;

    private ShopListQuery(int page, int pageSize)
    {
        Page = page;
        PageSize = pageSize;
    }

    public static ShopListQuery Create(int page = 1, int pageSize = DefaultPageSize)
    {
        if (page < 1 || pageSize is < 1 or > MaxPageSize)
            throw new ShopQueryException("shops_query_invalid", 400, "Use page >= 1 and pageSize between 1 and 100.");
        return new ShopListQuery(page, pageSize);
    }
}

public sealed class ShopQueryException(string code, int status, string message) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
}

public interface IShopStore
{
    Task<ShopSnapshot?> GetShopAsync(Guid shopId, CancellationToken cancellationToken = default);
    Task<PagedResult<ShopSnapshot>> ListShopsAsync(ShopListQuery query, CancellationToken cancellationToken = default);

    /// <summary>Shops owned by the user, by name. A user owns at most a handful of shops.</summary>
    Task<IReadOnlyList<ShopSnapshot>> ListShopsOwnedByAsync(Guid ownerUserId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Shop reads for the admin portal. Callers must already have passed the matching authorization
/// policy; ownership is decided here, from <c>pooja_shops.OwnerUserId</c> and the authenticated
/// user's id, never from anything the client sends.
/// </summary>
public interface IShopAccessService
{
    /// <summary>All shops, active or not. ADMIN only.</summary>
    Task<PagedResult<AdminShopDto>> ListShopsAsync(ShopListQuery query, CancellationToken cancellationToken = default);

    /// <summary>One shop, if it exists and <paramref name="ownerUserId"/> owns it; otherwise null.</summary>
    Task<OwnedShopDto?> GetOwnedShopAsync(Guid ownerUserId, Guid shopId, CancellationToken cancellationToken = default);

    /// <summary>The shops <paramref name="ownerUserId"/> owns. Never includes anyone else's shop.</summary>
    Task<IReadOnlyList<OwnedShopDto>> ListOwnedShopsAsync(Guid ownerUserId, CancellationToken cancellationToken = default);
}

public sealed class ShopAccessService(IShopStore store) : IShopAccessService, IShopOwnershipQuery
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
        var page = await store.ListShopsAsync(query, cancellationToken);
        return new PagedResult<AdminShopDto>(
            page.Items.Select(shop => new AdminShopDto(shop.Id, shop.Name, shop.OwnerUserId, shop.IsActive, shop.CreatedAtUtc, shop.UpdatedAtUtc)).ToArray(),
            page.Page, page.PageSize, page.TotalCount);
    }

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
