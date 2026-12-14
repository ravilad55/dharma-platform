using System.IdentityModel.Tokens.Jwt;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Unit.Tests.TestSupport;

namespace Dharma.Unit.Tests;

/// <summary>
/// The customer and admin API hosts share one Identity implementation and one database. These tests
/// cover what keeps them apart (token audience, refresh-token binding, login flow per host) and the
/// inactive-account rules both enforce.
/// </summary>
public sealed class HostSeparationTests
{
    private const string Device = "device";
    private const string CustomerPhone = "+919810000001";
    private const string AdminPhone = "+919810000002";

    private readonly RollbackIdentityDatabase database = new();
    private readonly CapturingOtpProvider provider = new();
    private readonly AuthService customerService;
    private readonly AuthService adminService;

    public HostSeparationTests()
    {
        customerService = AuthServices.Create(database, provider, AuthClient.Customer);
        adminService = AuthServices.Create(database, provider, AuthClient.Admin);
    }

    [Fact]
    public async Task EachHost_IssuesTokensForItsOwnAudience_AndItsOwnRefreshTokenFormat()
    {
        var customer = await CustomerLoginAsync(CustomerPhone);
        var admin = await AdminLoginAsync(AdminPhone);

        Assert.Equal([AuthPolicyOptions.CustomerAudience], Audiences(customer.AccessToken));
        Assert.Equal([AuthPolicyOptions.AdminAudience], Audiences(admin.AccessToken));
        Assert.DoesNotContain('.', customer.RefreshToken);
        Assert.StartsWith(AuthPolicyOptions.AdminRefreshTokenPrefix, admin.RefreshToken, StringComparison.Ordinal);

        var rotated = await adminService.RefreshAsync(new RefreshRequest(admin.RefreshToken, Device));
        Assert.StartsWith(AuthPolicyOptions.AdminRefreshTokenPrefix, rotated.RefreshToken, StringComparison.Ordinal);
        Assert.Equal([AuthPolicyOptions.AdminAudience], Audiences(rotated.AccessToken));
    }

    [Fact]
    public async Task CustomerRefreshToken_IsRefusedByAdminHost_WithoutBeingConsumed()
    {
        var customer = await CustomerLoginAsync(CustomerPhone);

        var failure = await Assert.ThrowsAsync<AuthException>(() => adminService.RefreshAsync(new RefreshRequest(customer.RefreshToken, Device)));

        Assert.Equal(("refresh_invalid", 401), (failure.Code, failure.StatusCode));
        Assert.Single(database.Audits, a => a.EventType == "RefreshRejected" && a.Reason == "CustomerTokenOnAdminApi");
        // Still valid where it belongs: not consumed, not treated as reuse.
        var refreshed = await customerService.RefreshAsync(new RefreshRequest(customer.RefreshToken, Device));
        Assert.Equal([AuthPolicyOptions.CustomerAudience], Audiences(refreshed.AccessToken));
    }

    [Fact]
    public async Task AdminRefreshToken_IsRefusedByCustomerHost_WithoutBeingConsumed()
    {
        var admin = await AdminLoginAsync(AdminPhone);

        var failure = await Assert.ThrowsAsync<AuthException>(() => customerService.RefreshAsync(new RefreshRequest(admin.RefreshToken, Device)));

        Assert.Equal(("refresh_invalid", 401), (failure.Code, failure.StatusCode));
        Assert.Single(database.Audits, a => a.EventType == "RefreshRejected" && a.Reason == "AdminTokenOnCustomerApi");
        var refreshed = await adminService.RefreshAsync(new RefreshRequest(admin.RefreshToken, Device));
        Assert.Equal([AuthPolicyOptions.AdminAudience], Audiences(refreshed.AccessToken));
    }

    [Fact]
    public async Task StrippingTheAdminPrefix_DoesNotProduceAUsableCustomerToken()
    {
        var admin = await AdminLoginAsync(AdminPhone);
        var stripped = admin.RefreshToken[AuthPolicyOptions.AdminRefreshTokenPrefix.Length..];

        var failure = await Assert.ThrowsAsync<AuthException>(() => customerService.RefreshAsync(new RefreshRequest(stripped, Device)));

        // The stored hash covers the prefix, so the stripped token matches nothing.
        Assert.Equal("refresh_invalid", failure.Code);
        Assert.NotNull(await adminService.RefreshAsync(new RefreshRequest(admin.RefreshToken, Device)));
    }

