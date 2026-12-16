using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Proves that <see cref="InMemoryShopStore"/>, the shop store of the database-free admin host, answers
/// shop queries exactly like <c>EfShopStore</c> on the isolated MySQL server. The same dataset
/// (<see cref="ShopQueryDataset"/>) is in both. Each query is built by <see cref="ShopListQuery.Create"/>,
/// as the API builds it, and both stores must return the same total, page, page size and rows: every
/// field, product count and position.
/// </summary>
public sealed class ShopQueryConsistencyMySqlTests(ShopQueryDataset data, ITestOutputHelper output) : IClassFixture<ShopQueryDataset>
{
    private static readonly string?[] Searches =
    [
        null, "   ", "ganesh", "GANESH", "gaṇeśa", "sri", "śrī", "shri ganesh pooja store", "pooja", "cafe", "CAFÉ",
        "गणेश", "पूजा", "ॐ", "কালী", "ஸ்டோர்", "ss", "ß", "strasse", "straße", "ae", "æ", "lakshmi", "lakṣmī",
        "%", "100%", "_", "under_", "\\", "'", "&", "-", "sai ram", "sai-ram", "sairam", "ganga jal", "ganga  jal",
        "om", "ｏｍ", "7", "a", "zzz"
    ];

    private static readonly string?[] OperatingModels = [null, "dharma", "partner"];
    private static readonly string?[] Statuses = [null, "active", "inactive"];
    private static readonly int[] PageSizes = [1, 2, 5, 7, 20, 100];

    private static readonly (string? SortBy, string? Direction)[] Sorts =
    [
        (null, null), ("name", "asc"), ("name", "desc"), ("createdAt", "asc"), ("createdAt", "desc"), ("updatedAt", "asc"), ("updatedAt", "desc")
    ];

    private static readonly string?[] CombinedSearches = [null, "pooja", "ganesh", "a", "स", "-"];
    private static readonly (string SortBy, string Direction)[] CombinedSorts = [("name", "desc"), ("createdAt", "asc"), ("updatedAt", "desc")];
    private static readonly int[] CombinedPages = [1, 2];

    /// <summary>Names of the dataset that are equal under the collation (case and accents ignored; "ß" sorts as "ss").</summary>
    private static readonly string[][] EqualNames =
    [
        ["Shri Ganesh Pooja Store", "shri ganesh pooja store", "SHRI GANESH POOJA STORE"],
        ["Café Pooja", "CAFE POOJA", "Cafe Pooja"],
        ["Straße Pooja", "Strasse Pooja"]
    ];

    [Fact]
    public Task EverySearch_InEverySort_GivesTheSameRows() =>
        AssertSameAsync(
            from search in Searches
            from sort in Sorts
            select ShopListQuery.Create(1, 100, search, sortBy: sort.SortBy, sortDirection: sort.Direction));

    [Fact]
    public Task EveryFilterCombination_InEverySort_GivesTheSameRows() =>
        AssertSameAsync(
            from operatedBy in OperatingModels
            from status in Statuses
            from owner in data.OwnerFilters
            from sort in Sorts
            select ShopListQuery.Create(1, 100, null, operatedBy, status, owner?.ToString(), sort.SortBy, sort.Direction));

    [Fact]
    public Task EveryPage_OfEveryPageSize_InEverySort_IsTheSame() =>
        AssertSameAsync(
            from sort in Sorts
            from pageSize in PageSizes
            from page in Enumerable.Range(1, data.Shops.Count / pageSize + 2).Append(1_000)
            select ShopListQuery.Create(page, pageSize, sortBy: sort.SortBy, sortDirection: sort.Direction));

    /// <summary>Searches, filters, sorts and pages together: every combination of a shorter list of each.</summary>
    [Fact]
    public Task SearchFiltersSortAndPage_Combined_GiveTheSameRows() =>
        AssertSameAsync(
            from search in CombinedSearches
            from operatedBy in OperatingModels
            from status in Statuses
            from owner in data.OwnerFilters
            from sort in CombinedSorts
            from page in CombinedPages
            select ShopListQuery.Create(page, 3, search, operatedBy, status, owner?.ToString(), sort.SortBy, sort.Direction));

    [Fact]
    public async Task ShopOverviews_AndEachOwnersShops_AreTheSame()
    {
        await using var scope = data.Factory.Services.CreateAsyncScope();
        var mySql = MySqlStore(scope);

        foreach (var shopId in data.Shops.Select(shop => shop.Id).Append(data.NotAUser).Append(Guid.Empty))
            Assert.Equal(await mySql.GetShopOverviewAsync(shopId), await data.Memory.GetShopOverviewAsync(shopId));
        foreach (var owner in data.OwnerFilters.OfType<Guid>())
            Assert.Equal(await mySql.ListShopsOwnedByAsync(owner), await data.Memory.ListShopsOwnedByAsync(owner));

        Assert.Equal(data.Shops.Count(shop => shop.OwnerUserId == data.OwnerA), (await mySql.ListShopsOwnedByAsync(data.OwnerA)).Count);
        Assert.Contains(data.Shops, shop => data.ProductCountOf(shop.Id) > 0);
    }

