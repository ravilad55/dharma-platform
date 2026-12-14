using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Identity.Infrastructure;
using Dharma.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Dharma.Integration.Tests;

/// <summary>
/// Customer API with no database or Redis, a known signing key (to mint tokens for the other
/// audience) and a captured OTP provider.
/// </summary>
public sealed class CustomerApiFactory : WebApplicationFactory<Program>
{
    public const string SigningKey = "customer-api-tests-signing-key-0123456789";

    public CapturingOtpProvider Otp { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Test");
        builder.UseSetting("ConnectionStrings:Default", string.Empty);
        builder.UseSetting("Redis:ConnectionString", string.Empty);
        builder.UseSetting("Authentication:SigningKey", SigningKey);
        builder.ConfigureTestServices(services =>
        {
            if (services.Any(descriptor => descriptor.ServiceType == typeof(DharmaDbContext)))
                throw new InvalidOperationException("The isolated test host must not register a database.");
            services.AddSingleton<IOtpProvider>(Otp);
        });
    }

    public IIdentityStore Identity => Services.GetRequiredService<IIdentityStore>();
    public ITokenService Tokens => Services.GetRequiredService<ITokenService>();

    /// <summary>An access token signed with this host's key but issued for <paramref name="audience"/>.</summary>
    public static string MintAccessToken(User user, Session session, string audience, params string[] roles) =>
        Mint(user, session, audience, AuthPolicyOptions.CustomerIssuer, SigningKey, roles);

    /// <summary>An access token with the issuer and signing key chosen by the test.</summary>
    public static string Mint(User user, Session session, string audience, string issuer, string signingKey, params string[] roles) =>
        new JwtTokenService(Options.Create(new AuthPolicyOptions { SigningKey = signingKey, Audience = audience, Issuer = issuer }))
            .CreateAccessToken(user, session, roles).Token;
}

