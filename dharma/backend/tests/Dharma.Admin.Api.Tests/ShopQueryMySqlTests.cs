using System.Data;
using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// <c>GET api/v1/admin/shops</c> and <c>GET api/v1/admin/shops/{id}</c> against the isolated MySQL
/// test server, through the real host: search, filters, sorting and paging done by MySQL; owner
/// summaries with masked phones; product counts; the detail view and its ETag; validation;
/// authorization; and a large collection read with a fixed number of queries.
/// Every test tags its shop names, so tests in this class never see each other's shops.
/// </summary>
public sealed class ShopQueryMySqlTests(AdminMySqlFactory factory, ITestOutputHelper output) : IClassFixture<AdminMySqlFactory>
{
    private const string Device = "shop-query-device";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly string[] SortFields = ["name", "createdAt", "updatedAt"];
    private static readonly string[] SortDirections = ["asc", "desc"];
    private static int phoneSequence;
    private readonly HttpClient client = factory.CreateClient();

    [Fact]
    public async Task Search_MatchesAnyPartOfTheName_CaseInsensitively_WithWildcardsTakenLiterally()
    {
        var admin = await AdminTokenAsync();
        var tag = Tag();
        var ganesh = Shop($"Shop {tag} Ganesh Mart");
        var lakshmi = Shop($"Shop {tag} Lakshmi Stores");
        var percent = Shop($"Shop {tag} 100% Pure");
        var underscore = Shop($"Shop {tag} Under_Score");
        await SeedShopsAsync(ganesh, lakshmi, percent, underscore);

        Assert.Equal(4, (await ListAsync(admin, $"search={Q(tag)}")).TotalCount);
        Assert.Equal([ganesh.Id], Ids(await ListAsync(admin, $"search={Q($"{tag} GANESH")}")));
        Assert.Equal([lakshmi.Id], Ids(await ListAsync(admin, $"search={Q($"{tag} lakshmi sto")}")));
        Assert.Equal([percent.Id], Ids(await ListAsync(admin, $"search={Q($"{tag} 100%")}")));
        Assert.Equal([underscore.Id], Ids(await ListAsync(admin, $"search={Q($"{tag} Under_")}")));
        // As LIKE wildcards these would match "100% Pure" and "100"; taken literally they match nothing.
        Assert.Empty((await ListAsync(admin, $"search={Q($"{tag} %Pure")}")).Items);
        Assert.Empty((await ListAsync(admin, $"search={Q($"{tag} 1_0")}")).Items);

        // No match: an empty page, not an error.
        var none = await ListAsync(admin, $"search={Q($"{tag} nothing")}");
        Assert.Equal((0, 1, 20), (none.TotalCount, none.Page, none.PageSize));
        Assert.Empty(none.Items);

        // A blank search is no filter.
        var everything = await CountShopsAsync();
        Assert.Equal(everything, (await ListAsync(admin, "search=")).TotalCount);
        Assert.Equal(everything, (await ListAsync(admin, $"search={Q("   ")}")).TotalCount);
    }

