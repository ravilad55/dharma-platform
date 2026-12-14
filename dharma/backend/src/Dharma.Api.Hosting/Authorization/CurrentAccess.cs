using System.Security.Claims;
using Dharma.Identity.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace Dharma.Api.Hosting.Authorization;

/// <summary>
/// Per-request account and session validation shared by both API hosts. Every request through a
/// policy that contains <see cref="CurrentAccessRequirement"/> re-reads the account and its session
/// from the database, once per request. A deactivation, logout, session revocation (including after
/// refresh-token reuse detection) or session expiry therefore takes effect on the next request, while
/// the access token itself is still valid.
/// </summary>
/// <remarks>
/// Moved unchanged from Dharma.Admin.Api so the customer API reuses the same mechanism. The only
/// addition is <see cref="CurrentAccessOptions.LoadRoles"/>: a host whose requirements never check
/// roles can skip that query.
/// </remarks>
public static class CurrentAccess
{
    /// <summary>Failure reason for an inactive or missing account or an ended session; answered with 401 instead of 403.</summary>
    public const string SessionFailure = "inactive_account_or_session";

    /// <summary>
    /// Registers the per-request validation. A database error while validating propagates to the
    /// exception handler (generic 500 ProblemDetails, no internal detail), so the request is never
    /// served: the check fails closed.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="loadRoles">Whether requirements on this host check current roles (admin API) or not (customer API).</param>
    public static IServiceCollection AddCurrentAccessValidation(this IServiceCollection services, bool loadRoles)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton(new CurrentAccessOptions(loadRoles));
        services.AddScoped<CurrentAccountAccess>();
        services.AddScoped<IAuthorizationHandler, CurrentAccessHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, SessionFailureResultHandler>();
        return services;
    }

    /// <summary>A policy that requires an authenticated user who passes <paramref name="requirement"/> now.</summary>
    public static AuthorizationPolicyBuilder RequireCurrentAccess(this AuthorizationPolicyBuilder policy, CurrentAccessRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return policy.RequireAuthenticatedUser().AddRequirements(requirement);
    }
}

/// <param name="LoadRoles">Whether the current roles are read with the account (needed only by role requirements).</param>
public sealed record CurrentAccessOptions(bool LoadRoles);

/// <param name="AnyOfRoles">The account must hold one of these roles now; null means no role check.</param>
/// <param name="RequireActiveAccount">Whether <c>users.IsActive</c> must be true.</param>
public sealed record CurrentAccessRequirement(IReadOnlySet<string>? AnyOfRoles, bool RequireActiveAccount) : IAuthorizationRequirement;

/// <summary>Reads the caller's account access once per request.</summary>
public sealed class CurrentAccountAccess(IAuthService authService, CurrentAccessOptions options)
{
    private Task<AccountAccess?>? access;

    public Task<AccountAccess?> GetAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        var sessionId = user.GetSessionId();
        return access ??= userId == Guid.Empty || sessionId == Guid.Empty
            ? Task.FromResult<AccountAccess?>(null)
            : authService.GetAccountAccessAsync(userId, sessionId, options.LoadRoles, cancellationToken);
    }
}

public sealed class CurrentAccessHandler(CurrentAccountAccess currentAccess, IHttpContextAccessor httpContextAccessor, CurrentAccessOptions options)
    : AuthorizationHandler<CurrentAccessRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, CurrentAccessRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true) return;

        // A role requirement on a host that does not load roles is a wiring error: never let it pass.
        if (requirement.AnyOfRoles is not null && !options.LoadRoles)
        {
            context.Fail(new AuthorizationFailureReason(this, "roles_not_loaded"));
            return;
        }

        var cancellationToken = httpContextAccessor.HttpContext?.RequestAborted ?? CancellationToken.None;
        var access = await currentAccess.GetAsync(context.User, cancellationToken);
        if (access is null || !access.SessionActive || (requirement.RequireActiveAccount && !access.IsActive))
        {
            context.Fail(new AuthorizationFailureReason(this, CurrentAccess.SessionFailure));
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
            && authorizeResult.AuthorizationFailure?.FailureReasons.Any(reason => reason.Message == CurrentAccess.SessionFailure) == true)
        {
            return defaultHandler.HandleAsync(next, context, policy, PolicyAuthorizationResult.Challenge());
        }

        return defaultHandler.HandleAsync(next, context, policy, authorizeResult);
    }
}
