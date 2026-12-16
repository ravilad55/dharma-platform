using System.Collections.Concurrent;
using System.Globalization;
using Dharma.PoojaSamagri.Application;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The shop store of the database-free admin host. Its queries answer exactly like <c>EfShopStore</c>
/// on MySQL; <see cref="ShopQueryConsistencyMySqlTests"/> compares the two on one dataset.
/// <list type="bullet">
/// <item>Names compare like the column's collation, <c>utf8mb4_0900_ai_ci</c>: case, accents and
/// character width are ignored; spaces and punctuation are not.</item>
/// <item>Search works like <c>Name LIKE '%term%'</c>: character by character, so "cafe" finds "Café"
/// but "ss" does not find "Straße" (although the two names sort as equal), and <c>%</c>, <c>_</c> and
/// <c>\</c> are literal.</item>
/// <item>Filters apply before counting and paging. Every sort ends with the shop id, ascending, in the
/// order MySQL compares the lower-case <c>char(36)</c> ids.</item>
/// <item>Product counts come from <c>productCount</c>, every product whatever its state; 0 without it.</item>
/// </list>
/// Shop commands are not supported; they run against MySQL (<c>ShopAdministrationMySqlTests</c>).
/// </summary>
public sealed class InMemoryShopStore(Func<Guid, int>? productCount = null) : IShopStore
{
    // utf8mb4_0900_ai_ci compares primary weights only. ICU at primary strength (case, accents, width
    // and kana type ignored; punctuation and spaces significant) orders and matches names the same way.
    private const CompareOptions Collation =
        CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;

    private static readonly CompareInfo Names = CultureInfo.InvariantCulture.CompareInfo;
    private static readonly StringComparer NameOrder = Names.GetStringComparer(Collation);

    private readonly ConcurrentDictionary<Guid, ShopSnapshot> shops = new();

    /// <summary>Adds or replaces an active partner shop, created and last updated at the Unix epoch.</summary>
    public void Add(Guid id, Guid ownerUserId, string name) =>
        Add(new ShopSnapshot(id, ownerUserId, name, true, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch));

    /// <summary>
    /// Adds or replaces a shop. Like the database's CHECK constraint, refuses an owner on a Dharma shop
    /// and a partner shop without one.
    /// </summary>
    public void Add(ShopSnapshot shop)
    {
        ArgumentNullException.ThrowIfNull(shop);
        if (!ShopRules.IsValidOwnership(shop.OperatedBy, shop.OwnerUserId))
            throw new ArgumentException("A Dharma-operated shop has no owner; a partner shop has one.", nameof(shop));
        shops[shop.Id] = shop;
    }

    public Task<ShopSnapshot?> GetShopAsync(Guid shopId, CancellationToken cancellationToken = default) =>
        Task.FromResult(shops.GetValueOrDefault(shopId));

    public Task<IReadOnlyList<ShopSnapshot>> ListShopsOwnedByAsync(Guid ownerUserId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ShopSnapshot>>(ThenById(shops.Values.Where(shop => shop.OwnerUserId == ownerUserId)
            .OrderBy(shop => shop.Name, NameOrder)).ToArray());

    public Task<PagedResult<ShopOverview>> ListShopsAsync(ShopListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        IEnumerable<ShopSnapshot> matches = shops.Values;
        if (query.OperatedBy is { } operatedBy) matches = matches.Where(shop => shop.OperatedBy == operatedBy);
        if (query.Status != ShopStatusFilter.All)
        {
            var active = query.Status == ShopStatusFilter.Active;
            matches = matches.Where(shop => shop.IsActive == active);
        }
        if (query.OwnerUserId is { } ownerUserId) matches = matches.Where(shop => shop.OwnerUserId == ownerUserId);
        if (query.Search is { } search) matches = matches.Where(shop => LikeContains(shop.Name, search));

        var filtered = matches.ToArray();
        var ordered = (query.SortBy, query.Descending) switch
        {
            (ShopSortField.CreatedAt, false) => filtered.OrderBy(shop => shop.CreatedAtUtc),
            (ShopSortField.CreatedAt, true) => filtered.OrderByDescending(shop => shop.CreatedAtUtc),
            (ShopSortField.UpdatedAt, false) => filtered.OrderBy(shop => shop.UpdatedAtUtc),
            (ShopSortField.UpdatedAt, true) => filtered.OrderByDescending(shop => shop.UpdatedAtUtc),
            (_, true) => filtered.OrderByDescending(shop => shop.Name, NameOrder),
            _ => filtered.OrderBy(shop => shop.Name, NameOrder)
        };
        var page = ThenById(ordered).Skip(query.Skip).Take(query.PageSize).Select(Overview).ToArray();
        return Task.FromResult(new PagedResult<ShopOverview>(page, query.Page, query.PageSize, filtered.Length));
    }

    public Task<ShopOverview?> GetShopOverviewAsync(Guid shopId, CancellationToken cancellationToken = default) =>
        Task.FromResult(shops.TryGetValue(shopId, out var shop) ? Overview(shop) : null);

    public Task StageShopCreateAsync(ShopSnapshot shop, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task StageShopUpdateAsync(ShopSnapshot original, ShopSnapshot updated, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    private ShopOverview Overview(ShopSnapshot shop) => new(shop, productCount?.Invoke(shop.Id) ?? 0);

    // MySQL stores ids as lower-case char(36) text and compares them with ascii_general_ci: ordinal order.
    private static IOrderedEnumerable<ShopSnapshot> ThenById(IOrderedEnumerable<ShopSnapshot> shops) =>
        shops.ThenBy(shop => shop.Id.ToString(), StringComparer.Ordinal);

    /// <summary>
    /// <c>name LIKE '%term%'</c> as MySQL evaluates it: some run of consecutive characters (code points)
    /// of the name matches the term's characters one for one, each pair compared with the collation.
    /// </summary>
    private static bool LikeContains(string name, string term)
    {
        var nameCharacters = Characters(name);
        var termCharacters = Characters(term);
        for (var start = 0; start + termCharacters.Length <= nameCharacters.Length; start++)
        {
            var matched = 0;
            while (matched < termCharacters.Length && Names.Compare(nameCharacters[start + matched], termCharacters[matched], Collation) == 0)
                matched++;
            if (matched == termCharacters.Length) return true;
        }
        return false;
    }

    private static string[] Characters(string text) => text.EnumerateRunes().Select(rune => rune.ToString()).ToArray();
}
