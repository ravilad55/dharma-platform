using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;

namespace Dharma.Admin.Api.Tests;

public sealed class AdminApiTests : IClassFixture<AdminApiFactory>, IAsyncLifetime
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Guid OwnerAShopId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid OwnerBShopId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private const string Device = "admin-api-device";
    private const string AdminPhone = "+919400000001";
    private const string OwnerAPhone = "+919400000002";
    private const string OwnerBPhone = "+919400000003";
    private const string CustomerPhone = "+919400000004";

    private readonly AdminApiFactory factory;
    private readonly HttpClient client;

    public AdminApiTests(AdminApiFactory factory)
    {
        this.factory = factory;
        client = factory.CreateClient();
    }

    public async Task InitializeAsync()
    {
        if (await factory.Identity.GetUserByPhoneAsync(AdminPhone, default) is not null) return;
        await factory.SeedUserAsync(AdminPhone, RoleCodes.Admin);
        var ownerA = await factory.SeedUserAsync(OwnerAPhone, RoleCodes.PoojaShop);
        var ownerB = await factory.SeedUserAsync(OwnerBPhone, RoleCodes.PoojaShop);
        await factory.SeedUserAsync(CustomerPhone, RoleCodes.Customer);
        factory.Shops.Add(OwnerAShopId, ownerA.Id, "Owner A Shop");
        factory.Shops.Add(OwnerBShopId, ownerB.Id, "Owner B Shop");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Host_StartsIndependently_WithAnonymousHealthAndRoot()
    {
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        var root = await client.GetFromJsonAsync<JsonElement>("/api/v1");
        Assert.Equal("Dharma Admin API", root.GetProperty("name").GetString());
    }

    [Fact]
    public async Task EveryApiRoute_RequiresAuthentication()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/admin/shops")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/product-categories")).StatusCode);
    }

    [Fact]
    public async Task CustomerRoutes_DoNotExistOnTheAdminApi()
    {
        var admin = await LoginAsync(AdminPhone);

        Assert.Equal(HttpStatusCode.NotFound, (await Get("/api/v1/cart", admin.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/api/v1/orders", admin.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/api/v1/addresses", admin.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task AdminLogin_IssuesAdminAudienceTokens_AndAdminRefreshTokens()
    {
        var admin = await LoginAsync(AdminPhone);

        Assert.Equal([AuthPolicyOptions.AdminAudience], new JwtSecurityTokenHandler().ReadJwtToken(admin.AccessToken).Audiences);
        Assert.StartsWith(AuthPolicyOptions.AdminRefreshTokenPrefix, admin.RefreshToken, StringComparison.Ordinal);

        var refresh = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = admin.RefreshToken, deviceId = Device });
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
    }

    [Fact]
    public async Task CustomerAudienceToken_IsRejected_EvenForARealAdminSession()
    {
        var user = (await factory.Identity.GetUserByPhoneAsync(AdminPhone, default))!;
        var session = await factory.SeedSessionAsync(user);
        var customerToken = AdminApiFactory.MintAccessToken(user, session, AuthPolicyOptions.CustomerAudience, RoleCodes.Admin);
        var adminToken = AdminApiFactory.MintAccessToken(user, session, AuthPolicyOptions.AdminAudience, RoleCodes.Admin);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get("/api/v1/admin/shops", customerToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get($"/api/v1/admin/shops/{OwnerAShopId}", customerToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get("/api/v1/auth/me", customerToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Get("/api/v1/admin/shops", adminToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Get($"/api/v1/admin/shops/{OwnerAShopId}", adminToken)).StatusCode);
    }

    [Fact]
    public async Task CustomerRefreshToken_IsRefusedByTheAdminApi_AndNotConsumed()
    {
        var user = (await factory.Identity.GetUserByPhoneAsync(CustomerPhone, default))!;
        var session = await factory.SeedSessionAsync(user);
        var customerRefreshToken = factory.Tokens.CreateRefreshToken();
        var hash = factory.Tokens.HashRefreshToken(customerRefreshToken);
        await factory.Identity.SaveRefreshTokenAsync(new RefreshTokenNode { SessionId = session.Id, FamilyId = session.FamilyId, TokenHash = hash, ExpiresAt = session.ExpiresAt }, default);

        var response = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = customerRefreshToken, deviceId = Device });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var node = await factory.Identity.GetRefreshTokenAsync(hash, default);
        Assert.False(node!.IsConsumed);
        Assert.False(node.IsRevoked);
    }

    [Fact]
    public async Task CustomerAccount_CannotSignIn_AndForgedAdminClaimsGrantNothing()
    {
        var request = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = CustomerPhone, deviceId = Device });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        Assert.False(factory.Otp.TryGetOtp(CustomerPhone, out _));

        // A correctly signed admin-audience token that claims ADMIN, for a user whose database role is CUSTOMER.
        var user = (await factory.Identity.GetUserByPhoneAsync(CustomerPhone, default))!;
        var session = await factory.SeedSessionAsync(user);
        var forged = AdminApiFactory.MintAccessToken(user, session, AuthPolicyOptions.AdminAudience, RoleCodes.Admin, RoleCodes.PoojaShop);

        Assert.Equal(HttpStatusCode.Forbidden, (await Get("/api/v1/admin/shops", forged)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get($"/api/v1/admin/shops/{OwnerAShopId}", forged)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get($"/api/v1/partner/shops/{OwnerAShopId}", forged)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get("/api/v1/product-categories", forged)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get("/api/v1/auth/me", forged)).StatusCode);
    }

    [Fact]
    public async Task UnknownPhone_GetsTheSameResponse_NoCode_AndNoAccount()
    {
        const string unknown = "+919400000999";

        var unknownResponse = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = unknown, deviceId = Device });
        var ownerResponse = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = OwnerBPhone, deviceId = Device });

        Assert.Equal(HttpStatusCode.Accepted, unknownResponse.StatusCode);
        Assert.Equal(ownerResponse.StatusCode, unknownResponse.StatusCode);
        Assert.Equal(PropertyNames(await ownerResponse.Content.ReadAsStringAsync()), PropertyNames(await unknownResponse.Content.ReadAsStringAsync()));
        Assert.False(factory.Otp.TryGetOtp(unknown, out _));

        var challenge = await unknownResponse.Content.ReadFromJsonAsync<Challenge>(JsonOptions);
        var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = challenge!.ChallengeId, phoneNumber = unknown, otp = "123456", deviceId = Device });
        Assert.Equal(HttpStatusCode.Unauthorized, verify.StatusCode);
        Assert.Null(await factory.Identity.GetUserByPhoneAsync(unknown, default));
    }

    [Fact]
    public async Task Admin_CanUseAdminOperations_ButNotShopOwnerOperations()
    {
        var admin = await LoginAsync(AdminPhone);

        var shops = await Get("/api/v1/admin/shops?page=1&pageSize=10", admin.AccessToken);
        Assert.Equal(HttpStatusCode.OK, shops.StatusCode);
        Assert.Equal(2, (await shops.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalCount").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await Get("/api/v1/admin/shops?pageSize=500", admin.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Get("/api/v1/admin/shops?sortBy=owner", admin.AccessToken)).StatusCode);
        var detail = await Get($"/api/v1/admin/shops/{OwnerAShopId}", admin.AccessToken);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var detailBody = await detail.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("Owner A Shop", "partner"), (detailBody.GetProperty("name").GetString(), detailBody.GetProperty("operatedBy").GetString()));
        Assert.Equal($"\"{detailBody.GetProperty("version").GetString()}\"", detail.Headers.ETag?.ToString());
        var missing = await Get($"/api/v1/admin/shops/{Guid.NewGuid()}", admin.AccessToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("shop_not_found", (await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.OK, (await Get("/api/v1/product-categories", admin.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Get("/api/v1/products?page=1&pageSize=20", admin.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Get("/api/v1/products?page=0", admin.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get($"/api/v1/partner/shops/{OwnerAShopId}", admin.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task ShopOwner_SeesOnlyTheirOwnShop_AndNoAdminOrCatalogOperations()
    {
        var owner = await LoginAsync(OwnerAPhone);

        var own = await Get($"/api/v1/partner/shops/{OwnerAShopId}", owner.AccessToken);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal("Owner A Shop", (await own.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await Get($"/api/v1/partner/shops/{OwnerBShopId}", owner.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Get($"/api/v1/partner/shops/{Guid.NewGuid()}", owner.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get("/api/v1/admin/shops", owner.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get($"/api/v1/admin/shops/{OwnerAShopId}", owner.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get($"/api/v1/admin/shops/{OwnerBShopId}", owner.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get("/api/v1/product-categories", owner.AccessToken)).StatusCode);
    }

    [Theory]
    [InlineData(AdminPhone, RoleCodes.Admin)]
    [InlineData(OwnerAPhone, RoleCodes.PoojaShop)]
    public async Task MeAndLogout_WorkForPortalRoles_AndLogoutEndsAccessImmediately(string phone, string role)
    {
        var session = await LoginAsync(phone);

        var me = await Get("/api/v1/auth/me", session.AccessToken);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var body = await me.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal([role], body.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).ToArray());

        using var logout = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout") { Content = JsonContent.Create(new { sessionId = session.SessionId, allSessions = false }) };
        logout.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(logout)).StatusCode);

        // The access token has not expired, but its session has ended: every admin route refuses it.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get("/api/v1/auth/me", session.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(role == RoleCodes.Admin ? "/api/v1/admin/shops" : $"/api/v1/partner/shops/{OwnerAShopId}", session.AccessToken)).StatusCode);
        var refresh = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = session.RefreshToken, deviceId = Device });
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    [Fact]
    public async Task DeactivatedAdmin_LosesAccessOnTheNextRequest_AndCannotRefresh()
    {
        const string phone = "+919400000050";
        var user = await factory.SeedUserAsync(phone, RoleCodes.Admin);
        var session = await LoginAsync(phone);
        Assert.Equal(HttpStatusCode.OK, (await Get("/api/v1/admin/shops", session.AccessToken)).StatusCode);

        user.IsActive = false;
        await factory.Identity.SaveUserAsync(user, default);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get("/api/v1/admin/shops", session.AccessToken)).StatusCode);
        var refresh = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = session.RefreshToken, deviceId = Device });
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    private async Task<LoginSession> LoginAsync(string phone)
    {
        var request = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = Device });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        var challenge = await request.Content.ReadFromJsonAsync<Challenge>(JsonOptions);
        Assert.True(factory.Otp.TryGetOtp(phone, out var otp));
        var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = challenge!.ChallengeId, phoneNumber = phone, otp, deviceId = Device });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        return (await verify.Content.ReadFromJsonAsync<LoginSession>(JsonOptions))!;
    }

    private Task<HttpResponseMessage> Get(string url, string accessToken)
    {
        var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client.SendAsync(message);
    }

    private static string[] PropertyNames(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
    }

    private sealed record Challenge(Guid ChallengeId);
    private sealed record LoginSession(string AccessToken, string RefreshToken, Guid SessionId);
}