    [Fact]
    public async Task Filters_ForOperatingModelStatusAndOwner_AreAppliedBeforePaging()
    {
        var admin = await AdminTokenAsync();
        var tag = Tag();
        var (ownerA, _) = await SeedUserAsync(true, "Owner A", RoleCodes.PoojaShop);
        var (ownerB, _) = await SeedUserAsync(true, "Owner B", RoleCodes.PoojaShop);
        var dharmaActive = Shop($"{tag} D1");
        var dharmaInactive = Shop($"{tag} D2", active: false);
        var aActive = Shop($"{tag} A1", ownerA);
        var aInactive = Shop($"{tag} A2", ownerA, active: false);
        var bActive = Shop($"{tag} B1", ownerB);
        await SeedShopsAsync(dharmaActive, dharmaInactive, aActive, aInactive, bActive);
        var search = $"search={Q(tag)}";

        Assert.Equal([dharmaActive.Id, dharmaInactive.Id], Ids(await ListAsync(admin, $"{search}&operatedBy=dharma")));
        Assert.Equal([aActive.Id, aInactive.Id, bActive.Id], Ids(await ListAsync(admin, $"{search}&operatedBy=Partner")));
        Assert.Equal([aActive.Id, bActive.Id, dharmaActive.Id], Ids(await ListAsync(admin, $"{search}&status=active")));
        Assert.Equal([aInactive.Id, dharmaInactive.Id], Ids(await ListAsync(admin, $"{search}&status=inactive")));
        Assert.Equal(5, (await ListAsync(admin, $"{search}&status=all")).TotalCount);
        Assert.Equal([aInactive.Id], Ids(await ListAsync(admin, $"{search}&operatedBy=partner&status=inactive")));

        Assert.Equal([aActive.Id, aInactive.Id], Ids(await ListAsync(admin, $"ownerUserId={ownerA}")));
        Assert.Equal([aActive.Id], Ids(await ListAsync(admin, $"ownerUserId={ownerA}&status=active")));
        Assert.Empty((await ListAsync(admin, $"ownerUserId={ownerA}&operatedBy=dharma")).Items);

        // An owner filter for a user who owns nothing, or does not exist, is an empty page.
        var unknown = await ListAsync(admin, $"ownerUserId={Guid.NewGuid()}");
        Assert.Equal(0, unknown.TotalCount);
        Assert.Empty(unknown.Items);

        // The count is of the filtered shops, and paging happens after filtering.
        var paged = await ListAsync(admin, $"{search}&operatedBy=partner&pageSize=2&page=2");
        Assert.Equal((3, 2, 2), (paged.TotalCount, paged.Page, paged.PageSize));
        Assert.Equal([bActive.Id], Ids(paged));
    }

    [Fact]
    public async Task Sorting_ByEveryField_InBothDirections_EndsWithTheShopId()
    {
        var admin = await AdminTokenAsync();
        var tag = Tag();
        var t0 = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddDays(-10));
        // Two shops share a name, two share a creation time, so the id decides between them.
        var shops = new[]
        {
            Shop($"{tag} C", created: t0.AddMinutes(3), updated: t0.AddMinutes(40)),
            Shop($"{tag} A", created: t0.AddMinutes(1), updated: t0.AddMinutes(50)),
            Shop($"{tag} Same", created: t0.AddMinutes(2), updated: t0.AddMinutes(10)),
            Shop($"{tag} Same", created: t0.AddMinutes(2), updated: t0.AddMinutes(20)),
            Shop($"{tag} B", created: t0.AddMinutes(5), updated: t0.AddMinutes(30))
        };
        await SeedShopsAsync(shops);

        foreach (var sortBy in SortFields)
        {
            foreach (var direction in SortDirections)
            {
                var expected = Sorted(shops, sortBy, direction == "desc").Select(shop => shop.Id).ToArray();
                var actual = Ids(await ListAsync(admin, $"search={Q(tag)}&sortBy={sortBy}&sortDirection={direction}")).ToArray();
                Assert.True(expected.SequenceEqual(actual),
                    $"sortBy={sortBy}&sortDirection={direction}: expected {string.Join(", ", expected)}; got {string.Join(", ", actual)}");
            }
        }