    [Fact]
    public async Task EachHost_RefusesTheOtherHostsLoginFlow()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => customerService.RequestAdminOtpAsync(new OtpRequest(AdminPhone, Device), null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => customerService.VerifyAdminOtpAsync(new VerifyOtpRequest(Guid.NewGuid(), AdminPhone, "123456", Device, null), null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => adminService.RequestOtpAsync(new OtpRequest(CustomerPhone, Device), null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => adminService.VerifyOtpAsync(new VerifyOtpRequest(Guid.NewGuid(), CustomerPhone, "123456", Device, null), null));
        Assert.Equal(0, provider.SendCount);
    }

    [Fact]
    public async Task InactiveCustomer_WithCorrectCode_GetsAccountInactive_AndNoSession()
    {
        var user = database.SeedUser(CustomerPhone, false, RoleCodes.Customer);
        var challenge = await customerService.RequestOtpAsync(new OtpRequest(CustomerPhone, Device), null);

        var failure = await Assert.ThrowsAsync<AuthException>(() =>
            customerService.VerifyOtpAsync(new VerifyOtpRequest(challenge.ChallengeId, CustomerPhone, provider.OtpFor(CustomerPhone)!, Device, null), null));

        Assert.Equal(("account_inactive", 403), (failure.Code, failure.StatusCode));
        Assert.Equal(0, database.SessionCount);
        Assert.Equal(OtpChallengeState.Verified, database.Challenge(challenge.ChallengeId).State);
        Assert.Single(database.Audits, a => a.EventType == "LoginDenied" && a.UserId == user.Id && a.Reason == "InactiveUser");
    }

    [Fact]
    public async Task InactiveCustomer_WithWrongCode_GetsOnlyTheWrongCodeError()
    {
        database.SeedUser(CustomerPhone, false, RoleCodes.Customer);
        var challenge = await customerService.RequestOtpAsync(new OtpRequest(CustomerPhone, Device), null);
        var wrong = provider.OtpFor(CustomerPhone) == "000000" ? "111111" : "000000";

        var failure = await Assert.ThrowsAsync<AuthException>(() =>
            customerService.VerifyOtpAsync(new VerifyOtpRequest(challenge.ChallengeId, CustomerPhone, wrong, Device, null), null));

        Assert.Equal("otp_invalid", failure.Code);
        Assert.Equal(1, database.Challenge(challenge.ChallengeId).AttemptCount);
    }

    [Fact]
    public async Task InactiveAdmin_GetsTheGenericAdminRefusal_NotAccountInactive()
    {
        database.SeedUser(AdminPhone, false, RoleCodes.Admin);

        var challenge = await adminService.RequestAdminOtpAsync(new OtpRequest(AdminPhone, Device), null);
        var failure = await Assert.ThrowsAsync<AuthException>(() =>
            adminService.VerifyAdminOtpAsync(new VerifyOtpRequest(challenge.ChallengeId, AdminPhone, "123456", Device, null), null));

        Assert.Equal(0, provider.SendCount);
        Assert.Equal("otp_invalid", failure.Code);
    }

    [Theory]
    [InlineData(AuthClient.Customer)]
    [InlineData(AuthClient.Admin)]
    public async Task DeactivatedAccount_CannotRefresh_AndItsSessionIsRevoked(AuthClient client)
    {
        var (service, session) = client == AuthClient.Admin
            ? (adminService, await AdminLoginAsync(AdminPhone))
            : (customerService, await CustomerLoginAsync(CustomerPhone));
        (await database.GetUserAsync(session.User.Id, default))!.IsActive = false;

        var failure = await Assert.ThrowsAsync<AuthException>(() => service.RefreshAsync(new RefreshRequest(session.RefreshToken, Device)));

        Assert.Equal(("session_revoked", 401), (failure.Code, failure.StatusCode));
        Assert.Single(database.Audits, a => a.EventType == "SessionRevoked" && a.Reason == "InactiveUser");
        await Assert.ThrowsAsync<AuthException>(() => service.GetCurrentUserAsync(session.User.Id, session.SessionId));
        var access = await service.GetAccountAccessAsync(session.User.Id, session.SessionId);
        Assert.Equal((false, false), (access!.IsActive, access.SessionActive));
    }

    [Fact]
    public async Task AccountAccess_ReflectsRoleRemovalAndLogout_Immediately()
    {
        var admin = await AdminLoginAsync(AdminPhone);
        Assert.Equal(new AccountAccess(true, true, [RoleCodes.Admin]).Roles, (await adminService.GetAccountAccessAsync(admin.User.Id, admin.SessionId))!.Roles);

        database.RevokeRole(admin.User.Id, RoleCodes.Admin);
        Assert.Empty((await adminService.GetAccountAccessAsync(admin.User.Id, admin.SessionId))!.Roles);

        await adminService.LogoutAsync(admin.User.Id, new LogoutRequest(admin.SessionId, false));
        Assert.False((await adminService.GetAccountAccessAsync(admin.User.Id, admin.SessionId))!.SessionActive);
        Assert.Null(await adminService.GetAccountAccessAsync(Guid.NewGuid(), admin.SessionId));
    }

    private async Task<AuthSession> CustomerLoginAsync(string phone)
    {
        var challenge = await customerService.RequestOtpAsync(new OtpRequest(phone, Device), null);
        return await customerService.VerifyOtpAsync(new VerifyOtpRequest(challenge.ChallengeId, phone, provider.OtpFor(phone)!, Device, null), null);
    }

    private async Task<AuthSession> AdminLoginAsync(string phone)
    {
        if (await database.GetUserByPhoneAsync(phone, default) is null) database.SeedUser(phone, true, RoleCodes.Admin);
        var challenge = await adminService.RequestAdminOtpAsync(new OtpRequest(phone, Device), null);
        return await adminService.VerifyAdminOtpAsync(new VerifyOtpRequest(challenge.ChallengeId, phone, provider.OtpFor(phone)!, Device, null), null);
    }

    private static string[] Audiences(string accessToken) => new JwtSecurityTokenHandler().ReadJwtToken(accessToken).Audiences.ToArray();
}