    /// <summary>
    /// The behaviour the in-memory store copies, checked on both stores so the comparison above can
    /// never pass by both being empty or both being wrong in the same way.
    /// </summary>
    [Fact]
    public async Task BothStores_MatchAndOrderNames_LikeTheMySqlCollation()
    {
        await using var scope = data.Factory.Services.CreateAsyncScope();
        foreach (var store in new IShopStore[] { MySqlStore(scope), data.Memory })
        {
            // Case, accents and width are ignored; spaces and punctuation are not; LIKE compares
            // character by character, so "ß" and "ss" do not find each other although they sort as equal.
            Assert.Equal(["CAFE POOJA", "Cafe Pooja", "Café Pooja"], await MatchesAsync(store, "cafe"));
            Assert.Equal(["Śrī Gaṇeśa Bhaṇḍār"], await MatchesAsync(store, "sri"));
            Assert.Equal(["Om & Sons", "ＯＭ Fullwidth Store"], await MatchesAsync(store, "om"));
            Assert.Equal(["Strasse Pooja"], await MatchesAsync(store, "ss"));
            Assert.Equal(["Straße Pooja"], await MatchesAsync(store, "ß"));
            Assert.Empty(await MatchesAsync(store, "ae"));
            Assert.Equal(["Æsir Agarbatti"], await MatchesAsync(store, "æ"));
            Assert.Equal(["Sai-Ram Traders"], await MatchesAsync(store, "sai-ram"));
            Assert.Equal(["ganga jal kendra"], await MatchesAsync(store, "ganga jal"));
            Assert.Equal(["श्री गणेश पूजा भंडार"], await MatchesAsync(store, "गणेश"));
            // LIKE wildcards and the escape character are literal.
            Assert.Equal(["100% Pure Samagri"], await MatchesAsync(store, "%"));
            Assert.Equal(["Under_score Traders"], await MatchesAsync(store, "_"));
            Assert.Equal(["Back\\slash Mart"], await MatchesAsync(store, "\\"));

            var names = (await store.ListShopsAsync(ShopListQuery.Create(1, 100))).Items.Select(item => item.Shop).ToList();
            int At(string name) => names.FindIndex(shop => shop.Name == name);
            Assert.Equal(["100% Pure Samagri", "24x7 Pooja Mart", "7 Rishi Samagri", "Aarti Kendra", "Æsir Agarbatti", "Back\\slash Mart"],
                names.Take(6).Select(shop => shop.Name));
            Assert.True(At("Sai Ram Traders") < At("Sai-Ram Traders") && At("Sai-Ram Traders") < At("SaiRam Traders"));
            Assert.True(At("Strasse Pooja") > At("Śrī Gaṇeśa Bhaṇḍār") && At("Under_score Traders") > At("Strasse Pooja"));
            Assert.True(At("ॐ पूजा सामग्री") > At("ＯＭ Fullwidth Store") && At("মা কালী ভান্ডার") > At("श्री गणेश पूजा भंडार")
                && At("முருகன் பூஜை ஸ்டோர்") > At("মা কালী ভান্ডার"));
            // Names equal under the collation sit together, in shop-id order.
            foreach (var equal in EqualNames)
            {
                var group = names.Where(shop => equal.Contains(shop.Name)).ToList();
                var positions = group.Select(shop => names.IndexOf(shop)).ToArray();
                Assert.True(group.Count >= equal.Length, string.Join(", ", equal));
                Assert.Equal(Enumerable.Range(positions[0], positions.Length), positions);
                Assert.Equal(group.Select(shop => shop.Id.ToString()).Order(StringComparer.Ordinal), group.Select(shop => shop.Id.ToString()));
            }
        }
    }

