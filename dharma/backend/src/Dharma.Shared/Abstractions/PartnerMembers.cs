namespace Dharma.SharedKernel.Abstractions;

/// <summary>The role of a member in one partner organisation. It is not an account role and never makes an administrator. An active membership only admits to the sign-in of the admin API.</summary>
public enum PartnerRole { Owner = 1, Manager = 2, KitchenStaff = 3 }

public sealed record PartnerOrganization(Guid Id, string LegalName, string DisplayName, long Version);

/// <param name="Id">The membership.</param>
/// <param name="OrganizationId">The organisation.</param>
/// <param name="UserId">The user.</param>
/// <param name="Role">One role per user and organisation.</param>
/// <param name="RevokedAtUtc">Null exactly for an active membership. Revoked ones are kept.</param>
/// <param name="AccountIsActive">Whether the user can sign in at all.</param>
/// <param name="Version">Increases with every change, also of the member's outlets.</param>
public sealed record PartnerMember(Guid Id, Guid OrganizationId, Guid UserId, PartnerRole Role, DateTimeOffset? RevokedAtUtc, bool AccountIsActive, long Version)
{
    public bool IsActive => RevokedAtUtc is null;
}

/// <summary>
/// Organisations and their members, which belong to Identity, for the modules that partners work in. The methods named Lock and Stage work inside
/// the caller's open <c>READ COMMITTED</c> transaction: the caller decides by its own rules, saves and commits. No method begins or commits one.
/// <para>
/// The lock order is organisation, business, membership, user, outlet. A lock against this order is refused before the statement is sent.
/// </para>
/// </summary>
public interface IPartnerMembers
{
    /// <summary>Every change of members takes this lock first, so the changes of one organisation wait for each other.</summary>
    Task<PartnerOrganization?> LockOrganizationAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>All memberships of the organisation, also revoked ones, and then the accounts of the users (shared).</summary>
    Task<IReadOnlyList<PartnerMember>> LockMembersAsync(Guid organizationId, bool forChange, CancellationToken cancellationToken);

    /// <summary>The user's membership and account (both shared). Null unless both are active, so a revocation has effect at once.</summary>
    Task<PartnerMember?> LockActiveMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Whether the account is active (shared lock). Null if it does not exist.</summary>
    Task<bool?> LockAccountAsync(Guid userId, CancellationToken cancellationToken);

    void StageNewOrganization(PartnerOrganization organization, DateTimeOffset now);

    /// <summary>The organisation must be locked. The version increases by one.</summary>
    PartnerOrganization StageNames(PartnerOrganization organization, string legalName, string displayName, DateTimeOffset now);

    void StageNewMember(PartnerMember member, DateTimeOffset now);

    /// <summary>Role and revocation. The member must be locked for a change. The version increases by one.</summary>
    PartnerMember StageMember(PartnerMember member, PartnerRole role, DateTimeOffset? revokedAtUtc, DateTimeOffset now);

    Task<PartnerOrganization?> GetOrganizationAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>Read without a lock on every request. Null unless membership and account are active.</summary>
    Task<PartnerMember?> FindActiveMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken);

    /// <summary>The active memberships of one user in all organisations. Empty if the account is not active.</summary>
    Task<IReadOnlyList<PartnerMember>> ListActiveMembershipsAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Those that exist, in any order.</summary>
    Task<IReadOnlyList<PartnerOrganization>> ListOrganizationsAsync(IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken);

    Task<IReadOnlyList<PartnerMember>> ListMembersAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>Those of the organisations that have an active owner whose account is active.</summary>
    Task<IReadOnlyList<PartnerMember>> ListReachableOwnersAsync(IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken);
}
