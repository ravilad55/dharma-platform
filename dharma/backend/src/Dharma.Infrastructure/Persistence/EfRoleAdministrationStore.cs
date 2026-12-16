using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// Role administration over the existing <c>users</c>, <c>roles</c> and <c>user_roles</c> tables.
/// Staged changes are only added to the context; the caller's transaction saves and commits them.
/// </summary>
public sealed class EfRoleAdministrationStore(DharmaDbContext dbContext) : IRoleAdministrationStore
{
    public async Task<IAsyncDisposable> LockRoleAssignmentsAsync(CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Role assignments can only be locked inside a transaction.");
        // InnoDB row lock on the ADMIN role (or the gap where it would be), held until the
        // transaction ends. Every role change takes it first, so changes are serialized.
        await dbContext.Database.ExecuteSqlAsync($"SELECT `Id` FROM `roles` WHERE `Code` = {RoleCodes.Admin} FOR UPDATE", cancellationToken);
        return NoRelease.Instance;
    }

    // Rows are never deleted from roles, so once visible the ADMIN row was present when the lock was
    // taken (a gap lock would have blocked its insertion), i.e. the lock above is a record lock.
    public Task<bool> RoleAssignmentLockRowExistsAsync(CancellationToken cancellationToken) =>
        dbContext.IdentityRoles.AsNoTracking().AnyAsync(role => role.Code == RoleCodes.Admin, cancellationToken);