    private async Task AssertSameAsync(IEnumerable<ShopListQuery> queries)
    {
        await using var scope = data.Factory.Services.CreateAsyncScope();
        var mySql = MySqlStore(scope);
        var mismatches = new List<string>();
        var compared = 0;
        var rows = 0;
        var withRows = 0;
        foreach (var query in queries)
        {
            var expected = await mySql.ListShopsAsync(query);
            var actual = await data.Memory.ListShopsAsync(query);
            compared++;
            rows += expected.Items.Count;
            if (expected.Items.Count > 0) withRows++;
            if ((expected.TotalCount, expected.Page, expected.PageSize) != (actual.TotalCount, actual.Page, actual.PageSize) || !expected.Items.SequenceEqual(actual.Items))
                mismatches.Add($"{Describe(query)}{Environment.NewLine}  MySQL:  {Describe(expected)}{Environment.NewLine}  memory: {Describe(actual)}");
        }

        output.WriteLine($"{compared} queries ({withRows} with rows, {rows} rows from MySQL); {mismatches.Count} differ.");
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} of {compared} queries differ:{Environment.NewLine}{string.Join(Environment.NewLine, mismatches.Take(10))}");
        Assert.True(withRows > 0, "No query returned rows, so nothing was compared.");
    }

    private static EfShopStore MySqlStore(AsyncServiceScope scope) =>
        Assert.IsType<EfShopStore>(scope.ServiceProvider.GetRequiredService<IShopStore>());

    /// <summary>The names a search finds, in name order; equal names (under the collation) in ordinal order.</summary>
    private static async Task<IEnumerable<string>> MatchesAsync(IShopStore store, string search) =>
        (await store.ListShopsAsync(ShopListQuery.Create(1, 100, search))).Items.Select(item => item.Shop.Name).Order(StringComparer.Ordinal);

    private static string Describe(ShopListQuery query) => string.Join(' ',
        $"search={(query.Search is null ? "-" : "'" + query.Search + "'")}",
        $"operatedBy={query.OperatedBy?.ToString() ?? "-"}",
        $"status={query.Status}",
        $"owner={query.OwnerUserId?.ToString() ?? "-"}",
        $"sort={query.SortBy} {(query.Descending ? "desc" : "asc")}",
        $"page={query.Page} pageSize={query.PageSize}");

    private static string Describe(PagedResult<ShopOverview> result) =>
        $"total {result.TotalCount}, page {result.Page}/{result.PageSize}: [{string.Join(" | ", result.Items.Select(item => $"{item.Shop.Name} ({item.ProductCount})"))}]";
}