        // The default stays name ascending, as before this step.
        Assert.Equal(Sorted(shops, "name", false).Select(shop => shop.Id), Ids(await ListAsync(admin, $"search={Q(tag)}")));
    }

    [Fact]
    public async Task Paging_IsStable_EvenWhenEveryShopHasTheSameName_AndTheTotalCountIsExact()
    {
        var admin = await AdminTokenAsync();
        var tag = Tag();
        var shops = Enumerable.Range(0, 7).Select(_ => Shop($"{tag} Same")).ToArray();
        await SeedShopsAsync(shops);

        var all = Ids(await ListAsync(admin, $"search={Q(tag)}&pageSize=100")).ToArray();
        var pages = new List<Guid>();
        for (var page = 1; page <= 3; page++)
        {
            var result = await ListAsync(admin, $"search={Q(tag)}&pageSize=3&page={page}");
            Assert.Equal((7, page, 3), (result.TotalCount, result.Page, result.PageSize));
            pages.AddRange(Ids(result));
        }

        Assert.Equal(shops.Select(shop => shop.Id).OrderBy(id => id.ToString(), StringComparer.Ordinal), all);
        Assert.Equal(all, pages);
        Assert.Equal(7, pages.Distinct().Count());
        var beyond = await ListAsync(admin, $"search={Q(tag)}&pageSize=3&page=4");
        Assert.Equal(7, beyond.TotalCount);
        Assert.Empty(beyond.Items);
    }

    [Fact]
    public async Task Owners_AreSummarisedWithMaskedPhones_InactiveOwnersAreShown_AndDharmaShopsHaveNoOwner()
    {
        var admin = await AdminTokenAsync();
        var tag = Tag();
        var (asha, ashaPhone) = await SeedUserAsync(true, "Asha", RoleCodes.PoojaShop);
        var (ravi, raviPhone) = await SeedUserAsync(false, null, RoleCodes.PoojaShop);
        var ashaShop = Shop($"{tag} Asha's", asha, contactPhone: "+91 98111 22233");
        var raviShop = Shop($"{tag} Ravi's", ravi);
        var dharma = Shop($"{tag} Dharma", contactPhone: "+91 98111 44455");
        await SeedShopsAsync(ashaShop, raviShop, dharma);

        var response = await Get($"/api/v1/admin/shops?search={Q(tag)}", admin);
        var body = await response.Content.ReadAsStringAsync();
        var items = JsonSerializer.Deserialize<PagedResult<AdminShopDto>>(body, JsonOptions)!.Items;

        var a = items.Single(item => item.Id == ashaShop.Id);
        Assert.Equal(("partner", (Guid?)asha, "Asha", RoleManagementService.MaskPhone(ashaPhone), (bool?)true),
            (a.OperatedBy, a.OwnerUserId, a.OwnerDisplayName, a.OwnerMaskedPhone, a.OwnerIsActive));
        var r = items.Single(item => item.Id == raviShop.Id);
        Assert.Equal(((Guid?)ravi, (string?)null, RoleManagementService.MaskPhone(raviPhone), (bool?)false),
            (r.OwnerUserId, r.OwnerDisplayName, r.OwnerMaskedPhone, r.OwnerIsActive));
        var d = items.Single(item => item.Id == dharma.Id);
        Assert.Equal(("dharma", (Guid?)null, (string?)null, (string?)null, (bool?)null),
            (d.OperatedBy, d.OwnerUserId, d.OwnerDisplayName, d.OwnerMaskedPhone, d.OwnerIsActive));

        // Nothing unmasked: no owner phone, no shop contact phone, no stored phone field.
        foreach (var phone in new[] { ashaPhone, ashaPhone[3..], raviPhone, raviPhone[3..], "98111 22233", "98111 44455" })
            Assert.DoesNotContain(phone, body, StringComparison.Ordinal);
        Assert.DoesNotContain("phoneNormalized", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("contactPhone", body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("+91******" + ashaPhone[^4..], a.OwnerMaskedPhone);
    }

    [Fact]
    public async Task ProductCounts_CountEveryProductOfEachShop_InTheListAndTheDetail()
    {
        var admin = await AdminTokenAsync();
        var tag = Tag();
        var stocked = Shop($"{tag} Stocked");
        var empty = Shop($"{tag} Empty");
        var other = Shop($"{tag} Other", active: false);
        await SeedShopsAsync(stocked, empty, other);
        await SeedProductsAsync(stocked.Id, 5); // active and inactive, approved and pending review
        await SeedProductsAsync(other.Id, 2);

        var items = (await ListAsync(admin, $"search={Q(tag)}")).Items;

        Assert.Equal(5, items.Single(item => item.Id == stocked.Id).ProductCount);
        Assert.Equal(0, items.Single(item => item.Id == empty.Id).ProductCount);
        Assert.Equal(2, items.Single(item => item.Id == other.Id).ProductCount);
        Assert.Equal(5, (await DetailAsync(admin, stocked.Id)).ProductCount);
        Assert.Equal(0, (await DetailAsync(admin, empty.Id)).ProductCount);
    }

    [Fact]
    public async Task Detail_ReturnsTheProfile_OwnerSummary_ProductCount_AndTheVersionAsETag_And404WhenUnknown()
    {
        var admin = await AdminTokenAsync();
        var tag = Tag();
        var (owner, ownerPhone) = await SeedUserAsync(true, "Meera", RoleCodes.PoojaShop);
        var created = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddDays(-3));
        var updated = created.AddHours(5).AddTicks(1230);
        var shop = Shop($"{tag} Meera Pooja Store", owner, active: false, created: created, updated: updated, city: "Pune", contactPhone: "+91 98111 66677");
        shop.Description = "Flowers and lamps";
        shop.ContactEmail = "meera@example.com";
        var dharma = Shop($"{tag} Central");
        await SeedShopsAsync(shop, dharma);
        await SeedProductsAsync(shop.Id, 2);

        var response = await Get($"/api/v1/admin/shops/{shop.Id}", admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var view = JsonSerializer.Deserialize<AdminShopViewDto>(body, JsonOptions)!;

        Assert.Equal(
            new AdminShopViewDto(shop.Id, shop.Name, "partner", owner, "Flowers and lamps", "+91 98111 66677", "meera@example.com", "Pune",
                false, created, EntityVersion.Truncate(updated), EntityVersion.Of(EntityVersion.Truncate(updated)),
                "Meera", RoleManagementService.MaskPhone(ownerPhone), true, 2),
            view with { CreatedAtUtc = view.CreatedAtUtc.ToUniversalTime(), UpdatedAtUtc = view.UpdatedAtUtc.ToUniversalTime() });
        Assert.Equal($"\"{view.Version}\"", response.Headers.ETag?.ToString());
        Assert.DoesNotContain(ownerPhone[3..], body, StringComparison.Ordinal);

        var central = await DetailAsync(admin, dharma.Id);
        Assert.Equal(("dharma", (Guid?)null, (string?)null, (string?)null, (bool?)null),
            (central.OperatedBy, central.OwnerUserId, central.OwnerDisplayName, central.OwnerMaskedPhone, central.OwnerIsActive));

        var missing = await Get($"/api/v1/admin/shops/{Guid.NewGuid()}", admin);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("application/problem+json", missing.Content.Headers.ContentType?.MediaType);
        Assert.Equal("shop_not_found", (await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/api/v1/admin/shops/not-a-guid", admin)).StatusCode);
    }

    [Fact]
    public async Task InvalidQueries_Are400ProblemDetails_WithTheShopQueryCode()
    {
        var admin = await AdminTokenAsync();
        var cases = new (string Query, string Detail)[]
        {
            ("page=0", "Use page >= 1 and pageSize between 1 and 100."),
            ("pageSize=0", "Use page >= 1 and pageSize between 1 and 100."),
            ("pageSize=101", "Use page >= 1 and pageSize between 1 and 100."),
            ($"page={int.MaxValue}&pageSize=100", "Use a smaller page number."),
            ($"search={new string('x', 101)}", "Use a search term of at most 100 characters."),
            ("operatedBy=platform", "Use operatedBy dharma or partner."),
            ("status=enabled", "Use status all, active or inactive."),
            ("ownerUserId=not-a-guid", "Use ownerUserId as a user id."),
            ($"ownerUserId={Guid.Empty}", "Use ownerUserId as a user id."),
            ("sortBy=productCount", "Use sortBy name, createdAt or updatedAt."),
            ("sortDirection=down", "Use sortDirection asc or desc.")
        };

        foreach (var (query, detail) in cases)
        {
            var response = await Get($"/api/v1/admin/shops?{query}", admin);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(
                (query, HttpStatusCode.BadRequest, "application/problem+json", "shops_query_invalid", detail),
                (query, response.StatusCode, response.Content.Headers.ContentType?.MediaType, problem.GetProperty("code").GetString(), problem.GetProperty("detail").GetString()));
        }

        // A non-number is refused by model binding before the query is built.
        Assert.Equal(HttpStatusCode.BadRequest, (await Get("/api/v1/admin/shops?page=abc", admin)).StatusCode);
    }

    [Fact]
    public async Task OnlyActiveAdministrators_CanListOrReadShops_AndThePartnerRoutesAreUnchanged()
    {
        var tag = Tag();
        var (ownerId, ownerPhone) = await SeedUserAsync(true, "Owner", RoleCodes.PoojaShop);
        var owned = Shop($"{tag} Owned", ownerId);
        var foreign = Shop($"{tag} Foreign");
        await SeedShopsAsync(owned, foreign);
        var owner = (await LoginAsync(ownerPhone)).AccessToken;

        Assert.Equal(HttpStatusCode.Forbidden, (await Get("/api/v1/admin/shops", owner)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get($"/api/v1/admin/shops?ownerUserId={ownerId}", owner)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get($"/api/v1/admin/shops/{owned.Id}", owner)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get($"/api/v1/admin/shops/{foreign.Id}", owner)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Get($"/api/v1/partner/shops/{owned.Id}", owner)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Get($"/api/v1/partner/shops/{foreign.Id}", owner)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/admin/shops")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/api/v1/admin/shops/{owned.Id}")).StatusCode);

        // Removing ADMIN in the database ends access on the very next request.
        var (adminId, adminPhone) = await SeedUserAsync(true, "Admin", RoleCodes.Admin);
        var admin = (await LoginAsync(adminPhone)).AccessToken;
        Assert.Equal(HttpStatusCode.OK, (await Get($"/api/v1/admin/shops/{owned.Id}", admin)).StatusCode);
        await ExecuteAsync(db => db.IdentityUserRoles.Where(ur => ur.UserId == adminId).ExecuteDeleteAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await Get("/api/v1/admin/shops", admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get($"/api/v1/admin/shops/{owned.Id}", admin)).StatusCode);
    }

    [Fact]
    public async Task ALargeCollection_IsFilteredSortedAndPagedByMySql_WithAFixedNumberOfQueries()
    {
        const int total = 2_000;
        var tag = Tag();
        var (owner, _) = await SeedUserAsync(true, "Bulk owner", RoleCodes.PoojaShop);
        var start = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddDays(-2));
        var shops = Enumerable.Range(0, total)
            .Select(i => Shop($"Bulk {tag} {i:D5}", i % 4 == 0 ? owner : null, active: i % 3 != 0, created: start.AddSeconds(i)))
            .ToArray();
        foreach (var chunk in shops.Chunk(500)) await SeedShopsAsync(chunk);
        // Newest first, page 7 of 50 holds shops 1699 down to 1650.
        var stocked = shops[1680];
        await SeedProductsAsync(stocked.Id, 3);
        // A realistic products table for the plans below: three products in each of the first 600 shops.
        await SeedProductsAsync(shops.Take(600).Select(shop => shop.Id).ToArray(), 3);

        var commands = new List<CapturedCommand>();
        await using var db = CapturingContext(commands);
        var service = new ShopAccessService(new EfShopStore(db), new UserSummaryQuery(new EfRoleAdministrationStore(db)));

        var page = await service.ListShopsAsync(ShopListQuery.Create(7, 50, tag, sortBy: "createdAt", sortDirection: "desc"));

        var expected = shops.OrderByDescending(shop => shop.CreatedAtUtc).ThenBy(shop => shop.Id.ToString(), StringComparer.Ordinal)
            .Skip(300).Take(50).Select(shop => shop.Id);
        Assert.Equal(total, page.TotalCount);
        Assert.Equal(expected, page.Items.Select(item => item.Id));
        Assert.Equal(3, page.Items.Single(item => item.Id == stocked.Id).ProductCount);
        Assert.All(page.Items.Where(item => item.Id != stocked.Id), item => Assert.Equal(0, item.ProductCount));
        Assert.All(page.Items.Where(item => item.OwnerUserId is not null), item => Assert.Equal("Bulk owner", item.OwnerDisplayName));

        // The filtered count, the page itself, one grouped product count and one owner batch: no
        // query per shop, and the shops are never all read.
        Assert.Collection(commands,
            count => Assert.Contains("COUNT(*)", count.Text, StringComparison.Ordinal),
            rows => Assert.Contains("LIMIT", rows.Text, StringComparison.Ordinal),
            products => Assert.Contains("GROUP BY", products.Text, StringComparison.Ordinal),
            owners => Assert.Contains("FROM `users`", owners.Text, StringComparison.Ordinal));
        Assert.DoesNotContain("`products`", commands[1].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("`users`", commands[1].Text, StringComparison.Ordinal);

        // Generated SQL and MySQL's plan for each query, for the performance review.
        foreach (var command in commands)
            await ExplainAsync(db, command);

        // A bigger page costs the same number of queries.
        commands.Clear();
        var largest = await service.ListShopsAsync(ShopListQuery.Create(1, 100, tag));
        Assert.Equal(100, largest.Items.Count);
        Assert.All(largest.Items, item => Assert.Equal(3, item.ProductCount));
        Assert.Equal(4, commands.Count);

        // A detail read: the shop, its product count, its owner.
        commands.Clear();
        Assert.Equal(3, (await service.GetShopAsync(stocked.Id))!.ProductCount);
        Assert.Equal(stocked.OwnerUserId is null ? 2 : 3, commands.Count);

        // The shapes the portal will use most, without a name search: the first page of everything,
        // an operating-model and status filter, and one owner's shops.
        var (allShops, activePartners) = (0, 0);
        await ExecuteAsync(async other =>
        {
            allShops = await other.PoojaShops.CountAsync();
            activePartners = await other.PoojaShops.CountAsync(shop => shop.OperatedBy == ShopOperatedBy.Partner && shop.IsActive);
        });
        commands.Clear();
        Assert.Equal(allShops, (await service.ListShopsAsync(ShopListQuery.Create())).TotalCount);
        Assert.Equal(activePartners, (await service.ListShopsAsync(ShopListQuery.Create(operatedBy: "partner", status: "active"))).TotalCount);
        Assert.Equal(total / 4, (await service.ListShopsAsync(ShopListQuery.Create(ownerUserId: owner.ToString()))).TotalCount);
        foreach (var command in commands.Where(command => !command.Text.Contains("`users`", StringComparison.Ordinal)).ToArray())
            await ExplainAsync(db, command);
    }

    // ---- helpers ----

    private static string Tag() => $"q{Guid.NewGuid():N}"[..13];

    private static string Q(string value) => Uri.EscapeDataString(value);

    private static IEnumerable<Guid> Ids(PagedResult<AdminShopDto> page) => page.Items.Select(item => item.Id);

    private static IEnumerable<PoojaShopRecord> Sorted(IEnumerable<PoojaShopRecord> shops, string sortBy, bool descending)
    {
        IOrderedEnumerable<PoojaShopRecord> ordered = (sortBy, descending) switch
        {
            ("createdAt", false) => shops.OrderBy(shop => shop.CreatedAtUtc),
            ("createdAt", true) => shops.OrderByDescending(shop => shop.CreatedAtUtc),
            ("updatedAt", false) => shops.OrderBy(shop => shop.UpdatedAtUtc),
            ("updatedAt", true) => shops.OrderByDescending(shop => shop.UpdatedAtUtc),
            (_, true) => shops.OrderByDescending(shop => shop.Name, StringComparer.Ordinal),
            _ => shops.OrderBy(shop => shop.Name, StringComparer.Ordinal)
        };
        // MySQL compares the char(36) ids in ascii_general_ci: for lower-case GUIDs that is ordinal order.
        return ordered.ThenBy(shop => shop.Id.ToString(), StringComparer.Ordinal);
    }

    private static PoojaShopRecord Shop(string name, Guid? owner = null, bool active = true, DateTimeOffset? created = null,
        DateTimeOffset? updated = null, string? city = null, string? contactPhone = null)
    {
        var createdAt = EntityVersion.Truncate(created ?? DateTimeOffset.UtcNow);
        return new PoojaShopRecord
        {
            Id = Guid.NewGuid(),
            Name = name,
            OperatedBy = owner is null ? ShopOperatedBy.Dharma : ShopOperatedBy.Partner,
            OwnerUserId = owner,
            IsActive = active,
            City = city,
            ContactPhone = contactPhone,
            CreatedAtUtc = createdAt,
            UpdatedAtUtc = EntityVersion.Truncate(updated ?? createdAt)
        };
    }

    private async Task<PagedResult<AdminShopDto>> ListAsync(string token, string query)
    {
        var response = await Get($"/api/v1/admin/shops?{query}", token);
        Assert.Equal((query, HttpStatusCode.OK), (query, response.StatusCode));
        return (await response.Content.ReadFromJsonAsync<PagedResult<AdminShopDto>>(JsonOptions))!;
    }

    private async Task<AdminShopViewDto> DetailAsync(string token, Guid shopId)
    {
        var response = await Get($"/api/v1/admin/shops/{shopId}", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AdminShopViewDto>(JsonOptions))!;
    }

    private Task<HttpResponseMessage> Get(string url, string accessToken)
    {
        var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client.SendAsync(message);
    }

    private async Task<string> AdminTokenAsync()
    {
        var (_, phone) = await SeedUserAsync(true, "Query admin", RoleCodes.Admin);
        return (await LoginAsync(phone)).AccessToken;
    }

    private async Task<LoginSession> LoginAsync(string phone)
    {
        var request = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = Device });
        var challenge = (await request.Content.ReadFromJsonAsync<Challenge>(JsonOptions))!;
        Assert.True(factory.Otp.TryGetOtp(phone, out var otp));
        var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = challenge.ChallengeId, phoneNumber = phone, otp, deviceId = Device });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        return (await verify.Content.ReadFromJsonAsync<LoginSession>(JsonOptions))!;
    }

    private async Task<(Guid Id, string Phone)> SeedUserAsync(bool active, string? name, params string[] roleCodes)
    {
        var id = Guid.NewGuid();
        var phone = $"+91974{Interlocked.Increment(ref phoneSequence):D7}";
        await ExecuteAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            db.IdentityUsers.Add(new IdentityUserRecord { Id = id, PhoneNormalized = phone, PhoneLookupHash = phone, DisplayName = name, IsActive = active, CreatedAt = now, UpdatedAt = now });
            foreach (var role in new[] { Role.Admin, Role.PoojaShop, Role.Customer })
            {
                if (!await db.IdentityRoles.AnyAsync(r => r.Code == role.Code))
                    db.IdentityRoles.Add(new IdentityRoleRecord { Id = role.Id, Code = role.Code, Description = role.Description });
            }
            await db.SaveChangesAsync();
            foreach (var code in roleCodes)
            {
                var roleId = (await db.IdentityRoles.SingleAsync(r => r.Code == code)).Id;
                db.IdentityUserRoles.Add(new IdentityUserRoleRecord { UserId = id, RoleId = roleId, AssignedAt = now });
            }
            await db.SaveChangesAsync();
        });
        return (id, phone);
    }

    private Task SeedShopsAsync(params PoojaShopRecord[] shops) => ExecuteAsync(async db =>
    {
        db.PoojaShops.AddRange(shops);
        await db.SaveChangesAsync();
    });

    private Task SeedProductsAsync(Guid shopId, int count) => SeedProductsAsync([shopId], count);

    /// <summary><paramref name="perShop"/> products in each shop, in mixed states: every other one inactive, every third one awaiting review.</summary>
    private Task SeedProductsAsync(Guid[] shopIds, int perShop) => ExecuteAsync(async db =>
    {
        var now = EntityVersion.Truncate(DateTimeOffset.UtcNow);
        var categoryId = Guid.NewGuid();
        db.ProductCategories.Add(new ProductCategoryRecord { Id = categoryId, Name = $"Cat {categoryId:N}", IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now });
        foreach (var shopId in shopIds)
        {
            for (var i = 0; i < perShop; i++)
            {
                db.Products.Add(new ProductRecord
                {
                    Id = Guid.NewGuid(), PoojaShopId = shopId, CategoryId = categoryId, Name = $"Item {i}", Sku = $"SKU-{i}", Price = 10m,
                    IsActive = i % 2 == 0, IsAvailable = true,
                    ApprovalStatus = i % 3 == 1 ? ProductApprovalStatus.PendingReview : ProductApprovalStatus.Approved,
                    CreatedAtUtc = now, UpdatedAtUtc = now
                });
            }
        }
        await db.SaveChangesAsync();
    });

    private async Task<int> CountShopsAsync()
    {
        var count = 0;
        await ExecuteAsync(async db => count = await db.PoojaShops.CountAsync());
        return count;
    }

    private async Task ExecuteAsync(Func<DharmaDbContext, Task> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<DharmaDbContext>());
    }

    /// <summary>A context on this test's database that records every command it sends.</summary>
    private DharmaDbContext CapturingContext(List<CapturedCommand> commands)
    {
        string connectionString;
        using (var scope = factory.Services.CreateScope())
            connectionString = scope.ServiceProvider.GetRequiredService<DharmaDbContext>().Database.GetConnectionString()!;
        var options = new DbContextOptionsBuilder<DharmaDbContext>()
            .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString))
            .AddInterceptors(new CommandCapture(commands))
            .Options;
        return new DharmaDbContext(options);
    }

    /// <summary>Writes the statement and <c>EXPLAIN FORMAT=TREE</c> for it, with the same parameter values, to the test output.</summary>
    private async Task ExplainAsync(DharmaDbContext db, CapturedCommand command)
    {
        output.WriteLine("SQL:");
        output.WriteLine(command.Text);
        var connection = db.Database.GetDbConnection();
        var opened = connection.State != ConnectionState.Open;
        if (opened) await connection.OpenAsync();
        try
        {
            await using var explain = connection.CreateCommand();
            explain.CommandText = "EXPLAIN FORMAT=TREE " + command.Text;
            foreach (var (name, value) in command.Parameters)
            {
                var parameter = explain.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value ?? DBNull.Value;
                explain.Parameters.Add(parameter);
            }
            await using var reader = await explain.ExecuteReaderAsync();
            output.WriteLine("PLAN:");
            while (await reader.ReadAsync()) output.WriteLine(reader.GetString(0));
            output.WriteLine(string.Empty);
        }
        finally
        {
            if (opened) await connection.CloseAsync();
        }
    }

    private sealed record CapturedCommand(string Text, (string Name, object? Value)[] Parameters);

    private sealed class CommandCapture(List<CapturedCommand> commands) : DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Record(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        private void Record(DbCommand command) => commands.Add(new CapturedCommand(command.CommandText,
            command.Parameters.Cast<DbParameter>().Select(p => (p.ParameterName, (object?)p.Value)).ToArray()));
    }

    private sealed record Challenge(Guid ChallengeId);
    private sealed record LoginSession(string AccessToken, string RefreshToken);
}
