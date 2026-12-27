namespace Dharma.Restaurant.Domain;

/// <summary>A membership together with the state of the user's account. Both come from the database.</summary>
/// <param name="Membership">Revoked ones are kept and are not active.</param>
/// <param name="AccountIsActive">Whether the user can sign in at all.</param>
public sealed record FoodMember(FoodMembership Membership, bool AccountIsActive)
{
    public FoodMembership Membership { get; } = Membership ?? throw new ArgumentNullException(nameof(Membership));

    internal bool IsActiveOwner => Membership is { IsActive: true, Role: FoodMemberRole.Owner };
    internal bool IsReachableOwner => IsActiveOwner && AccountIsActive;
}

/// <summary>A business that nobody can act for. Administrators must find it a new owner.</summary>
public sealed record OwnerAlert(Guid BusinessId)
{
    public const string Code = "business_without_owner";

    /// <summary>For administrators only: partners must not learn that an account was deactivated.</summary>
    public static bool MaySee(FoodActor actor) => actor == FoodActor.Administrator;
}

/// <summary>
/// Every business has at least one reachable owner: an active membership as owner, and an account that can sign in.
/// <para>
/// Changing members can never break this; <see cref="RequireOwner"/> refuses it. There is exactly one exception. Deactivating an account for
/// security reasons is never refused, because a stolen account must be stopped at once. It changes no membership, and
/// <see cref="LeftWithoutOwner"/> names the businesses for which administrators need an alert.
/// </para>
/// </summary>
public static class FoodOwnership
{
    public const string LastOwner = "last_owner";

    public static bool HasReachableOwner(Guid businessId, IEnumerable<FoodMember> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        return members.Any(member => member.Membership.BusinessId == businessId && member.IsReachableOwner);
    }

    /// <summary>
    /// For every transfer, demotion and revocation, on the complete result and under the lock of the organisation. While a business has no
    /// reachable owner, changes that take no owner away stay possible, for example removing a cook or adding the new owner.
    /// </summary>
    /// <exception cref="FoodRuleException">The change takes an owner away and leaves nobody who could act.</exception>
    public static void RequireOwner(Guid businessId, IEnumerable<FoodMember> before, IEnumerable<FoodMember> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        var result = after?.ToArray() ?? throw new ArgumentNullException(nameof(after));
        if (HasReachableOwner(businessId, result)) return;
        var remaining = ActiveOwners(businessId, result);
        if (ActiveOwners(businessId, before).IsSubsetOf(remaining)) return;
        throw new FoodRuleException(LastOwner, "The business would have no owner who can sign in.");
    }

    /// <summary>
    /// The businesses that lose their last reachable owner when this account is deactivated. It never refuses, and it changes no membership.
    /// Call it with the members as they are before the deactivation.
    /// </summary>
    public static IReadOnlyList<OwnerAlert> LeftWithoutOwner(Guid deactivatedUserId, IEnumerable<FoodMember> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        var all = members.ToArray();
        return
        [
            .. all.Where(member => member.IsReachableOwner && member.Membership.UserId == deactivatedUserId)
                .Select(member => member.Membership.BusinessId).Distinct()
                .Where(business => !HasReachableOwner(business, all.Where(member => member.Membership.UserId != deactivatedUserId)))
                .Select(business => new OwnerAlert(business))
        ];
    }

    /// <summary>
    /// All businesses that need an owner now, for the administrators' list. It is worked out from the memberships, so a lost notification cannot
    /// hide one. Rejected and archived businesses need no owner.
    /// </summary>
    public static IReadOnlyList<OwnerAlert> NeedingAnOwner(IEnumerable<FoodBusiness> businesses, IEnumerable<FoodMember> members)
    {
        ArgumentNullException.ThrowIfNull(businesses);
        ArgumentNullException.ThrowIfNull(members);
        var covered = members.Where(member => member.IsReachableOwner).Select(member => member.Membership.BusinessId).ToHashSet();
        return
        [
            .. businesses.Where(business => business.Archived is null && business.Status != BusinessStatus.Rejected && !covered.Contains(business.Id))
                .Select(business => new OwnerAlert(business.Id))
        ];
    }

    private static HashSet<Guid> ActiveOwners(Guid businessId, IEnumerable<FoodMember> members) =>
        [.. members.Where(member => member.Membership.BusinessId == businessId && member.IsActiveOwner).Select(member => member.Membership.UserId)];
}
