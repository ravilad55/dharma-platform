using Dharma.Api.Hosting.Authorization;
using Dharma.Identity.Domain;
using Microsoft.AspNetCore.Authorization;

namespace Dharma.Api.Authorization;

/// <summary>
/// Customer API policies. Admin and shop-owner policies belong to Dharma.Admin.Api. Tokens accepted
/// here carry the customer audience; role claims come from <c>user_roles</c>, never from requests.
/// </summary>
/// <remarks>
/// Every protected customer endpoint, whether it uses <see cref="CustomerOnly"/> or a plain
/// <c>[Authorize]</c> (the default policy), also passes the shared per-request account and session
/// check (<see cref="CurrentAccessRequirement"/>). The account must exist and be active, and the token's
/// session must exist, belong to the token's user, and be active (not revoked, not expired). Before
/// this check a token stayed usable for up to 15 minutes after deactivation, logout or revocation
/// (10-minute lifetime plus 5-minute clock skew). Failures answer 401. Anonymous endpoints
/// (<c>[AllowAnonymous]</c>, such as the catalog) are unaffected, and no fallback policy is set, so
/// unknown routes still answer 404.
/// </remarks>
public static class AuthorizationPolicies
{
    /// <summary>Customer-facing operations. Requires CUSTOMER (token claim) and an active account and session now.</summary>
    public const string CustomerOnly = "CustomerOnly";

    /// <summary>Active account and active session, checked against the database on every request.</summary>
    public static readonly CurrentAccessRequirement ActiveAccountAndSession = new(AnyOfRoles: null, RequireActiveAccount: true);

    public static IServiceCollection AddCustomerAuthorization(this IServiceCollection services)
    {
        // The customer requirement never checks database roles, so the role query is skipped.
        services.AddCurrentAccessValidation(loadRoles: false);
        return services.AddAuthorization(options =>
        {
            options.AddPolicy(CustomerOnly, policy => policy
                .RequireCurrentAccess(ActiveAccountAndSession)
                .RequireRole(RoleCodes.Customer));
            // Plain [Authorize] (for example /auth/me and /auth/logout) gets the same account and session check.
            options.DefaultPolicy = new AuthorizationPolicyBuilder().RequireCurrentAccess(ActiveAccountAndSession).Build();
        });
    }
}
