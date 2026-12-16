using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Page numbers whose offset, (page − 1) × pageSize, does not fit in a 32-bit integer, on every paged
/// list of the admin API host, against the isolated MySQL server. Each list refuses them with its own
/// 400 code instead of letting the offset overflow, and still answers the largest page that fits with
/// an ordinary empty page. Every list holds more than four rows, so a wrapped offset would show rows.
/// </summary>
public sealed class PagingOverflowMySqlTests(AdminMySqlFactory factory) : IClassFixture<AdminMySqlFactory>
{
    private const string Device = "paging-overflow-device";
    private const string PageTooLarge = "Use a smaller page number.";
    private const int PageSize = 100;

    /// <summary>The largest page whose offset fits: (21,474,837 − 1) × 100 = 2,147,483,600.</summary>
    private const int LargestPage = int.MaxValue / PageSize + 1;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static int phoneSequence;
    private readonly HttpClient client = factory.CreateClient();

    /// <summary>
    /// Pages whose offset (page − 1) × 100 overflows a 32-bit integer: to −200; to −2,147,483,596 (the
    /// first page that overflows); and to +4, which would quietly return rows from the start of the list.
    /// </summary>
    public static TheoryData<int> OverflowingPages => new() { int.MaxValue, LargestPage + 1, 42_949_674 };

    [Theory]
    [MemberData(nameof(OverflowingPages))]
    public async Task EveryPagedList_RefusesAPageWhoseOffsetOverflows_WithItsOwnCode(int page)
    {
        var (admin, owner, shopId) = await SeedAsync();
        var lists = Lists(admin, owner, shopId);

        var answers = new List<string>();
        foreach (var (url, token, _) in lists)
            answers.Add(await DescribeAsync(url, await Get($"{url}?page={page}&pageSize={PageSize}", token)));

        var expected = lists.Select(list => $"{list.Url}: 400 application/problem+json {list.Code} \"{PageTooLarge}\"").ToArray();
        Assert.True(expected.SequenceEqual(answers), $"page {page}:{Environment.NewLine}{string.Join(Environment.NewLine, answers)}");
    }

    [Fact]
    public async Task EveryPagedList_AnswersTheLargestPageThatFits_WithAnEmptyPage()
    {
        var (admin, owner, shopId) = await SeedAsync();

        foreach (var (url, token, _) in Lists(admin, owner, shopId))
        {
            var response = await Get($"{url}?page={LargestPage}&pageSize={PageSize}", token);
            Assert.Equal((url, HttpStatusCode.OK), (url, response.StatusCode));
            var page = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal(
                (url, LargestPage, PageSize, 0),
                (url, page.GetProperty("page").GetInt32(), page.GetProperty("pageSize").GetInt32(), page.GetProperty("items").GetArrayLength()));
            Assert.True(page.GetProperty("totalCount").GetInt32() > 4, $"GET {url}: expected more than four rows");
        }
    }

    /// <summary>Status, media type and problem code and detail; or, for a page of rows, how many rows came back.</summary>
    private static async Task<string> DescribeAsync(string url, HttpResponseMessage response)
    {
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var detail = body.TryGetProperty("items", out var items)
            ? $"{items.GetArrayLength()} rows"
            : $"{(body.TryGetProperty("code", out var code) ? code.GetString() : "(no code)")} \"{(body.TryGetProperty("detail", out var text) ? text.GetString() : null)}\"";
        return $"{url}: {(int)response.StatusCode} {mediaType} {detail}";
    }

    /// <summary>Every paged list of the admin API host, the token that may read it, and its 400 code.</summary>
    private static (string Url, string Token, string Code)[] Lists(string admin, string owner, Guid shopId) =>
    [
        ("/api/v1/admin/products", admin, "products_query_invalid"),
        ($"/api/v1/partner/shops/{shopId}/products", owner, "products_query_invalid"),
        ("/api/v1/admin/product-categories", admin, "categories_query_invalid"),
        ("/api/v1/admin/users", admin, "users_query_invalid"),
        ("/api/v1/admin/shops", admin, "shops_query_invalid"),
        ("/api/v1/products", admin, "products_query_invalid")
    ];

