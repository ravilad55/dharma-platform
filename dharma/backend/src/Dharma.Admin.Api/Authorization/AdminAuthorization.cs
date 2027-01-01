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

    /// <summary>
    /// Approving and publishing content for customers (decision D20). Requires ADMIN and CONTENT_APPROVER now: not every administrator decides what
    /// customers read, and nobody does without being an administrator.
    /// </summary>
    public const string ContentApprover = "ContentApprover";

    /// <summary>
    /// Reading the contact data of a booking (decision B12). Requires ADMIN and BOOKING_CONTACT now. The endpoint itself asks for it, so that a refusal is
    /// audited as well.
    /// </summary>
    public const string BookingContact = "BookingContact";

    /// <summary>Shop-owner operations. Requires POOJA_SHOP now, plus the per-shop ownership check in the application service.</summary>
    public const string PoojaShopOnly = "PoojaShopOnly";

    /// <summary>
    /// Food partners. Requires only an active account and session, no role: what somebody reaches is decided by the memberships, which the food
    /// services read on every request. It never gives administrator rights, and an administrator has no special rights behind it.
    /// </summary>
    public const string FoodPartner = "FoodPartner";

    /// <summary>
    /// Pandits. Like <see cref="FoodPartner"/> it requires only an active account and session: the Pandit services read the membership on every
    /// request. It is a policy of its own, so neither of the two ever opens an endpoint of the other.
    /// </summary>
    public const string PanditPartner = "PanditPartner";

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
            options.AddPolicy(ContentApprover, Build(new CurrentAccessRequirement(new HashSet<string> { RoleCodes.Admin }, RequireActiveAccount: true),
                new CurrentAccessRequirement(new HashSet<string> { RoleCodes.ContentApprover }, RequireActiveAccount: true)));
            options.AddPolicy(BookingContact, Build(new CurrentAccessRequirement(new HashSet<string> { RoleCodes.Admin }, RequireActiveAccount: true),
                new CurrentAccessRequirement(new HashSet<string> { RoleCodes.BookingContact }, RequireActiveAccount: true)));
            options.AddPolicy(PoojaShopOnly, Build(new CurrentAccessRequirement(new HashSet<string> { RoleCodes.PoojaShop }, RequireActiveAccount: true)));
            options.AddPolicy(FoodPartner, Build(new CurrentAccessRequirement(null, RequireActiveAccount: true)));
            options.AddPolicy(PanditPartner, Build(new CurrentAccessRequirement(null, RequireActiveAccount: true)));
            options.AddPolicy(PortalUser, portalUser);
            options.AddPolicy(ActiveSession, Build(new CurrentAccessRequirement(null, RequireActiveAccount: false)));
            options.DefaultPolicy = portalUser;
            options.FallbackPolicy = portalUser;
        });
    }

    /// <summary>Every requirement must be met.</summary>
    private static AuthorizationPolicy Build(params CurrentAccessRequirement[] requirements) =>
        requirements.Aggregate(new AuthorizationPolicyBuilder(), (builder, requirement) => builder.RequireCurrentAccess(requirement)).Build();
}
