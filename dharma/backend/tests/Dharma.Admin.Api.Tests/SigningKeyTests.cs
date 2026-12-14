using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using Dharma.Api.Hosting.Configuration;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The admin API has its own signing key and issuer as well as its own audience, and supports key
/// rotation through a key id plus validation-only previous keys.
/// </summary>
public sealed class SigningKeyTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    private const string CustomerHostKey = "customer-api-tests-signing-key-0123456789";
    private const string ActiveKeyId = "admin-2026-12";
    private const string PreviousKeyId = "admin-2026-11";
    private const string PreviousKey = "previous-admin-signing-key-0123456789abcdef";

    [Fact]
    public async Task TokenSignedWithTheCustomerHostKey_IsRejected_EvenWithAdminAudienceIssuerAndRole()
    {
        var (user, session) = await SeedAdminAsync(factory.Services, "+919600000001");
        var foreign = AdminApiFactory.Mint(user, session, AuthPolicyOptions.AdminAudience, AuthPolicyOptions.AdminIssuer, CustomerHostKey, null, RoleCodes.Admin);
        var own = AdminApiFactory.Mint(user, session, AuthPolicyOptions.AdminAudience, AuthPolicyOptions.AdminIssuer, AdminApiFactory.SigningKey, null, RoleCodes.Admin);

        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(factory, foreign));
        Assert.Equal(HttpStatusCode.OK, await MeAsync(factory, own));
    }

    [Fact]
    public async Task TokenWithTheCustomerIssuer_IsRejected_EvenWhenSignedWithTheAdminKey()
    {
        var (user, session) = await SeedAdminAsync(factory.Services, "+919600000002");
        var customerIssuer = AdminApiFactory.Mint(user, session, AuthPolicyOptions.AdminAudience, AuthPolicyOptions.CustomerIssuer, AdminApiFactory.SigningKey, null, RoleCodes.Admin);

        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(factory, customerIssuer));
    }

    [Fact]
    public async Task Rotation_AcceptsPreviousKeyTokens_SignsWithTheActiveKeyId_AndRejectsUnknownKeys()
    {
        using var rotating = WithKeys(withPreviousKey: true);
        var (user, session) = await SeedAdminAsync(rotating.Services, "+919600000003");

        // New tokens carry the active key id and the admin issuer.
        var issued = rotating.Services.GetRequiredService<ITokenService>().CreateAccessToken(user, session, [RoleCodes.Admin]).Token;
        var parsed = new JwtSecurityTokenHandler().ReadJwtToken(issued);
        Assert.Equal((ActiveKeyId, AuthPolicyOptions.AdminIssuer), (parsed.Header.Kid, parsed.Issuer));
        Assert.Equal(HttpStatusCode.OK, await MeAsync(rotating, issued));

        // Tokens signed before the rotation stay valid during the overlap, with or without a kid.
        var previousWithKid = AdminApiFactory.Mint(user, session, AuthPolicyOptions.AdminAudience, AuthPolicyOptions.AdminIssuer, PreviousKey, PreviousKeyId, RoleCodes.Admin);
        var previousWithoutKid = AdminApiFactory.Mint(user, session, AuthPolicyOptions.AdminAudience, AuthPolicyOptions.AdminIssuer, PreviousKey, null, RoleCodes.Admin);
        Assert.Equal(HttpStatusCode.OK, await MeAsync(rotating, previousWithKid));
        Assert.Equal(HttpStatusCode.OK, await MeAsync(rotating, previousWithoutKid));

        // A key the host does not hold is refused, whatever kid it claims.
        var forged = AdminApiFactory.Mint(user, session, AuthPolicyOptions.AdminAudience, AuthPolicyOptions.AdminIssuer, CustomerHostKey, PreviousKeyId, RoleCodes.Admin);
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(rotating, forged));

        // After the overlap the previous key is removed, and its tokens stop working.
        using var rotated = WithKeys(withPreviousKey: false);
        var (user2, session2) = await SeedAdminAsync(rotated.Services, "+919600000004");
        var stale = AdminApiFactory.Mint(user2, session2, AuthPolicyOptions.AdminAudience, AuthPolicyOptions.AdminIssuer, PreviousKey, PreviousKeyId, RoleCodes.Admin);
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(rotated, stale));
    }

    [Theory]
    [InlineData("Authentication:Issuer", "dharma-api", "customer token issuer")]
    [InlineData("Authentication:Audience", "dharma-customer", "customer token audience")]
    [InlineData("Authentication:SigningKey", "too-short-key", "at least 32 bytes")]
    [InlineData("Authentication:PreviousSigningKeys:0:Key", "too-short-previous", "at least 32 bytes")]
    [InlineData("Authentication:PreviousSigningKeys:0:Key", AdminApiFactory.SigningKey, "must differ from the active signing key")]
    [InlineData("Authentication:PreviousSigningKeys:0:KeyId", ActiveKeyId, "duplicates another signing key id")]
    public void UnsafeKeySettings_StopTheHostFromStarting(string setting, string value, string expected)
    {
        using var misconfigured = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Authentication:SigningKeyId", ActiveKeyId);
            builder.UseSetting("Authentication:PreviousSigningKeys:0:KeyId", PreviousKeyId);
            builder.UseSetting("Authentication:PreviousSigningKeys:0:Key", PreviousKey);
            builder.UseSetting(setting, value);
        });

        var error = Assert.ThrowsAny<Exception>(() => misconfigured.CreateClient());

        Assert.Contains(expected, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Production_RequiresAKeyId_ForRotation()
    {
        var policy = new AuthPolicyOptions
        {
            SigningKey = AdminApiFactory.SigningKey,
            Audience = AuthPolicyOptions.AdminAudience,
            Issuer = AuthPolicyOptions.AdminIssuer
        };

        var error = Assert.Throws<InvalidOperationException>(() => JwtSigningKeys.Validate(policy, AuthClient.Admin, isProduction: true));
        Assert.Contains("SigningKeyId", error.Message, StringComparison.Ordinal);
        JwtSigningKeys.Validate(policy, AuthClient.Admin, isProduction: false);
        JwtSigningKeys.Validate(policy with { SigningKeyId = ActiveKeyId }, AuthClient.Admin, isProduction: true);
    }

    [Fact]
    public void Fingerprint_IsShortStableAndDoesNotContainTheKey()
    {
        var fingerprint = JwtSigningKeys.Fingerprint(AdminApiFactory.SigningKey);

        Assert.Equal(12, fingerprint.Length);
        Assert.Equal(fingerprint, JwtSigningKeys.Fingerprint(AdminApiFactory.SigningKey));
        Assert.NotEqual(fingerprint, JwtSigningKeys.Fingerprint(CustomerHostKey));
        Assert.DoesNotContain(fingerprint, AdminApiFactory.SigningKey, StringComparison.OrdinalIgnoreCase);
    }

    private WebApplicationFactory<Program> WithKeys(bool withPreviousKey) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Authentication:SigningKeyId", ActiveKeyId);
            if (!withPreviousKey) return;
            builder.UseSetting("Authentication:PreviousSigningKeys:0:KeyId", PreviousKeyId);
            builder.UseSetting("Authentication:PreviousSigningKeys:0:Key", PreviousKey);
        });

    private static async Task<(User User, Session Session)> SeedAdminAsync(IServiceProvider services, string phone)
    {
        var identity = services.GetRequiredService<IIdentityStore>();
        var user = new User { Phone = new PhoneNumber(phone), DisplayName = "Rotation" };
        await identity.SaveUserAsync(user, default);
        await identity.SaveRoleAsync(Role.Admin, default);
        await identity.SaveUserRoleAsync(new UserRole { UserId = user.Id, RoleId = Role.Admin.Id }, default);
        var session = new Session { UserId = user.Id, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) };
        await identity.SaveSessionAsync(session, default);
        return (user, session);
    }

    private static async Task<HttpStatusCode> MeAsync(WebApplicationFactory<Program> host, string token)
    {
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }
}
