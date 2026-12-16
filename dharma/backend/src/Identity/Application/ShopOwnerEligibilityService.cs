using Dharma.Identity.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Identity.Application;

/// <summary>
/// Decides whether a user may own a partner shop: the user exists, is active and holds POOJA_SHOP.
/// <para>
/// Concurrency: it takes the same role-assignment lock as <see cref="RoleManagementService"/>, which
/// takes it first in every role change. While the caller's transaction holds the lock, POOJA_SHOP
/// cannot be removed from the user; a removal that ran first has committed before the lock is
/// granted, and the locking reads see it. The removal path in turn counts owned shops after taking
/// the lock, so it sees an ownership change committed before it. Either way no shop ends up owned by
/// a user without POOJA_SHOP.
/// </para>
/// <para>
/// The user's state is read with locking reads rather than snapshot reads: in MySQL REPEATABLE READ a
/// snapshot read after the lock can still return data older than the lock if the transaction read
/// anything before it.
/// </para>
/// </summary>
public sealed class ShopOwnerEligibilityService(IRoleAdministrationStore store) : IShopOwnerEligibilityCheck
{
    public async Task<ShopOwnerCheck> LockAndCheckAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var roleLock = await store.LockRoleAssignmentsAsync(cancellationToken);
        try
        {
            // Every caller is an active administrator, so the ADMIN role row exists; if it does not,
            // the lock would not serialize anything, so fail closed rather than decide unprotected.
            if (!await store.RoleAssignmentLockRowExistsAsync(cancellationToken))
                throw new InvalidOperationException("The role-assignment lock row is missing; refusing to check shop ownership without it.");

            var eligibility = userId == Guid.Empty
                ? ShopOwnerEligibility.UserNotFound
                : Decide(await store.GetUserAccessForShareAsync(userId, cancellationToken));
            return new ShopOwnerCheck(eligibility, roleLock);
        }
        catch
        {
            await roleLock.DisposeAsync();
            throw;
        }
    }

    private static ShopOwnerEligibility Decide(LockedUserAccess? access) => access switch
    {
        null => ShopOwnerEligibility.UserNotFound,
        { IsActive: false } => ShopOwnerEligibility.UserInactive,
        _ when !access.RoleCodes.Contains(RoleCodes.PoojaShop) => ShopOwnerEligibility.MissingShopRole,
        _ => ShopOwnerEligibility.Eligible
    };
}
