using Dharma.Api.Hosting.Authorization;
using Dharma.Identity.Domain;
using Microsoft.AspNetCore.Authorization;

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

    /// <summary>
    /// Food partners. Requires only an active account and session, no role: what somebody reaches is decided by the memberships, which the food
    /// services read on every request. It never gives administrator rights, and an administrator has no special rights behind it.
    /// </summary>
    public const string FoodPartner = "FoodPartner";

    /// <summary>Any portal user (ADMIN or POOJA_SHOP now). The default for <c>[Authorize]</c> and for endpoints with no attribute.</summary>
    public const string PortalUser = "PortalUser";

    /// <summary>Only an active session; used by logout so a user who lost their role can still end it.</summary>
    public const string ActiveSession = "ActiveSession";

    /// <summary>Failure reason for an inactive account or ended session; answered with 401 instead of 403.</summary>
    public const string SessionFailure = CurrentAccess.SessionFailure;

    public static IServiceCollection AddAdminAuthorization(this IServiceCollection services)
    {
        // Shared per-request validation (Dharma.Api.Hosting); the admin API also checks current roles.
        services.AddCurrentAccessValidation(loadRoles: true);
        return services.AddAuthorization(options =>
        {
            var portalUser = Build(new CurrentAccessRequirement(RoleCodes.Portal, RequireActiveAccount: true));
            options.AddPolicy(AdminOnly, Build(new CurrentAccessRequirement(new HashSet<string> { RoleCodes.Admin }, RequireActiveAccount: true)));
            options.AddPolicy(PoojaShopOnly, Build(new CurrentAccessRequirement(new HashSet<string> { RoleCodes.PoojaShop }, RequireActiveAccount: true)));
            options.AddPolicy(FoodPartner, Build(new CurrentAccessRequirement(null, RequireActiveAccount: true)));
            options.AddPolicy(PortalUser, portalUser);
            options.AddPolicy(ActiveSession, Build(new CurrentAccessRequirement(null, RequireActiveAccount: false)));
            options.DefaultPolicy = portalUser;
            options.FallbackPolicy = portalUser;
        });
    }

    private static AuthorizationPolicy Build(CurrentAccessRequirement requirement) =>
        new AuthorizationPolicyBuilder().RequireCurrentAccess(requirement).Build();
}
