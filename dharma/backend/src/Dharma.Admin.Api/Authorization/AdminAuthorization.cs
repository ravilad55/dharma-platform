using Dharma.Api.Hosting;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace Dharma.Admin.Api.Authorization;

/// <summary>
/// Admin API policies. Token role claims are not trusted here: every request re-reads the account's
/// active flag, the session state and the current roles from the database (once per request), so a
/// deactivation, logout or role removal takes effect on the next request.
/// </summary>
public static class AdminAuthorization
{
    /// <summary>Central administration. Requires ADMIN in <c>user_roles</c> now.</summary>
    public const string AdminOnly = "AdminOnly";

    /// <summary>Shop-owner operations. Requires POOJA_SHOP now, plus the per-shop ownership check in the application service.</summary>
    public const string PoojaShopOnly = "PoojaShopOnly";

    /// <summary>Any portal user (ADMIN or POOJA_SHOP now). The default for <c>[Authorize]</c> and for endpoints with no attribute.</summary>
    public const string PortalUser = "PortalUser";

    /// <summary>Only an active session; used by logout so a user who lost their role can still end it.</summary>
    public const string ActiveSession = "ActiveSession";

    /// <summary>Failure reason for an inactive account or ended session; answered with 401 instead of 403.</summary>
    public const string SessionFailure = "inactive_account_or_session";

    public static IServiceCollection AddAdminAuthorization(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<CurrentAccountAccess>();
        services.AddScoped<IAuthorizationHandler, CurrentAccessHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, SessionFailureResultHandler>();
        return services.AddAuthorization(options =>
        {
            var portalUser = Build(new CurrentAccessRequirement(RoleCodes.Portal, RequireActiveAccount: true));
            options.AddPolicy(AdminOnly, Build(new CurrentAccessRequirement(new HashSet<string> { RoleCodes.Admin }, RequireActiveAccount: true)));
            options.AddPolicy(PoojaShopOnly, Build(new CurrentAccessRequirement(new HashSet<string> { RoleCodes.PoojaShop }, RequireActiveAccount: true)));
            options.AddPolicy(PortalUser, portalUser);
            options.AddPolicy(ActiveSession, Build(new CurrentAccessRequirement(null, RequireActiveAccount: false)));
            options.DefaultPolicy = portalUser;
            options.FallbackPolicy = portalUser;
        });
    }

    private static AuthorizationPolicy Build(CurrentAccessRequirement requirement) =>
        new AuthorizationPolicyBuilder().RequireAuthenticatedUser().AddRequirements(requirement).Build();
}

/// <param name="AnyOfRoles">The account must hold one of these roles now; null means no role check.</param>
/// <param name="RequireActiveAccount">Whether <c>users.IsActive</c> must be true.</param>
public sealed record CurrentAccessRequirement(IReadOnlySet<string>? AnyOfRoles, bool RequireActiveAccount) : IAuthorizationRequirement;

/// <summary>Reads the caller's account access once per request.</summary>
public sealed class CurrentAccountAccess(IAuthService authService)
{
    private Task<AccountAccess?>? access;

    public Task<AccountAccess?> GetAsync(System.Security.Claims.ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        var sessionId = user.GetSessionId();
        return access ??= userId == Guid.Empty || sessionId == Guid.Empty
            ? Task.FromResult<AccountAccess?>(null)
            : authService.GetAccountAccessAsync(userId, sessionId, cancellationToken);
    }
}

public sealed class CurrentAccessHandler(CurrentAccountAccess currentAccess, IHttpContextAccessor httpContextAccessor)
    : AuthorizationHandler<CurrentAccessRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, CurrentAccessRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true) return;

        var cancellationToken = httpContextAccessor.HttpContext?.RequestAborted ?? CancellationToken.None;
        var access = await currentAccess.GetAsync(context.User, cancellationToken);
        if (access is null || !access.SessionActive || (requirement.RequireActiveAccount && !access.IsActive))
        {
            context.Fail(new AuthorizationFailureReason(this, AdminAuthorization.SessionFailure));
            return;
        }

        if (requirement.AnyOfRoles is not null && !access.Roles.Any(requirement.AnyOfRoles.Contains))
        {
            context.Fail(new AuthorizationFailureReason(this, "missing_role"));
            return;
        }

        context.Succeed(requirement);
    }
}

/// <summary>
/// An ended session or deactivated account answers 401 (sign in again); a missing role answers 403.
/// </summary>
public sealed class SessionFailureResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler defaultHandler = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden
            && authorizeResult.AuthorizationFailure?.FailureReasons.Any(reason => reason.Message == AdminAuthorization.SessionFailure) == true)
        {
            return defaultHandler.HandleAsync(next, context, policy, PolicyAuthorizationResult.Challenge());
        }

        return defaultHandler.HandleAsync(next, context, policy, authorizeResult);
    }
}
