using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <summary>Organisations and memberships of the Identity module. No other class touches these two tables.</summary>
internal sealed class EfPartnerMembers(DharmaDbContext dbContext, PartnerLockOrder order) : IPartnerMembers
{
    // The locking statements are not composed with LINQ: EF would wrap them in a derived table, where MySQL does not allow a locking clause.
    // The index is prescribed for statements that lock several rows: otherwise MySQL may read the whole table, for example while it is small, and
    // then waits for the rows of other organisations.

    public async Task<PartnerOrganization?> LockOrganizationAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        order.Before(PartnerLock.Organization);
        var rows = await dbContext.PartnerOrganizations.FromSql($"SELECT * FROM `partner_organizations` WHERE `Id` = {organizationId} FOR UPDATE").ToListAsync(cancellationToken);
        return rows.Select(ToSnapshot).SingleOrDefault();
    }

    public async Task<IReadOnlyList<PartnerMember>> LockMembersAsync(Guid organizationId, bool forChange, CancellationToken cancellationToken)
    {
        order.Before(PartnerLock.Membership);
        var rows = await (forChange
            ? dbContext.PartnerMemberships.FromSql($"SELECT * FROM `partner_memberships` FORCE INDEX (`IX_partner_memberships_OrganizationId_UserId`) WHERE `OrganizationId` = {organizationId} ORDER BY `Id` FOR UPDATE")
            : dbContext.PartnerMemberships.FromSql($"SELECT * FROM `partner_memberships` FORCE INDEX (`IX_partner_memberships_OrganizationId_UserId`) WHERE `OrganizationId` = {organizationId} ORDER BY `Id` FOR SHARE")).ToListAsync(cancellationToken);
        order.Before(PartnerLock.User);
        var active = (await dbContext.Database.SqlQuery<Account>(
            $"SELECT u.`Id`, u.`IsActive` FROM `partner_memberships` m FORCE INDEX (`IX_partner_memberships_OrganizationId_UserId`) STRAIGHT_JOIN `users` u FORCE INDEX (PRIMARY) ON u.`Id` = m.`UserId` WHERE m.`OrganizationId` = {organizationId} ORDER BY u.`Id` FOR SHARE OF u")
            .ToListAsync(cancellationToken)).Where(account => account.IsActive).Select(account => account.Id).ToHashSet();
        return [.. rows.Select(row => ToSnapshot(row, active.Contains(row.UserId)))];
    }

    public async Task<PartnerMember?> LockActiveMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken)
    {
        order.Before(PartnerLock.Membership);
        var rows = await dbContext.PartnerMemberships
            .FromSql($"SELECT * FROM `partner_memberships` WHERE `OrganizationId` = {organizationId} AND `UserId` = {userId} FOR SHARE").ToListAsync(cancellationToken);
        return rows.SingleOrDefault() is { Status: PartnerMembershipStatus.Active } row && await LockAccountAsync(userId, cancellationToken) is true
            ? ToSnapshot(row, accountIsActive: true)
            : null;
    }

    public async Task<bool?> LockAccountAsync(Guid userId, CancellationToken cancellationToken)
    {
        order.Before(PartnerLock.User);
        var rows = await dbContext.Database.SqlQuery<Account>($"SELECT `Id`, `IsActive` FROM `users` WHERE `Id` = {userId} FOR SHARE").ToListAsync(cancellationToken);
        return rows.SingleOrDefault()?.IsActive;
    }

    public void StageNewOrganization(PartnerOrganization organization, DateTimeOffset now) => dbContext.PartnerOrganizations.Add(new PartnerOrganizationRecord
    {
        Id = organization.Id, LegalName = organization.LegalName, DisplayName = organization.DisplayName, Version = organization.Version, CreatedAtUtc = now, UpdatedAtUtc = now
    });

    public PartnerOrganization StageNames(PartnerOrganization organization, string legalName, string displayName, DateTimeOffset now)
    {
        var record = dbContext.PartnerOrganizations.Local.Single(row => row.Id == organization.Id);
        (record.LegalName, record.DisplayName, record.UpdatedAtUtc) = (legalName, displayName, now);
        record.Version++;
        return ToSnapshot(record);
    }

    public void StageNewMember(PartnerMember member, DateTimeOffset now) => dbContext.PartnerMemberships.Add(new PartnerMembershipRecord
    {
        Id = member.Id, OrganizationId = member.OrganizationId, UserId = member.UserId, Role = member.Role, Status = StatusOf(member.RevokedAtUtc),
        RevokedAtUtc = member.RevokedAtUtc, Version = member.Version, CreatedAtUtc = now, UpdatedAtUtc = now
    });

    public PartnerMember StageMember(PartnerMember member, PartnerRole role, DateTimeOffset? revokedAtUtc, DateTimeOffset now)
    {
        var record = dbContext.PartnerMemberships.Local.Single(row => row.Id == member.Id);
        (record.Role, record.Status, record.RevokedAtUtc, record.UpdatedAtUtc) = (role, StatusOf(revokedAtUtc), revokedAtUtc, now);
        record.Version++;
        return ToSnapshot(record, member.AccountIsActive);
    }

    public async Task<PartnerOrganization?> GetOrganizationAsync(Guid organizationId, CancellationToken cancellationToken) =>
        await dbContext.PartnerOrganizations.AsNoTracking().SingleOrDefaultAsync(row => row.Id == organizationId, cancellationToken) is { } record ? ToSnapshot(record) : null;

    public async Task<PartnerMember?> FindActiveMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken) =>
        (await ReadAsync(dbContext.PartnerMemberships.Where(row => row.OrganizationId == organizationId && row.UserId == userId && row.Status == PartnerMembershipStatus.Active), cancellationToken))
            .SingleOrDefault(member => member.AccountIsActive);

    public async Task<IReadOnlyList<PartnerMember>> ListActiveMembershipsAsync(Guid userId, CancellationToken cancellationToken) =>
        [.. (await ReadAsync(dbContext.PartnerMemberships.Where(row => row.UserId == userId && row.Status == PartnerMembershipStatus.Active), cancellationToken))
            .Where(member => member.AccountIsActive)];

    public async Task<IReadOnlyList<PartnerOrganization>> ListOrganizationsAsync(IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken) =>
        [.. (await dbContext.PartnerOrganizations.AsNoTracking().Where(row => organizationIds.Contains(row.Id)).ToListAsync(cancellationToken)).Select(ToSnapshot)];

    public async Task<IReadOnlyList<PartnerMember>> ListMembersAsync(Guid organizationId, CancellationToken cancellationToken) =>
        await ReadAsync(dbContext.PartnerMemberships.Where(row => row.OrganizationId == organizationId), cancellationToken);

    public async Task<IReadOnlyList<PartnerMember>> ListReachableOwnersAsync(IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken) =>
        [.. (await ReadAsync(dbContext.PartnerMemberships.Where(row => organizationIds.Contains(row.OrganizationId)
            && row.Role == PartnerRole.Owner && row.Status == PartnerMembershipStatus.Active), cancellationToken)).Where(member => member.AccountIsActive)];

    private async Task<List<PartnerMember>> ReadAsync(IQueryable<PartnerMembershipRecord> memberships, CancellationToken cancellationToken) =>
        [.. (await memberships.AsNoTracking().OrderBy(row => row.CreatedAtUtc).ThenBy(row => row.Id)
                .Join(dbContext.IdentityUsers.AsNoTracking(), row => row.UserId, user => user.Id, (row, user) => new { row, user.IsActive })
                .ToListAsync(cancellationToken)).Select(pair => ToSnapshot(pair.row, pair.IsActive))];

    private static PartnerMembershipStatus StatusOf(DateTimeOffset? revokedAtUtc) => revokedAtUtc is null ? PartnerMembershipStatus.Active : PartnerMembershipStatus.Revoked;

    private static PartnerOrganization ToSnapshot(PartnerOrganizationRecord row) => new(row.Id, row.LegalName, row.DisplayName, row.Version);

    private static PartnerMember ToSnapshot(PartnerMembershipRecord row, bool accountIsActive) =>
        new(row.Id, row.OrganizationId, row.UserId, row.Role, row.RevokedAtUtc, accountIsActive, row.Version);

    private sealed record Account(Guid Id, bool IsActive);
}
