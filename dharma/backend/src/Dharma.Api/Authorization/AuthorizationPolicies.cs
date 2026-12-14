using Dharma.Identity.Domain;

namespace Dharma.Api.Authorization;

/// <summary>
/// Customer API policies. Admin and shop-owner policies belong to Dharma.Admin.Api. Tokens accepted
/// here carry the customer audience; role claims come from <c>user_roles</c>, never from requests.
/// </summary>
public static class AuthorizationPolicies
{
    /// <summary>Customer-facing operations. Requires CUSTOMER.</summary>
    public const string CustomerOnly = "CustomerOnly";

    public static IServiceCollection AddCustomerAuthorization(this IServiceCollection services) =>
        services.AddAuthorization(options =>
            options.AddPolicy(CustomerOnly, policy => policy.RequireAuthenticatedUser().RequireRole(RoleCodes.Customer)));
}
