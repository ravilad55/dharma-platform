using System.Security.Claims;
using Dharma.Admin.Api.Authorization;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The admin authorization handler decides from the database state returned by
/// <see cref="IAuthService.GetAccountAccessAsync"/>, never from the token's role claims.
/// </summary>
public sealed class CurrentAccessHandlerTests
{
    private static readonly IReadOnlySet<string> AdminRole = new HashSet<string> { RoleCodes.Admin };

    [Fact]
    public async Task Succeeds_WhenTheDatabaseStillGrantsTheRole()
    {
        var result = await EvaluateAsync(new AccountAccess(true, true, [RoleCodes.Admin]), new CurrentAccessRequirement(AdminRole, true));

        Assert.True(result.HasSucceeded);
    }

    [Fact]
    public async Task Fails_WhenTheRoleWasRemoved_EvenThoughTheTokenClaimsIt()
    {
        var result = await EvaluateAsync(new AccountAccess(true, true, [RoleCodes.Customer]), new CurrentAccessRequirement(AdminRole, true), RoleCodes.Admin);

        Assert.False(result.HasSucceeded);
        Assert.Contains(result.FailureReasons, reason => reason.Message == "missing_role");
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Fails_AsASessionFailure_ForInactiveAccountOrEndedSession(bool isActive, bool sessionActive)
    {
        var result = await EvaluateAsync(new AccountAccess(isActive, sessionActive, [RoleCodes.Admin]), new CurrentAccessRequirement(AdminRole, true));

        Assert.False(result.HasSucceeded);
        Assert.Contains(result.FailureReasons, reason => reason.Message == AdminAuthorization.SessionFailure);
    }

    [Fact]
    public async Task Fails_ForUnknownUser()
    {
        var result = await EvaluateAsync(null, new CurrentAccessRequirement(AdminRole, true));

        Assert.False(result.HasSucceeded);
    }

    [Fact]
    public async Task LogoutPolicy_NeedsOnlyAnActiveSession()
    {
        var result = await EvaluateAsync(new AccountAccess(false, true, []), new CurrentAccessRequirement(null, false));

        Assert.True(result.HasSucceeded);
    }

    private static async Task<AuthorizationHandlerContext> EvaluateAsync(AccountAccess? access, CurrentAccessRequirement requirement, params string[] claimedRoles)
    {
        var claims = new List<Claim> { new("sub", Guid.NewGuid().ToString()), new("sid", Guid.NewGuid().ToString()) };
        claims.AddRange(claimedRoles.Select(role => new Claim(ClaimTypes.Role, role)));
        var user = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
        var context = new AuthorizationHandlerContext([requirement], user, null);
        var handler = new CurrentAccessHandler(new CurrentAccountAccess(new FixedAccessAuthService(access)), new HttpContextAccessor());
        await handler.HandleAsync(context);
        return context;
    }

    private sealed class FixedAccessAuthService(AccountAccess? access) : IAuthService
    {
        public Task<AccountAccess?> GetAccountAccessAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken = default) => Task.FromResult(access);
        public Task<OtpRequestResult> RequestOtpAsync(OtpRequest request, string? ipAddress, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthSession> VerifyOtpAsync(VerifyOtpRequest request, string? ipAddress, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthSession> RefreshAsync(RefreshRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task LogoutAsync(Guid userId, LogoutRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CurrentUser> GetCurrentUserAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OtpRequestResult> RequestAdminOtpAsync(OtpRequest request, string? ipAddress, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthSession> VerifyAdminOtpAsync(VerifyOtpRequest request, string? ipAddress, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
