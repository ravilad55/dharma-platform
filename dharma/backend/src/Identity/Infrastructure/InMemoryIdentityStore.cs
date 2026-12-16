using System.Collections.Concurrent;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;

namespace Dharma.Identity.Infrastructure;

/// <summary>
/// In-memory identity storage for development without MySQL and for tests. Role management stages
/// changes immediately (there is no transaction to roll back) under a process-wide lock.
/// </summary>
public sealed class InMemoryIdentityStore : IIdentityStore, IRoleAdministrationStore, IDisposable
{
    private readonly SemaphoreSlim roleLock = new(1, 1);
    private readonly ConcurrentDictionary<Guid, User> users = new();
    private readonly ConcurrentDictionary<Guid, CustomerProfile> profiles = new();
    private readonly ConcurrentDictionary<Guid, OtpChallenge> challenges = new();
    private readonly ConcurrentDictionary<Guid, Session> sessions = new();
    private readonly ConcurrentDictionary<string, RefreshTokenNode> tokens = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Role> roles = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(Guid, Guid), UserRole> userRoles = new();
    private readonly ConcurrentDictionary<Guid, AuthAuditEvent> auditEvents = new();

    public Task<OtpChallenge?> GetChallengeAsync(Guid challengeId, CancellationToken cancellationToken) => Task.FromResult(challenges.GetValueOrDefault(challengeId));
    public Task<OtpChallenge?> GetLatestChallengeAsync(string phone, CancellationToken cancellationToken) => Task.FromResult(challenges.Values.Where(x => x.Phone.Normalized == phone).OrderByDescending(x => x.CreatedAt).FirstOrDefault());
    public Task SaveChallengeAsync(OtpChallenge challenge, CancellationToken cancellationToken) { challenges[challenge.Id] = challenge; return Task.CompletedTask; }
    public Task<User?> GetUserByPhoneAsync(string phone, CancellationToken cancellationToken) => Task.FromResult(users.Values.FirstOrDefault(x => x.Phone.Normalized == phone));
    public Task<User?> GetUserAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult(users.GetValueOrDefault(userId));
    public Task SaveUserAsync(User user, CancellationToken cancellationToken) { users[user.Id] = user; return Task.CompletedTask; }
    public Task SaveCustomerProfileAsync(CustomerProfile profile, CancellationToken cancellationToken) { profiles[profile.UserId] = profile; return Task.CompletedTask; }
    public Task<CustomerProfile?> GetCustomerProfileAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult(profiles.GetValueOrDefault(userId));
    public Task SaveSessionAsync(Session session, CancellationToken cancellationToken) { sessions[session.Id] = session; return Task.CompletedTask; }
    public Task<Session?> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken) => Task.FromResult(sessions.GetValueOrDefault(sessionId));
    public Task<IReadOnlyList<Session>> GetSessionsAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Session>>(sessions.Values.Where(x => x.UserId == userId).ToArray());
    public Task SaveRefreshTokenAsync(RefreshTokenNode token, CancellationToken cancellationToken) { tokens[token.TokenHash] = token; return Task.CompletedTask; }
    public Task<RefreshTokenNode?> GetRefreshTokenAsync(string hash, CancellationToken cancellationToken) => Task.FromResult(tokens.GetValueOrDefault(hash));
    public Task<IReadOnlyList<RefreshTokenNode>> GetFamilyTokensAsync(Guid familyId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<RefreshTokenNode>>(tokens.Values.Where(x => x.FamilyId == familyId).ToArray());
    public Task SaveRoleAsync(Role role, CancellationToken cancellationToken) { roles[role.Code] = role; return Task.CompletedTask; }
    public Task<Role?> GetRoleByCodeAsync(string code, CancellationToken cancellationToken) => Task.FromResult(roles.GetValueOrDefault(code));
    public Task SaveUserRoleAsync(UserRole userRole, CancellationToken cancellationToken) { userRoles[(userRole.UserId, userRole.RoleId)] = userRole; return Task.CompletedTask; }
    public Task<IReadOnlyList<Role>> GetUserRolesAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Role>>(userRoles.Values.Where(x => x.UserId == userId).Select(x => roles.Values.First(r => r.Id == x.RoleId)).ToArray());
    public Task<bool> AnyUserHasRoleAsync(string roleCode, CancellationToken cancellationToken) =>
        Task.FromResult(roles.TryGetValue(roleCode, out var role) && userRoles.Values.Any(x => x.RoleId == role.Id));
    public Task SaveAuthAuditEventAsync(AuthAuditEvent auditEvent, CancellationToken cancellationToken) { auditEvents[auditEvent.Id] = auditEvent; return Task.CompletedTask; }

    public async Task<IAsyncDisposable> LockRoleAssignmentsAsync(CancellationToken cancellationToken)
    {
        await roleLock.WaitAsync(cancellationToken);
        return new Release(roleLock);
    }

    // The in-memory lock is a semaphore, not a row, so it always serializes.
    public Task<bool> RoleAssignmentLockRowExistsAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<UserAccessSnapshot?> GetUserAccessAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(users.TryGetValue(userId, out var user) ? Snapshot(user) : null);

    public Task<LockedUserAccess?> GetUserAccessForShareAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(users.TryGetValue(userId, out var user) ? new LockedUserAccess(user.IsActive, RoleCodesOf(user.Id)) : null);

    public Task<IReadOnlyList<UserSummarySnapshot>> GetUserSummariesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        return Task.FromResult<IReadOnlyList<UserSummarySnapshot>>(userIds.Distinct()
            .Select(id => users.GetValueOrDefault(id))
            .OfType<User>()
            .Select(user => new UserSummarySnapshot(user.Id, user.DisplayName, user.Phone.Normalized, user.IsActive))
            .ToArray());
    }

    public Task<UserAccessPage> ListUsersAsync(AdminUserQuery query, CancellationToken cancellationToken)
    {
        var matches = users.Values.Select(Snapshot)
            .Where(user => query.PhoneSearch is null || user.PhoneNormalized == query.PhoneSearch)
            .Where(user => query.NameSearch is null || (user.DisplayName?.Contains(query.NameSearch, StringComparison.OrdinalIgnoreCase) ?? false))
            .Where(user => query.RoleCode is null || user.RoleCodes.Contains(query.RoleCode));
        matches = query.Sort switch
        {
            AdminUserSort.CreatedOldest => matches.OrderBy(user => user.CreatedAtUtc).ThenBy(user => user.Id),
            AdminUserSort.NameAscending => matches.OrderBy(user => user.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(user => user.Id),
            AdminUserSort.NameDescending => matches.OrderByDescending(user => user.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(user => user.Id),
            _ => matches.OrderByDescending(user => user.CreatedAtUtc).ThenBy(user => user.Id)
        };
        var all = matches.ToArray();
        return Task.FromResult(new UserAccessPage(all.Skip(query.Skip).Take(query.PageSize).ToArray(), all.Length));
    }

    public Task<int> CountActiveUsersWithRoleAsync(string roleCode, CancellationToken cancellationToken) =>
        Task.FromResult(users.Values.Count(user => user.IsActive && RoleCodesOf(user.Id).Contains(roleCode)));

    public Task StageRoleAssignmentAsync(Guid userId, Role role, DateTimeOffset assignedAt, CancellationToken cancellationToken)
    {
        roles.TryAdd(role.Code, role);
        userRoles[(userId, role.Id)] = new UserRole { UserId = userId, RoleId = role.Id, AssignedAt = assignedAt };
        return Task.CompletedTask;
    }

    public Task StageRoleRemovalAsync(Guid userId, Role role, CancellationToken cancellationToken)
    {
        userRoles.TryRemove((userId, role.Id), out _);
        return Task.CompletedTask;
    }

    public void Dispose() => roleLock.Dispose();

    private UserAccessSnapshot Snapshot(User user) =>
        new(user.Id, user.DisplayName, user.Phone.Normalized, user.IsActive, user.CreatedAt, RoleCodesOf(user.Id));

    private string[] RoleCodesOf(Guid userId) =>
        userRoles.Values.Where(x => x.UserId == userId)
            .Select(x => roles.Values.FirstOrDefault(r => r.Id == x.RoleId)?.Code)
            .OfType<string>().ToArray();

    private sealed class Release(SemaphoreSlim semaphore) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            semaphore.Release();
            return ValueTask.CompletedTask;
        }
    }
}
