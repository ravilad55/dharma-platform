using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Integration.Tests;

/// <summary>
/// Customer order history (<c>GET api/v1/orders</c>) and Pandit discovery (<c>GET api/v1/pandits</c>)
/// against MySQL: a page whose offset, (page − 1) × pageSize, does not fit in a 32-bit integer is 400
/// with the list's own query error. Without the bound such a page overflowed to a negative OFFSET
/// (MySQL error, 500) or wrapped to a small positive one (rows from another page). Each customer here
/// has five orders and the development seed has eight active Pandits, so a wrapped offset of four
/// would return rows.
/// </summary>
public sealed class CustomerListPagingApiTests(RedisMySqlWebApplicationFactory factory) : IClassFixture<RedisMySqlWebApplicationFactory>
{
    private const int LargestPageThatFits = int.MaxValue / 100 + 1; // 21,474,837 at pageSize 100
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static int phoneSequence;
    private readonly HttpClient client = factory.CreateClient();

    [Theory]
    [InlineData(int.MaxValue)] // offset overflows to −200
    [InlineData(LargestPageThatFits + 1)] // the first page that overflows, to −2,147,483,596
    [InlineData(42_949_674)] // wraps to +4
    public async Task OrderHistory_APageWhoseOffsetOverflows_Is400_WithTheQueryError(int page)
    {
        await SignInWithOrdersAsync(5);

        var response = await client.GetAsync($"/api/v1/orders?page={page}&pageSize=100");

        await AssertPageTooLargeAsync(response, "orders_pagination_invalid");
    }

    [Fact]
    public async Task OrderHistory_TheLargestPageThatFits_IsAnEmptyPage()
    {
        await SignInWithOrdersAsync(5);

        var page = await client.GetFromJsonAsync<JsonElement>($"/api/v1/orders?page={LargestPageThatFits}&pageSize=100", JsonOptions);

        Assert.Equal(0, page.GetProperty("items").GetArrayLength());
        Assert.Equal((5, LargestPageThatFits), (page.GetProperty("totalCount").GetInt32(), page.GetProperty("page").GetInt32()));
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(LargestPageThatFits + 1)]
    [InlineData(42_949_674)]
    public async Task PanditDiscovery_APageWhoseOffsetOverflows_Is400_WithTheQueryError(int page)
    {
        await SignInAsync();
        await factory.Services.SeedDevelopmentPanditsAsync();

        var response = await client.GetAsync($"/api/v1/pandits?page={page}&pageSize=100");

        await AssertPageTooLargeAsync(response, "pandits_query_invalid");
    }

    [Fact]
    public async Task PanditDiscovery_TheLargestPageThatFits_IsAnEmptyPage()
    {
        await SignInAsync();
        await factory.Services.SeedDevelopmentPanditsAsync();

        var page = await client.GetFromJsonAsync<JsonElement>($"/api/v1/pandits?page={LargestPageThatFits}&pageSize=100", JsonOptions);

        Assert.Equal(0, page.GetProperty("items").GetArrayLength());
        Assert.True(page.GetProperty("totalCount").GetInt32() >= 8, "expected the eight seeded active Pandits");
    }

    private static async Task AssertPageTooLargeAsync(HttpResponseMessage response, string code)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"expected 400, got {(int)response.StatusCode}: {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(body);
        Assert.Equal(code, problem.RootElement.GetProperty("code").GetString());
        Assert.Equal("Use a smaller page number.", problem.RootElement.GetProperty("detail").GetString());
    }

    private async Task SignInWithOrdersAsync(int orders)
    {
        var customerId = await SignInAsync();
        await factory.Services.SeedDevelopmentCatalogAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var shopId = await db.PoojaShops.Select(shop => shop.Id).FirstAsync();
        for (var index = 1; index <= orders; index++)
        {
            var createdAtUtc = DateTimeOffset.UtcNow.AddMinutes(-index);
            db.Orders.Add(new OrderRecord
            {
                Id = Guid.NewGuid(),
                OrderNumber = $"DRM-{Guid.NewGuid():N}"[..32],
                CustomerId = customerId,
                ShopId = shopId,
                Status = OrderStatus.Pending,
                Currency = "INR",
                Subtotal = 100m,
                TotalAmount = 100m,
                CreatedAtUtc = createdAtUtc,
                UpdatedAtUtc = createdAtUtc
            });
        }
        await db.SaveChangesAsync();
    }

    /// <summary>Signs in a new customer through the OTP endpoints and uses their token for every request.</summary>
    private async Task<Guid> SignInAsync()
    {
        var phone = $"+91976{Interlocked.Increment(ref phoneSequence):D7}";
        const string deviceId = "customer-paging-device";
        var request = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId });
        var challenge = await request.Content.ReadFromJsonAsync<OtpResponse>(JsonOptions);
        Assert.True(factory.TryGetOtp(phone, out var otp));
        var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = challenge!.ChallengeId, phoneNumber = phone, otp, deviceId });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var session = (await verify.Content.ReadFromJsonAsync<SessionResponse>(JsonOptions))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return session.User.Id;
    }

    private sealed record OtpResponse(Guid ChallengeId);
    private sealed record CustomerResponse(Guid Id);
    private sealed record SessionResponse(CustomerResponse User, string AccessToken);
}
