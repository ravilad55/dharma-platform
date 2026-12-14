using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Identity.Infrastructure;
using Dharma.Unit.Tests.TestSupport;
using Microsoft.Extensions.Options;

namespace Dharma.Unit.Tests;

/// <summary>
/// Admin login mode and database-backed roles, against a store that rolls back failed transactions
/// like the database does.
/// </summary>
public sealed class AdminLoginTests
{
    private const string Device = "device";
    private const string AdminPhone = "+919800000001";
    private const string ShopPhone = "+919800000002";
    private const string CustomerPhone = "+919800000003";
    private const string UnknownPhone = "+919800000099";

    private readonly RollbackIdentityDatabase database = new();
    private readonly CapturingOtpProvider provider = new();
    // The two API hosts: separate services over one database, as in production.
    private readonly AuthService customerService;
    private readonly AuthService adminService;

    public AdminLoginTests()
    {
        customerService = AuthServices.Create(database, provider, AuthClient.Customer);
        adminService = AuthServices.Create(database, provider, AuthClient.Admin);
    }

    [Fact]
    public async Task AdminRequest_ForUnknownPhone_LooksAccepted_ButSendsNoCode_AndCreatesNoUser()
    {
        var result = await adminService.RequestAdminOtpAsync(new OtpRequest(UnknownPhone, Device), null);

        Assert.NotEqual(Guid.Empty, result.ChallengeId);
        Assert.Equal(0, provider.SendCount);
        Assert.Equal(0, database.UserCount);
        var audit = Assert.Single(database.Audits);
        Assert.Equal(("AdminOtpRequested", "Suppressed", "UnknownUser"), (audit.EventType, audit.Outcome, audit.Reason));
    }

    [Fact]
    public async Task AdminRequest_ResponseHasTheSameShape_ForEligibleAndIneligiblePhones()
    {
        database.SeedUser(AdminPhone, true, RoleCodes.Admin);
        database.SeedUser(CustomerPhone, true, RoleCodes.Customer);

        var eligible = await adminService.RequestAdminOtpAsync(new OtpRequest(AdminPhone, Device), null);
        var customer = await adminService.RequestAdminOtpAsync(new OtpRequest(CustomerPhone, Device), null);
        var unknown = await adminService.RequestAdminOtpAsync(new OtpRequest(UnknownPhone, Device), null);

        foreach (var other in new[] { customer, unknown })
        {
            Assert.Equal(eligible.ExpiresAtUtc, other.ExpiresAtUtc);
            Assert.Equal(eligible.ResendAvailableAtUtc, other.ResendAvailableAtUtc);
            Assert.Equal(eligible.MaskedPhone.Length, other.MaskedPhone.Length);
        }
        Assert.Equal(1, provider.SendCount);
        Assert.NotNull(provider.OtpFor(AdminPhone));
    }

    [Theory]
    [InlineData(RoleCodes.Customer, true, "NoPortalRole")]
    [InlineData(RoleCodes.Admin, false, "InactiveUser")]
    public async Task AdminRequest_ForIneligibleAccount_SendsNoCode(string role, bool active, string reason)
    {
        database.SeedUser(CustomerPhone, active, role);

        await adminService.RequestAdminOtpAsync(new OtpRequest(CustomerPhone, Device), null);

        Assert.Equal(0, provider.SendCount);
        Assert.Single(database.Audits, a => a.Outcome == "Suppressed" && a.Reason == reason);
    }

    [Fact]
    public async Task AdminVerify_OfUnknownPhone_FailsLikeAWrongCode_AndLocksAfterMaxAttempts()
    {
        var challenge = await adminService.RequestAdminOtpAsync(new OtpRequest(UnknownPhone, Device), null);

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            var failure = await VerifyAdminFailsAsync(challenge.ChallengeId, UnknownPhone, "123456");
            Assert.Equal(("otp_invalid", 401), (failure.Code, failure.StatusCode));
            Assert.Equal(attempt, database.Challenge(challenge.ChallengeId).AttemptCount);
        }

