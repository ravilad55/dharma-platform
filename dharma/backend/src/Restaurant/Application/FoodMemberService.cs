using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

/// <summary>
/// The members of a food business. For administrators only in this phase: the API must check its administrator policy before it calls a method.
/// <para>
/// Every change locks the organisation first, so two changes of the same business never decide on the same state. After each change there is an owner
/// who can sign in; otherwise it is refused with <c>last_owner</c> (<see cref="FoodOwnership"/>).
/// </para>
/// </summary>
public interface IFoodMemberService
{
    /// <summary>An existing, active account. Somebody whose membership was revoked is restored instead.</summary>
    Task<FoodMemberDetails> AddAsync(AuditActor administrator, Guid businessId, Guid userId, FoodMemberRole role, IReadOnlyCollection<Guid>? outletIds = null, CancellationToken cancellationToken = default);
    /// <summary>A new owner loses the outlet assignments, because an owner reaches every outlet.</summary>
    Task<FoodMemberDetails> ChangeRoleAsync(AuditActor administrator, Guid businessId, Guid membershipId, FoodMemberRole role, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>One change: the receiver becomes owner, and the previous owner gets another role or, with null, is revoked.</summary>
    /// <param name="administrator">Who decides.</param>
    /// <param name="businessId">The business.</param>
    /// <param name="fromMembershipId">The present owner. <paramref name="ifMatch"/> is the version of this membership.</param>
    /// <param name="toMembershipId">An active member who is not an owner yet.</param>
    /// <param name="previousOwnerRole">Null to revoke the previous owner.</param>
    /// <param name="ifMatch">See above.</param>
    /// <param name="cancellationToken">Cancels until the commit starts.</param>
    Task<FoodMemberDetails> TransferOwnershipAsync(AuditActor administrator, Guid businessId, Guid fromMembershipId, Guid toMembershipId, FoodMemberRole? previousOwnerRole, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>Has effect with the next request of the member. The outlet assignments are deleted.</summary>
    Task<FoodMemberDetails> RevokeAsync(AuditActor administrator, Guid businessId, Guid membershipId, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>With the earlier role. Outlets do not come back by themselves.</summary>
    Task<FoodMemberDetails> RestoreAsync(AuditActor administrator, Guid businessId, Guid membershipId, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>Replaces the outlets of a manager or of kitchen staff.</summary>
    Task<FoodMemberDetails> AssignOutletsAsync(AuditActor administrator, Guid businessId, Guid membershipId, IReadOnlyCollection<Guid> outletIds, string? ifMatch, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FoodMemberDetails>> ListAsync(Guid businessId, CancellationToken cancellationToken = default);
}

internal sealed class FoodMemberService(IFoodTransactions transactions, IFoodStore reads, IPartnerMembers members) : IFoodMemberService
{
    public Task<FoodMemberDetails> AddAsync(AuditActor administrator, Guid businessId, Guid userId, FoodMemberRole role, IReadOnlyCollection<Guid>? outletIds = null, CancellationToken cancellationToken = default)
    {
        var outlets = Clean(outletIds ?? []);
        var id = Guid.NewGuid();
        return transactions.RunAsync(new FoodCommand(administrator, "food.member.add", FoodCommand.Member, id), async (unit, ct) =>
        {
            var current = await LockAsync(unit, businessId, ct);
            if (current.Any(member => member.UserId == userId))
                throw new FoodException("member_exists", 409, "This user is or was a member already. Change or restore that membership.");
            await RequireActiveAccountAsync(unit, userId, ct);
            var added = new PartnerMember(id, businessId, userId, ToPartner(role), null, AccountIsActive: true, 1);
            // The domain refuses an owner with outlets and unknown roles.
            FoodMembership.Create(userId, businessId, role, isActive: true, outlets);
            await RequireOutletsAsync(unit, businessId, outlets, ct);

            var now = unit.Now;
            unit.Members.StageNewMember(added, now);
            await unit.Store.StageAssignmentsAsync(id, businessId, outlets, now, ct);
            unit.Record(businessId, now, null, Values(added, outlets));
            return ToDetails(added, outlets);
        }, cancellationToken);
    }

    public Task<FoodMemberDetails> ChangeRoleAsync(AuditActor administrator, Guid businessId, Guid membershipId, FoodMemberRole role, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeAsync(administrator, businessId, membershipId, "food.member.role", ifMatch, (member, _) =>
        {
            RequireActive(member);
            if (member.Role == ToPartner(role)) throw new FoodException("member_role_conflict", 409, "The member has this role already.");
            if (role == FoodMemberRole.Owner) RequireAccount(member);
            return member with { Role = ToPartner(role) };
        }, cancellationToken);

    public Task<FoodMemberDetails> RevokeAsync(AuditActor administrator, Guid businessId, Guid membershipId, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeAsync(administrator, businessId, membershipId, "food.member.revoke", ifMatch, (member, now) =>
        {
            RequireActive(member);
            return member with { RevokedAtUtc = now };
        }, cancellationToken);

    public Task<FoodMemberDetails> RestoreAsync(AuditActor administrator, Guid businessId, Guid membershipId, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeAsync(administrator, businessId, membershipId, "food.member.restore", ifMatch, (member, _) =>
        {
            if (member.IsActive) throw new FoodException("member_active", 409, "The membership is active already.");
            RequireAccount(member);
            return member with { RevokedAtUtc = null };
        }, cancellationToken);

    public Task<FoodMemberDetails> TransferOwnershipAsync(AuditActor administrator, Guid businessId, Guid fromMembershipId, Guid toMembershipId, FoodMemberRole? previousOwnerRole, string? ifMatch, CancellationToken cancellationToken = default)
    {
        if (previousOwnerRole == FoodMemberRole.Owner || fromMembershipId == toMembershipId)
            throw new FoodException("food_request_invalid", 400, "A transfer needs two members, and the previous owner gets another role.", audited: false);
        var expected = FoodETag.Require(ifMatch, 'm');
        return transactions.RunAsync(new FoodCommand(administrator, "food.member.transfer", FoodCommand.Member, fromMembershipId), async (unit, ct) =>
        {
            var current = await LockAsync(unit, businessId, ct);
            var (owner, to) = (Find(current, fromMembershipId), Find(current, toMembershipId));
            FoodETag.RequireCurrent(expected, owner.Version);
            RequireActive(owner);
            RequireActive(to);
            if (owner.Role != PartnerRole.Owner || to.Role == PartnerRole.Owner)
                throw new FoodException("member_role_conflict", 409, "Ownership goes from an owner to a member who is not an owner yet.");
            RequireAccount(to);

            var now = unit.Now;
            var receiver = to with { Role = PartnerRole.Owner };
            var previous = previousOwnerRole is { } role ? owner with { Role = ToPartner(role) } : owner with { RevokedAtUtc = now };
            RequireOwner(businessId, current, [.. current.Select(member => member.Id == to.Id ? receiver : member.Id == owner.Id ? previous : member)]);

            var outletsOfReceiver = await unit.Store.GetAssignedOutletsAsync(to.Id, ct);
            // The receiver first; both are saved together, so nobody ever sees the state in between.
            var savedReceiver = unit.Members.StageMember(to, receiver.Role, null, now);
            var savedPrevious = unit.Members.StageMember(owner, previous.Role, previous.RevokedAtUtc, now);
            await unit.Store.StageAssignmentsAsync(to.Id, businessId, [], now, ct);
            unit.Record(businessId, now,
                Pair(Values(owner, []), Values(to, outletsOfReceiver)), Pair(Values(savedPrevious, []), Values(savedReceiver, [])));
            return ToDetails(savedReceiver, []);
        }, cancellationToken);
    }

    public Task<FoodMemberDetails> AssignOutletsAsync(AuditActor administrator, Guid businessId, Guid membershipId, IReadOnlyCollection<Guid> outletIds, string? ifMatch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outletIds);
        var outlets = Clean(outletIds);
        var expected = FoodETag.Require(ifMatch, 'm');
        return transactions.RunAsync(new FoodCommand(administrator, "food.member.outlets", FoodCommand.Member, membershipId), async (unit, ct) =>
        {
            var member = Find(await LockAsync(unit, businessId, ct), membershipId);
            FoodETag.RequireCurrent(expected, member.Version);
            RequireActive(member);
            FoodMembership.Create(member.UserId, businessId, ToFood(member.Role), isActive: true, outlets);
            var before = await unit.Store.GetAssignedOutletsAsync(membershipId, ct);
            await RequireOutletsAsync(unit, businessId, outlets, ct);

            var now = unit.Now;
            var saved = unit.Members.StageMember(member, member.Role, null, now);
            await unit.Store.StageAssignmentsAsync(membershipId, businessId, outlets, now, ct);
            unit.Record(businessId, now, Values(member, before), Values(saved, outlets));
            return ToDetails(saved, outlets);
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<FoodMemberDetails>> ListAsync(Guid businessId, CancellationToken cancellationToken = default)
    {
        var assignments = await reads.GetAssignmentsAsync(businessId, cancellationToken);
        return [.. (await members.ListMembersAsync(businessId, cancellationToken)).Select(member => ToDetails(member, assignments.GetValueOrDefault(member.Id) ?? []))];
    }

    /// <summary>Role and revocation of one member. Outlets stay only if the member stays an active manager or kitchen staff.</summary>
    private Task<FoodMemberDetails> ChangeAsync(AuditActor administrator, Guid businessId, Guid membershipId, string action, string? ifMatch,
        Func<PartnerMember, DateTimeOffset, PartnerMember> change, CancellationToken cancellationToken)
    {
        var expected = FoodETag.Require(ifMatch, 'm');
        return transactions.RunAsync(new FoodCommand(administrator, action, FoodCommand.Member, membershipId), async (unit, ct) =>
        {
            var current = await LockAsync(unit, businessId, ct);
            var member = Find(current, membershipId);
            FoodETag.RequireCurrent(expected, member.Version);
            var now = unit.Now;
            var changed = change(member, now);
            RequireOwner(businessId, current, [.. current.Select(other => other.Id == membershipId ? changed : other)]);

            var before = await unit.Store.GetAssignedOutletsAsync(membershipId, ct);
            var after = changed.IsActive && changed.Role != PartnerRole.Owner ? before : [];
            var saved = unit.Members.StageMember(member, changed.Role, changed.RevokedAtUtc, now);
            if (after.Count != before.Count) await unit.Store.StageAssignmentsAsync(membershipId, businessId, after, now, ct);
            unit.Record(businessId, now, Values(member, before), Values(saved, after));
            return ToDetails(saved, after);
        }, cancellationToken);
    }

    /// <summary>Organisation, business, memberships, accounts. The memberships cannot change any more until the end of the transaction.</summary>
    private static async Task<IReadOnlyList<PartnerMember>> LockAsync(FoodUnit unit, Guid businessId, CancellationToken cancellationToken)
    {
        if (await unit.Members.LockOrganizationAsync(businessId, cancellationToken) is null) throw FoodBusinessService.NotFound();
        var business = await unit.Store.LockBusinessAsync(businessId, forChange: false, cancellationToken) ?? throw FoodBusinessService.NotFound();
        var current = await unit.Members.LockMembersAsync(businessId, forChange: true, cancellationToken);
        await unit.RequireActiveAdministratorAsync(cancellationToken);
        if (business.Business.Archived is not null) throw new FoodRuleException(FoodBusiness.AlreadyArchived, "The members of an archived business cannot be changed.");
        return current;
    }

    internal static async Task RequireActiveAccountAsync(FoodUnit unit, Guid userId, CancellationToken cancellationToken)
    {
        switch (await unit.Members.LockAccountAsync(userId, cancellationToken))
        {
            case null: throw new FoodException("user_not_found", 404, "The user was not found.");
            case false: throw UserInactive();
        }
    }

    private static Guid[] Clean(IReadOnlyCollection<Guid> outletIds) => outletIds.Contains(Guid.Empty)
        ? throw new FoodException("food_request_invalid", 400, "An outlet id is empty.", audited: false)
        : [.. outletIds.Distinct()];

    private static async Task RequireOutletsAsync(FoodUnit unit, Guid businessId, Guid[] outlets, CancellationToken cancellationToken)
    {
        // The same answer for an unknown outlet, an archived one and one of another business.
        if (outlets.Length > 0 && (await unit.Store.LockOutletsForAssignmentAsync(businessId, outlets, cancellationToken)).Count != outlets.Length)
            throw new FoodException("outlet_not_found", 404, "At least one outlet was not found in this business.");
    }

    private static void RequireOwner(Guid businessId, IEnumerable<PartnerMember> before, IEnumerable<PartnerMember> after) =>
        FoodOwnership.RequireOwner(businessId, before.Select(ToDomain), after.Select(ToDomain));

    private static PartnerMember Find(IEnumerable<PartnerMember> current, Guid membershipId) =>
        current.SingleOrDefault(member => member.Id == membershipId) ?? throw new FoodException("member_not_found", 404, "The member was not found in this business.");

    private static void RequireActive(PartnerMember member)
    {
        if (!member.IsActive) throw new FoodException("member_revoked", 409, "The membership was revoked. Restore it first.");
    }

    private static void RequireAccount(PartnerMember member)
    {
        if (!member.AccountIsActive) throw UserInactive();
    }

    private static FoodException UserInactive() => new("user_inactive", 409, "This account is not active.");

    internal static FoodMember ToDomain(PartnerMember member) =>
        new(FoodMembership.Create(member.UserId, member.OrganizationId, ToFood(member.Role), member.IsActive), member.AccountIsActive);

    internal static FoodMemberRole ToFood(PartnerRole role) => role switch
    {
        PartnerRole.Owner => FoodMemberRole.Owner,
        PartnerRole.Manager => FoodMemberRole.Manager,
        PartnerRole.KitchenStaff => FoodMemberRole.KitchenStaff,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown member role.")
    };

    private static PartnerRole ToPartner(FoodMemberRole role) => role switch
    {
        FoodMemberRole.Owner => PartnerRole.Owner,
        FoodMemberRole.Manager => PartnerRole.Manager,
        FoodMemberRole.KitchenStaff => PartnerRole.KitchenStaff,
        _ => throw new FoodException("food_request_invalid", 400, "Unknown member role.", audited: false)
    };

    private static FoodMemberDetails ToDetails(PartnerMember member, IReadOnlyList<Guid> outlets) =>
        new(member.Id, member.OrganizationId, member.UserId, ToFood(member.Role), member.IsActive, member.AccountIsActive, outlets, member.Version);

    private static Dictionary<string, string?> Values(PartnerMember member, IReadOnlyCollection<Guid> outlets) => new()
    {
        // The number too, because a long list is cut off in the audit record.
        ["userId"] = member.UserId.ToString(), ["role"] = member.Role.ToString(), ["active"] = member.IsActive ? "true" : "false",
        ["outletCount"] = outlets.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), ["outlets"] = outlets.Count == 0 ? null : string.Join(',', outlets.Order())
    };

    private static Dictionary<string, string?> Pair(Dictionary<string, string?> owner, Dictionary<string, string?> to) =>
        owner.Select(value => KeyValuePair.Create("from." + value.Key, value.Value)).Concat(to.Select(value => KeyValuePair.Create("to." + value.Key, value.Value))).ToDictionary();
}