public sealed class CustomerApiSeparationTests(CustomerApiFactory factory) : IClassFixture<CustomerApiFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const string Device = "customer-separation-device";
    private readonly HttpClient client = factory.CreateClient();

    [Theory]
    [InlineData("POST", "/api/v1/auth/admin/request-otp")]
    [InlineData("POST", "/api/v1/auth/admin/verify-otp")]
    [InlineData("GET", "/api/v1/admin/shops")]
    [InlineData("GET", "/api/v1/partner/shops/0f2eff0a-93e9-42a9-ae8b-2e702e4c57bb")]
    public async Task AdminRoutes_DoNotExistOnTheCustomerApi(string method, string path)
    {
        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = JsonContent.Create(new { }) });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AdminAudienceToken_IsRejected_EvenForAValidSessionWithAdminAndCustomerRoles()
    {
        var (user, session) = await SeedSessionAsync("+919500000001", RoleCodes.Customer, RoleCodes.Admin);
        var adminToken = CustomerApiFactory.MintAccessToken(user, session, AuthPolicyOptions.AdminAudience, RoleCodes.Customer, RoleCodes.Admin);
        var customerToken = CustomerApiFactory.MintAccessToken(user, session, AuthPolicyOptions.CustomerAudience, RoleCodes.Customer, RoleCodes.Admin);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get("/api/v1/auth/me", adminToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get("/api/v1/cart", adminToken)).StatusCode);
        // The same token for the customer audience is accepted, so only the audience made the difference.
        Assert.Equal(HttpStatusCode.OK, (await Get("/api/v1/auth/me", customerToken)).StatusCode);
    }

    [Fact]
    public async Task TokenSignedWithAnotherKey_IsRejected_EvenWithCustomerAudienceAndIssuer()
    {
        var (user, session) = await SeedSessionAsync("+919500000011", RoleCodes.Customer);
        const string adminHostKey = "a-different-hosts-signing-key-0123456789";
        var foreign = CustomerApiFactory.Mint(user, session, AuthPolicyOptions.CustomerAudience, AuthPolicyOptions.CustomerIssuer, adminHostKey, RoleCodes.Customer);
        var adminIssuer = CustomerApiFactory.Mint(user, session, AuthPolicyOptions.CustomerAudience, AuthPolicyOptions.AdminIssuer, CustomerApiFactory.SigningKey, RoleCodes.Customer);
        var own = CustomerApiFactory.MintAccessToken(user, session, AuthPolicyOptions.CustomerAudience, RoleCodes.Customer);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get("/api/v1/auth/me", foreign)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get("/api/v1/auth/me", adminIssuer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Get("/api/v1/auth/me", own)).StatusCode);
    }

    [Fact]
    public async Task AdminRefreshToken_IsRefused_AndNotConsumed()
    {
        var (_, session) = await SeedSessionAsync("+919500000002", RoleCodes.Admin);
        var adminRefreshToken = AuthPolicyOptions.AdminRefreshTokenPrefix + factory.Tokens.CreateRefreshToken();
        var hash = factory.Tokens.HashRefreshToken(adminRefreshToken);
        await factory.Identity.SaveRefreshTokenAsync(new RefreshTokenNode { SessionId = session.Id, FamilyId = session.FamilyId, TokenHash = hash, ExpiresAt = session.ExpiresAt }, default);

        var response = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = adminRefreshToken, deviceId = Device });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var node = await factory.Identity.GetRefreshTokenAsync(hash, default);
        Assert.False(node!.IsConsumed);
        Assert.False(node.IsRevoked);
    }

    [Fact]
    public async Task CustomerLogin_ContractIsBackwardCompatible()
    {
        const string phone = "+919500000100";

        var request = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = Device });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        Assert.Equal(["challengeId", "expiresAtUtc", "maskedPhone", "resendAvailableAtUtc"], PropertyNames(await request.Content.ReadAsStringAsync()));

        var challenge = await request.Content.ReadFromJsonAsync<Challenge>(JsonOptions);
        Assert.True(factory.Otp.TryGetOtp(phone, out var otp));
        var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = challenge!.ChallengeId, phoneNumber = phone, otp, deviceId = Device });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);

        using var body = JsonDocument.Parse(await verify.Content.ReadAsStringAsync());
        Assert.Equal(["accessToken", "accessTokenExpiresAtUtc", "refreshToken", "refreshTokenExpiresAtUtc", "sessionId", "tokenType", "user"], PropertyNames(body.RootElement));
        // `roles` is the only addition; every earlier field is still present.
        Assert.Equal(["displayName", "id", "roles", "scope", "sessionId"], PropertyNames(body.RootElement.GetProperty("user")));
        Assert.Equal("CUSTOMER", body.RootElement.GetProperty("user").GetProperty("scope").GetString());
        Assert.Equal("Bearer", body.RootElement.GetProperty("tokenType").GetString());
        Assert.DoesNotContain('.', body.RootElement.GetProperty("refreshToken").GetString()!);

        var accessToken = body.RootElement.GetProperty("accessToken").GetString()!;
        var refreshToken = body.RootElement.GetProperty("refreshToken").GetString()!;
        var me = await Get("/api/v1/auth/me", accessToken);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(["displayName", "id", "roles", "scope", "sessionId"], PropertyNames(await me.Content.ReadAsStringAsync()));

        var refresh = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken, deviceId = Device });
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
    }

    [Fact]
    public async Task InactiveCustomer_CannotSignIn_UseMe_OrRefresh()
    {
        const string phone = "+919500000200";
        var session = await LoginAsync(phone);
        var user = await factory.Identity.GetUserByPhoneAsync(phone, default);
        user!.IsActive = false;
        await factory.Identity.SaveUserAsync(user, default);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get("/api/v1/auth/me", session.AccessToken)).StatusCode);
        var refresh = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = session.RefreshToken, deviceId = Device });
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);

        var request = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = Device });
        var challenge = await request.Content.ReadFromJsonAsync<Challenge>(JsonOptions);
        Assert.True(factory.Otp.TryGetOtp(phone, out var otp));
        var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = challenge!.ChallengeId, phoneNumber = phone, otp, deviceId = Device });
        Assert.Equal(HttpStatusCode.Forbidden, verify.StatusCode);
        Assert.Contains("account_inactive", await verify.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task MeAndLogout_StillWorkForCustomers()
    {
        var session = await LoginAsync("+919500000300");

        Assert.Equal(HttpStatusCode.OK, (await Get("/api/v1/auth/me", session.AccessToken)).StatusCode);
        using var logout = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout") { Content = JsonContent.Create(new { sessionId = session.SessionId, allSessions = false }) };
        logout.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(logout)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get("/api/v1/auth/me", session.AccessToken)).StatusCode);
    }

    private async Task<(User User, Session Session)> SeedSessionAsync(string phone, params string[] roleCodes)
    {
        var user = new User { Phone = new PhoneNumber(phone) };
        await factory.Identity.SaveUserAsync(user, default);
        foreach (var role in roleCodes.Select(code => code == RoleCodes.Admin ? Role.Admin : code == RoleCodes.PoojaShop ? Role.PoojaShop : Role.Customer))
        {
            await factory.Identity.SaveRoleAsync(role, default);
            await factory.Identity.SaveUserRoleAsync(new UserRole { UserId = user.Id, RoleId = role.Id }, default);
        }
        var session = new Session { UserId = user.Id, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) };
        await factory.Identity.SaveSessionAsync(session, default);
        return (user, session);
    }

    private async Task<LoginSession> LoginAsync(string phone)
    {
        var request = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = Device });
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
        return PropertyNames(document.RootElement);
    }

    private static string[] PropertyNames(JsonElement element) =>
        element.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    private sealed record Challenge(Guid ChallengeId);
    private sealed record LoginSession(string AccessToken, string RefreshToken, Guid SessionId);
}