    public async Task<LockedUserAccess?> GetUserAccessForShareAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Locking reads of a user's access require a transaction.");
        // Locking reads return the latest committed rows, not the transaction's snapshot, and keep
        // them from changing until the transaction ends. Not composed with LINQ: EF would wrap the
        // statement in a derived table, where MySQL does not allow a locking clause.
        var id = userId.ToString();
        var active = await dbContext.Database
            .SqlQuery<bool>($"SELECT `IsActive` AS `Value` FROM `users` WHERE `Id` = {id} FOR SHARE")
            .ToListAsync(cancellationToken);
        if (active.Count == 0) return null;
        var roleCodes = await dbContext.Database
            .SqlQuery<string>($"SELECT r.`Code` AS `Value` FROM `user_roles` ur JOIN `roles` r ON r.`Id` = ur.`RoleId` WHERE ur.`UserId` = {id} FOR SHARE OF ur")
            .ToListAsync(cancellationToken);
        return new LockedUserAccess(active[0], roleCodes.Order(StringComparer.Ordinal).ToArray());
    }

    public async Task<UserAccessSnapshot?> GetUserAccessAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await dbContext.IdentityUsers.AsNoTracking()
            .Where(record => record.Id == userId)
            .Select(record => new { record.Id, record.DisplayName, record.PhoneNormalized, record.IsActive, record.CreatedAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (user is null) return null;
        var roles = await RoleCodesAsync([userId], cancellationToken);
        return new UserAccessSnapshot(user.Id, user.DisplayName, user.PhoneNormalized, user.IsActive, user.CreatedAt, roles.GetValueOrDefault(userId, []));
    }

    public async Task<IReadOnlyList<UserSummarySnapshot>> GetUserSummariesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        if (userIds.Count == 0) return [];
        var ids = userIds.Distinct().ToArray();
        return await dbContext.IdentityUsers.AsNoTracking()
            .Where(user => ids.Contains(user.Id))
            .Select(user => new UserSummarySnapshot(user.Id, user.DisplayName, user.PhoneNormalized, user.IsActive))
            .ToListAsync(cancellationToken);
    }

    public async Task<UserAccessPage> ListUsersAsync(AdminUserQuery query, CancellationToken cancellationToken)
    {
        var users = dbContext.IdentityUsers.AsNoTracking();
        if (query.PhoneSearch is not null)
            users = users.Where(user => user.PhoneNormalized == query.PhoneSearch);
        if (query.NameSearch is not null)
        {
            var pattern = $"%{EscapeLike(query.NameSearch)}%";
            users = users.Where(user => user.DisplayName != null && EF.Functions.Like(user.DisplayName, pattern));
        }
        if (query.RoleCode is not null)
        {
            var code = query.RoleCode;
            users = users.Where(user => dbContext.IdentityUserRoles
                .Join(dbContext.IdentityRoles, userRole => userRole.RoleId, role => role.Id, (userRole, role) => new { userRole.UserId, role.Code })
                .Any(assignment => assignment.UserId == user.Id && assignment.Code == code));
        }

        var totalCount = await users.CountAsync(cancellationToken);
        users = query.Sort switch
        {
            AdminUserSort.CreatedOldest => users.OrderBy(user => user.CreatedAt).ThenBy(user => user.Id),
            AdminUserSort.NameAscending => users.OrderBy(user => user.DisplayName).ThenBy(user => user.Id),
            AdminUserSort.NameDescending => users.OrderByDescending(user => user.DisplayName).ThenBy(user => user.Id),
            _ => users.OrderByDescending(user => user.CreatedAt).ThenBy(user => user.Id)
        };
        var page = await users.Skip(query.Skip).Take(query.PageSize)
            .Select(record => new { record.Id, record.DisplayName, record.PhoneNormalized, record.IsActive, record.CreatedAt })
            .ToListAsync(cancellationToken);
        var roles = await RoleCodesAsync(page.Select(user => user.Id).ToArray(), cancellationToken);
        return new UserAccessPage(
            page.Select(user => new UserAccessSnapshot(user.Id, user.DisplayName, user.PhoneNormalized, user.IsActive, user.CreatedAt, roles.GetValueOrDefault(user.Id, []))).ToArray(),
            totalCount);
    }

    public Task<int> CountActiveUsersWithRoleAsync(string roleCode, CancellationToken cancellationToken) =>
        dbContext.IdentityUserRoles
            .Join(dbContext.IdentityRoles, userRole => userRole.RoleId, role => role.Id, (userRole, role) => new { userRole.UserId, role.Code })
            .Join(dbContext.IdentityUsers, assignment => assignment.UserId, user => user.Id, (assignment, user) => new { assignment.Code, user.IsActive })
            .CountAsync(row => row.Code == roleCode && row.IsActive, cancellationToken);

    public async Task StageRoleAssignmentAsync(Guid userId, Role role, DateTimeOffset assignedAt, CancellationToken cancellationToken)
    {
        var roleId = await dbContext.IdentityRoles.Where(record => record.Code == role.Code).Select(record => (Guid?)record.Id).SingleOrDefaultAsync(cancellationToken);
        if (roleId is null)
        {
            dbContext.IdentityRoles.Add(new IdentityRoleRecord { Id = role.Id, Code = role.Code, Description = role.Description });
            roleId = role.Id;
        }
        dbContext.IdentityUserRoles.Add(new IdentityUserRoleRecord { UserId = userId, RoleId = roleId.Value, AssignedAt = assignedAt });
    }

    public async Task StageRoleRemovalAsync(Guid userId, Role role, CancellationToken cancellationToken)
    {
        var assignment = await dbContext.IdentityUserRoles
            .Where(userRole => userRole.UserId == userId)
            .Join(dbContext.IdentityRoles.Where(record => record.Code == role.Code), userRole => userRole.RoleId, record => record.Id, (userRole, _) => userRole)
            .SingleOrDefaultAsync(cancellationToken);
        if (assignment is not null) dbContext.IdentityUserRoles.Remove(assignment);
    }

    private async Task<Dictionary<Guid, IReadOnlyList<string>>> RoleCodesAsync(Guid[] userIds, CancellationToken cancellationToken)
    {
        if (userIds.Length == 0) return [];
        var rows = await dbContext.IdentityUserRoles.AsNoTracking()
            .Where(userRole => userIds.Contains(userRole.UserId))
            .Join(dbContext.IdentityRoles.AsNoTracking(), userRole => userRole.RoleId, role => role.Id, (userRole, role) => new { userRole.UserId, role.Code })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(row => row.UserId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<string>)group.Select(row => row.Code).Order(StringComparer.Ordinal).ToArray());
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private sealed class NoRelease : IAsyncDisposable
    {
        public static readonly NoRelease Instance = new();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