        var fifth = await VerifyAdminFailsAsync(challenge.ChallengeId, UnknownPhone, "123456");
        Assert.Equal(("otp_attempts_exceeded", 429), (fifth.Code, fifth.StatusCode));
        Assert.Equal(OtpChallengeState.Locked, database.Challenge(challenge.ChallengeId).State);
        Assert.Single(database.Audits, a => a.Outcome == "Locked");
        Assert.Equal(0, database.UserCount);
        Assert.Equal(0, database.SessionCount);
    }

    [Fact]
    public async Task AdminVerify_WithCorrectCodeForUnknownPhone_NeverRegistersAUser()
    {
        // A code obtained through the customer login is real, but the admin login must still refuse it.
        var challenge = await customerService.RequestOtpAsync(new OtpRequest(UnknownPhone, Device), null);

        var failure = await VerifyAdminFailsAsync(challenge.ChallengeId, UnknownPhone, provider.OtpFor(UnknownPhone)!);

        Assert.Equal(("otp_invalid", 401), (failure.Code, failure.StatusCode));
        Assert.Equal(0, database.UserCount);
        Assert.Equal(0, database.ProfileCount);
        Assert.Equal(0, database.SessionCount);
        Assert.Equal(OtpChallengeState.Verified, database.Challenge(challenge.ChallengeId).State);
        Assert.Single(database.Audits, a => a.EventType == "AdminLoginDenied" && a.Reason == "UnknownUser");
    }

    [Fact]
    public async Task AdminVerify_ForCustomer_IsDenied_AndCustomerKeepsOnlyCustomerRole()
    {
        var customer = database.SeedUser(CustomerPhone, true, RoleCodes.Customer);
        var challenge = await customerService.RequestOtpAsync(new OtpRequest(CustomerPhone, Device), null);

        var failure = await VerifyAdminFailsAsync(challenge.ChallengeId, CustomerPhone, provider.OtpFor(CustomerPhone)!);

        Assert.Equal("otp_invalid", failure.Code);
        Assert.Equal(0, database.SessionCount);
        Assert.Equal([RoleCodes.Customer], database.RoleCodesOf(customer.Id));
        Assert.Single(database.Audits, a => a.EventType == "AdminLoginDenied" && a.Reason == "NoPortalRole" && a.UserId == customer.Id);
    }

    [Fact]
    public async Task AdminVerify_DeniesAdminWhoseRoleWasRemovedAfterTheCodeWasSent()
    {
        var admin = database.SeedUser(AdminPhone, true, RoleCodes.Admin);
        var challenge = await adminService.RequestAdminOtpAsync(new OtpRequest(AdminPhone, Device), null);
        database.RevokeRole(admin.Id, RoleCodes.Admin);

        var failure = await VerifyAdminFailsAsync(challenge.ChallengeId, AdminPhone, provider.OtpFor(AdminPhone)!);

        Assert.Equal("otp_invalid", failure.Code);
        Assert.Equal(0, database.SessionCount);
    }

    [Theory]
    [InlineData(AdminPhone, RoleCodes.Admin)]
    [InlineData(ShopPhone, RoleCodes.PoojaShop)]
    public async Task AdminLogin_ForPortalAccount_IssuesTokenWithItsDatabaseRoles(string phone, string role)
    {
        var user = database.SeedUser(phone, true, role);
        var challenge = await adminService.RequestAdminOtpAsync(new OtpRequest(phone, Device), null);

        var session = await adminService.VerifyAdminOtpAsync(new VerifyOtpRequest(challenge.ChallengeId, phone, provider.OtpFor(phone)!, Device, null), null);

        Assert.Equal(user.Id, session.User.Id);
        Assert.Equal([role], session.User.Roles);
        Assert.Equal(role, session.User.Scope);
        Assert.Equal([role], RoleClaims(session.AccessToken));
        Assert.Equal(1, database.UserCount);
        Assert.Single(database.Audits, a => a.EventType == "AdminAuthenticated" && a.UserId == user.Id);
    }

    [Fact]
    public async Task CustomerLogin_IsUnchanged_RegistersNewPhoneAsCustomerOnly()
    {
        var challenge = await customerService.RequestOtpAsync(new OtpRequest(UnknownPhone, Device), null);

        var session = await customerService.VerifyOtpAsync(new VerifyOtpRequest(challenge.ChallengeId, UnknownPhone, provider.OtpFor(UnknownPhone)!, Device, "New"), null);

        Assert.Equal(1, provider.SendCount);
        Assert.Single(database.Audits, a => a.EventType == "OtpRequested" && a.Outcome == "Accepted");
        Assert.Single(database.Audits, a => a.EventType == "UserRegistered");
        Assert.Equal(1, database.ProfileCount);
        Assert.Equal([RoleCodes.Customer], session.User.Roles);
        Assert.Equal(RoleCodes.Customer, session.User.Scope);
        Assert.Equal([RoleCodes.Customer], RoleClaims(session.AccessToken));
    }

    [Fact]
    public async Task RoleClaimsAndCurrentUser_MatchDatabaseRoles_ForMultiRoleUser()
    {
        var user = database.SeedUser(AdminPhone, true, RoleCodes.PoojaShop, RoleCodes.Admin);
        var challenge = await adminService.RequestAdminOtpAsync(new OtpRequest(AdminPhone, Device), null);
        var session = await adminService.VerifyAdminOtpAsync(new VerifyOtpRequest(challenge.ChallengeId, AdminPhone, provider.OtpFor(AdminPhone)!, Device, null), null);

        var me = await adminService.GetCurrentUserAsync(user.Id, session.SessionId);

        string[] expected = [RoleCodes.Admin, RoleCodes.PoojaShop];
        Assert.Equal(expected, RoleClaims(session.AccessToken));
        Assert.Equal(expected, me.Roles);
        Assert.Equal(RoleCodes.Admin, me.Scope);
        Assert.Equal(database.RoleCodesOf(user.Id), me.Roles);
    }

    [Fact]
    public async Task CustomerRefresh_ReloadsRolesFromTheDatabase_AndKeepsRotation()
    {
        var challenge = await customerService.RequestOtpAsync(new OtpRequest(CustomerPhone, Device), null);
        var session = await customerService.VerifyOtpAsync(new VerifyOtpRequest(challenge.ChallengeId, CustomerPhone, provider.OtpFor(CustomerPhone)!, Device, null), null);
        database.GrantRole(session.User.Id, RoleCodes.PoojaShop);

        var refreshed = await customerService.RefreshAsync(new RefreshRequest(session.RefreshToken, Device));

        Assert.Equal([RoleCodes.Customer, RoleCodes.PoojaShop], refreshed.User.Roles);
        Assert.Equal([RoleCodes.Customer, RoleCodes.PoojaShop], RoleClaims(refreshed.AccessToken));
        Assert.NotEqual(session.RefreshToken, refreshed.RefreshToken);
        var reuse = await Assert.ThrowsAsync<AuthException>(() => customerService.RefreshAsync(new RefreshRequest(session.RefreshToken, Device)));
        Assert.Equal("refresh_reuse_detected", reuse.Code);
    }

    [Fact]
    public async Task AdminRefresh_AfterPortalRoleRemoval_RevokesTheSession()
    {
        var user = database.SeedUser(ShopPhone, true, RoleCodes.PoojaShop);
        var challenge = await adminService.RequestAdminOtpAsync(new OtpRequest(ShopPhone, Device), null);
        var session = await adminService.VerifyAdminOtpAsync(new VerifyOtpRequest(challenge.ChallengeId, ShopPhone, provider.OtpFor(ShopPhone)!, Device, null), null);

        database.RevokeRole(user.Id, RoleCodes.PoojaShop);
        var failure = await Assert.ThrowsAsync<AuthException>(() => adminService.RefreshAsync(new RefreshRequest(session.RefreshToken, Device)));

        Assert.Equal(("session_revoked", 401), (failure.Code, failure.StatusCode));
        Assert.False((await database.GetSessionAsync(session.SessionId, default))!.IsActive(new FakeTimeProvider().GetUtcNow()));
        Assert.Single(database.Audits, a => a.EventType == "SessionRevoked" && a.Reason == "NoPortalRole");
        var access = await adminService.GetAccountAccessAsync(user.Id, session.SessionId);
        Assert.False(access!.SessionActive);
        Assert.Empty(access.Roles);
    }

    private Task<AuthException> VerifyAdminFailsAsync(Guid challengeId, string phone, string otp) =>
        Assert.ThrowsAsync<AuthException>(() => adminService.VerifyAdminOtpAsync(new VerifyOtpRequest(challengeId, phone, otp, Device, null), null));

    private static string[] RoleClaims(string accessToken)
    {
        var handler = new JwtSecurityTokenHandler();
        var token = handler.ReadJwtToken(accessToken);
        return token.Claims.Where(c => c.Type is "role" or ClaimTypes.Role).Select(c => c.Value).Order(StringComparer.Ordinal).ToArray();
    }
}