    /// <summary>
    /// An admin, a shop owner with an active shop holding six customer-visible products, six categories,
    /// four more users and five more shops; returns both tokens and the owner's shop.
    /// </summary>
    private async Task<(string Admin, string Owner, Guid ShopId)> SeedAsync()
    {
        var (_, adminPhone) = await SeedUserAsync("Paging admin", RoleCodes.Admin);
        var (ownerId, ownerPhone) = await SeedUserAsync("Paging owner", RoleCodes.PoojaShop);
        for (var i = 0; i < 4; i++) await SeedUserAsync($"Paging customer {i}", RoleCodes.Customer);

        var shopId = Guid.NewGuid();
        await ExecuteAsync(async db =>
        {
            var now = EntityVersion.Truncate(DateTimeOffset.UtcNow);
            db.PoojaShops.Add(new PoojaShopRecord
            {
                Id = shopId, OperatedBy = ShopOperatedBy.Partner, OwnerUserId = ownerId, Name = "Paging owner shop",
                IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now
            });
            for (var i = 0; i < 5; i++)
            {
                db.PoojaShops.Add(new PoojaShopRecord
                {
                    Id = Guid.NewGuid(), OperatedBy = ShopOperatedBy.Dharma, Name = $"Paging shop {i}", IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now
                });
            }

            var categoryIds = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray();
            foreach (var categoryId in categoryIds)
                db.ProductCategories.Add(new ProductCategoryRecord { Id = categoryId, Name = $"Paging {categoryId:N}", IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now });
            for (var i = 0; i < 6; i++)
            {
                db.Products.Add(new ProductRecord
                {
                    Id = Guid.NewGuid(), PoojaShopId = shopId, CategoryId = categoryIds[i], Name = $"Paging item {i}", Sku = $"PAGE-{i}", Price = 10m,
                    IsActive = true, IsAvailable = true, ApprovalStatus = ProductApprovalStatus.Approved, CreatedAtUtc = now, UpdatedAtUtc = now
                });
            }
            await db.SaveChangesAsync();
        });

        return ((await LoginAsync(adminPhone)).AccessToken, (await LoginAsync(ownerPhone)).AccessToken, shopId);
    }

    private Task<HttpResponseMessage> Get(string url, string accessToken)
    {
        var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client.SendAsync(message);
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

    private async Task<(Guid Id, string Phone)> SeedUserAsync(string name, string roleCode)
    {
        var id = Guid.NewGuid();
        var phone = $"+91973{Interlocked.Increment(ref phoneSequence):D7}";
        await ExecuteAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            db.IdentityUsers.Add(new IdentityUserRecord { Id = id, PhoneNormalized = phone, PhoneLookupHash = phone, DisplayName = name, IsActive = true, CreatedAt = now, UpdatedAt = now });
            foreach (var role in new[] { Role.Admin, Role.PoojaShop, Role.Customer })
            {
                if (!await db.IdentityRoles.AnyAsync(r => r.Code == role.Code))
                    db.IdentityRoles.Add(new IdentityRoleRecord { Id = role.Id, Code = role.Code, Description = role.Description });
            }
            await db.SaveChangesAsync();
            var roleId = (await db.IdentityRoles.SingleAsync(r => r.Code == roleCode)).Id;
            db.IdentityUserRoles.Add(new IdentityUserRoleRecord { UserId = id, RoleId = roleId, AssignedAt = now });
            await db.SaveChangesAsync();
        });
        return (id, phone);
    }

    private async Task ExecuteAsync(Func<DharmaDbContext, Task> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<DharmaDbContext>());
    }

    private sealed record Challenge(Guid ChallengeId);
    private sealed record LoginSession(string AccessToken, string RefreshToken);
}