/// <summary>
/// One dataset, in a fresh database on the isolated MySQL server and in an <see cref="InMemoryShopStore"/>:
/// names that are equal ignoring case, accents or width; an exact duplicate; names in Devanagari, Bengali
/// and Tamil; LIKE wildcards, the escape character and other punctuation; Dharma and partner shops,
/// active and inactive; two owners with shops, one owner without; equal creation and update times;
/// and zero to three products per shop in mixed states.
/// </summary>
public sealed class ShopQueryDataset : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    /// <summary>Name; owner A, B or none (Dharma-operated); active; creation and update times as slots; products.</summary>
    private static readonly (string Name, char Owner, bool Active, int Created, int Updated, int Products)[] Rows =
    [
        ("Dharma Samagri Store", 'D', true, 0, 30, 3),
        ("Dharma Seva Kendra", 'D', false, 1, 1, 0),
        ("Shri Ganesh Pooja Store", 'A', true, 2, 12, 2),
        ("shri ganesh pooja store", 'B', true, 2, 12, 1),
        ("SHRI GANESH POOJA STORE", 'A', false, 2, 25, 0),
        ("Shri Ganesh Pooja Store", 'B', true, 3, 3, 0),
        ("Śrī Gaṇeśa Bhaṇḍār", 'B', true, 4, 18, 2),
        ("Café Pooja", 'A', true, 5, 18, 1),
        ("CAFE POOJA", 'D', true, 6, 6, 0),
        ("Cafe Pooja", 'B', false, 7, 19, 3),
        ("श्री गणेश पूजा भंडार", 'A', true, 8, 8, 2),
        ("ॐ पूजा सामग्री", 'B', false, 9, 20, 0),
        ("दुर्गा स्टोर", 'D', true, 10, 10, 1),
        ("মা কালী ভান্ডার", 'A', true, 11, 21, 0),
        ("முருகன் பூஜை ஸ்டோர்", 'B', true, 11, 21, 1),
        ("Om & Sons", 'A', true, 13, 13, 0),
        ("ＯＭ Fullwidth Store", 'B', true, 14, 22, 2),
        ("100% Pure Samagri", 'B', true, 15, 15, 1),
        ("Under_score Traders", 'A', false, 16, 23, 0),
        ("Back\\slash Mart", 'D', true, 17, 17, 2),
        ("Krishna's Pooja Ghar", 'B', true, 18, 24, 0),
        ("Sai Ram Traders", 'A', true, 19, 26, 1),
        ("Sai-Ram Traders", 'B', true, 19, 26, 0),
        ("SaiRam Traders", 'A', false, 19, 26, 3),
        ("Straße Pooja", 'B', true, 22, 22, 0),
        ("Strasse Pooja", 'A', true, 23, 27, 1),
        ("Æsir Agarbatti", 'D', false, 24, 24, 0),
        ("Aarti Kendra", 'A', true, 25, 28, 2),
        ("Lakshmi Stores", 'B', true, 26, 26, 0),
        ("Lakṣmī Stores", 'A', true, 27, 29, 1),
        ("24x7 Pooja Mart", 'B', false, 28, 28, 0),
        ("7 Rishi Samagri", 'A', true, 29, 31, 2),
        ("Ganga  Jal Kendra", 'A', true, 30, 30, 0),
        ("ganga jal kendra", 'B', true, 31, 32, 1)
    ];

    private readonly List<ShopSnapshot> shops = [];
    private readonly Dictionary<Guid, int> productCounts = [];

    public ShopQueryDataset() => Memory = new InMemoryShopStore(ProductCountOf);

    public AdminMySqlFactory Factory { get; } = new();
    public InMemoryShopStore Memory { get; }
    public IReadOnlyList<ShopSnapshot> Shops => shops;
    public Guid OwnerA { get; } = Guid.NewGuid();
    public Guid OwnerB { get; } = Guid.NewGuid();

    /// <summary>A user who owns no shop.</summary>
    public Guid OwnerWithoutShops { get; } = Guid.NewGuid();

    /// <summary>An id that is no user's.</summary>
    public Guid NotAUser { get; } = Guid.NewGuid();

    /// <summary>No owner filter, both owners, the owner without shops, and an id that is no user's.</summary>
    public IReadOnlyList<Guid?> OwnerFilters => [null, OwnerA, OwnerB, OwnerWithoutShops, NotAUser];

    public int ProductCountOf(Guid shopId) => productCounts.GetValueOrDefault(shopId);

    public async Task InitializeAsync()
    {
        await Factory.InitializeAsync();
        for (var i = 0; i < Rows.Length; i++)
        {
            var row = Rows[i];
            var owner = row.Owner switch { 'A' => OwnerA, 'B' => OwnerB, _ => (Guid?)null };
            shops.Add(new ShopSnapshot(
                Guid.NewGuid(), owner, row.Name, row.Active, At(row.Created), At(row.Updated),
                owner is null ? ShopOperatedBy.Dharma : ShopOperatedBy.Partner,
                Description: i % 4 == 0 ? $"Pooja samagri {i}" : null,
                ContactPhone: i % 5 == 0 ? "+91 22 2534 0000" : null,
                ContactEmail: i % 6 == 0 ? $"orders{i}@example.com" : null,
                City: (i % 3) switch { 0 => "Varanasi", 1 => null, _ => "Pune" }));
            productCounts[shops[^1].Id] = row.Products;
        }

        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
            var now = EntityVersion.Truncate(DateTimeOffset.UtcNow);
            foreach (var (userId, index) in new[] { OwnerA, OwnerB, OwnerWithoutShops }.Select((id, index) => (id, index)))
            {
                var phone = $"+9197200000{index:D2}";
                db.IdentityUsers.Add(new IdentityUserRecord { Id = userId, PhoneNormalized = phone, PhoneLookupHash = phone, DisplayName = $"Owner {index}", IsActive = true, CreatedAt = now, UpdatedAt = now });
            }
            var categoryId = Guid.NewGuid();
            db.ProductCategories.Add(new ProductCategoryRecord { Id = categoryId, Name = "Consistency", IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now });
            foreach (var shop in shops)
            {
                db.PoojaShops.Add(new PoojaShopRecord
                {
                    Id = shop.Id, OperatedBy = shop.OperatedBy, OwnerUserId = shop.OwnerUserId, Name = shop.Name, Description = shop.Description,
                    ContactPhone = shop.ContactPhone, ContactEmail = shop.ContactEmail, City = shop.City, IsActive = shop.IsActive,
                    CreatedAtUtc = shop.CreatedAtUtc, UpdatedAtUtc = shop.UpdatedAtUtc
                });
                for (var k = 0; k < productCounts[shop.Id]; k++)
                {
                    db.Products.Add(new ProductRecord
                    {
                        Id = Guid.NewGuid(), PoojaShopId = shop.Id, CategoryId = categoryId, Name = $"Item {k}", Sku = $"CONS-{k}", Price = 10m,
                        IsActive = k % 2 == 0, IsAvailable = k != 2,
                        ApprovalStatus = k % 3 == 1 ? ProductApprovalStatus.PendingReview : ProductApprovalStatus.Approved,
                        CreatedAtUtc = now, UpdatedAtUtc = now
                    });
                }
            }
            await db.SaveChangesAsync();
        }

        foreach (var shop in shops) Memory.Add(shop);
    }

    public async Task DisposeAsync()
    {
        await ((IAsyncLifetime)Factory).DisposeAsync();
        await Factory.DisposeAsync();
    }

    /// <summary>A time slot, to the microsecond (as <c>datetime(6)</c> stores it); equal slots give equal times.</summary>
    private static DateTimeOffset At(int slot) => Start.AddMinutes(slot * 41).AddTicks(slot * 1_234_560L);
}
