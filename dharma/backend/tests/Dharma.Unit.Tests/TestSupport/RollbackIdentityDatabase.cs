using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Unit.Tests.TestSupport;

/// <summary>
/// Identity store, audit sink and transaction boundary that behave like the database: challenges are
/// stored as copies, and every write made inside a transaction whose action throws is discarded.
/// </summary>
internal sealed class RollbackIdentityDatabase : IIdentityStore, IAuditPublisher, ITransactionBoundary
{
    private Dictionary<Guid, OtpChallenge> challenges = [];
    private Dictionary<Guid, User> users = [];
    private Dictionary<Guid, Session> sessions = [];
    private Dictionary<Guid, AuthAuditEvent> audits = [];
    private Dictionary<Guid, Role> roles = [];
    private HashSet<(Guid UserId, Guid RoleId)> userRoles = [];
    private Dictionary<string, RefreshTokenNode> tokens = new(StringComparer.Ordinal);
    private HashSet<Guid> profiles = [];

    public bool FailAuditWrites { get; set; }
    public IReadOnlyCollection<AuthAuditEvent> Audits => audits.Values;
    public IReadOnlyCollection<User> Users => users.Values;
    public int UserCount => users.Count;
    public int SessionCount => sessions.Count;
    public int ProfileCount => profiles.Count;
    public OtpChallenge Challenge(Guid id) => Copy(challenges[id]);
    public IReadOnlyList<string> RoleCodesOf(Guid userId) =>
        userRoles.Where(x => x.UserId == userId).Select(x => roles[x.RoleId].Code).Order(StringComparer.Ordinal).ToArray();

    /// <summary>Adds a user with the given role codes, creating role rows as needed (test setup).</summary>
    public User SeedUser(string phone, bool isActive = true, params string[] roleCodes)
    {
        var user = new User { Phone = new PhoneNumber(phone), IsActive = isActive, DisplayName = "Seeded" };
        users[user.Id] = user;
        foreach (var code in roleCodes) GrantRole(user.Id, code);
        return user;
    }

    public void GrantRole(Guid userId, string code)
    {
        var role = roles.Values.FirstOrDefault(r => r.Code == code) ?? new Role(Guid.NewGuid(), code);
        roles[role.Id] = role;
        userRoles.Add((userId, role.Id));
    }

    public void RevokeRole(Guid userId, string code) => userRoles.RemoveWhere(x => x.UserId == userId && roles[x.RoleId].Code == code);

    public async Task ExecuteAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default)
    {
        var snapshot = (new Dictionary<Guid, OtpChallenge>(challenges), new Dictionary<Guid, User>(users),
            new Dictionary<Guid, Session>(sessions), new Dictionary<Guid, AuthAuditEvent>(audits),
            new Dictionary<Guid, Role>(roles), new HashSet<(Guid, Guid)>(userRoles),
            new Dictionary<string, RefreshTokenNode>(tokens, StringComparer.Ordinal), new HashSet<Guid>(profiles));
        try { await action(cancellationToken); }
        catch
        {
            (challenges, users, sessions, audits, roles, userRoles, tokens, profiles) = snapshot;
            throw;
        }
    }

    public Task PublishAsync(AuthAuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        if (FailAuditWrites) throw new InvalidOperationException("Audit write failed.");
        audits[auditEvent.Id] = auditEvent;
        return Task.CompletedTask;
    }

    public Task<OtpChallenge?> GetChallengeAsync(Guid challengeId, CancellationToken cancellationToken) =>
        Task.FromResult(challenges.TryGetValue(challengeId, out var challenge) ? Copy(challenge) : null);
    public Task<OtpChallenge?> GetLatestChallengeAsync(string phone, CancellationToken cancellationToken) =>
        Task.FromResult(challenges.Values.Where(x => x.Phone.Normalized == phone).OrderByDescending(x => x.CreatedAt).Select(Copy).FirstOrDefault());
    public Task SaveChallengeAsync(OtpChallenge challenge, CancellationToken cancellationToken) { challenges[challenge.Id] = Copy(challenge); return Task.CompletedTask; }
    public Task<User?> GetUserByPhoneAsync(string phone, CancellationToken cancellationToken) => Task.FromResult(users.Values.FirstOrDefault(x => x.Phone.Normalized == phone));
    public Task<User?> GetUserAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult(users.GetValueOrDefault(userId));
    public Task SaveUserAsync(User user, CancellationToken cancellationToken) { users[user.Id] = user; return Task.CompletedTask; }
    public Task SaveCustomerProfileAsync(CustomerProfile profile, CancellationToken cancellationToken) { profiles.Add(profile.UserId); return Task.CompletedTask; }
    public Task<CustomerProfile?> GetCustomerProfileAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(profiles.Contains(userId) ? new CustomerProfile { UserId = userId } : null);
    public Task SaveSessionAsync(Session session, CancellationToken cancellationToken) { sessions[session.Id] = session; return Task.CompletedTask; }
    public Task<Session?> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken) => Task.FromResult(sessions.GetValueOrDefault(sessionId));
    public Task<IReadOnlyList<Session>> GetSessionsAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Session>>(sessions.Values.Where(x => x.UserId == userId).ToArray());
    public Task SaveRefreshTokenAsync(RefreshTokenNode token, CancellationToken cancellationToken) { tokens[token.TokenHash] = token; return Task.CompletedTask; }
    public Task<RefreshTokenNode?> GetRefreshTokenAsync(string hash, CancellationToken cancellationToken) => Task.FromResult(tokens.GetValueOrDefault(hash));
    public Task<IReadOnlyList<RefreshTokenNode>> GetFamilyTokensAsync(Guid familyId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<RefreshTokenNode>>(tokens.Values.Where(x => x.FamilyId == familyId).ToArray());
    public Task SaveRoleAsync(Role role, CancellationToken cancellationToken) { roles.TryAdd(role.Id, role); return Task.CompletedTask; }
    public Task<Role?> GetRoleByCodeAsync(string code, CancellationToken cancellationToken) => Task.FromResult(roles.Values.FirstOrDefault(r => r.Code == code));
    public Task SaveUserRoleAsync(UserRole userRole, CancellationToken cancellationToken) { userRoles.Add((userRole.UserId, userRole.RoleId)); return Task.CompletedTask; }
    public Task<IReadOnlyList<Role>> GetUserRolesAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Role>>(userRoles.Where(x => x.UserId == userId).Select(x => roles[x.RoleId]).ToArray());
    public Task<bool> AnyUserHasRoleAsync(string roleCode, CancellationToken cancellationToken) =>
        Task.FromResult(userRoles.Any(x => roles[x.RoleId].Code == roleCode));
    public Task SaveAuthAuditEventAsync(AuthAuditEvent auditEvent, CancellationToken cancellationToken) => PublishAsync(auditEvent, cancellationToken);

    private static OtpChallenge Copy(OtpChallenge source)
    {
        var copy = new OtpChallenge
        {
            Id = source.Id,
            Phone = source.Phone,
            CodeHash = source.CodeHash,
            ExpiresAt = source.ExpiresAt,
            ResendAvailableAt = source.ResendAvailableAt,
            CreatedAt = source.CreatedAt
        };
        copy.Restore(source.State, source.AttemptCount, source.ConsumedAt);
        return copy;
    }
}

/// <summary>Records every code it is asked to send, per phone.</summary>
internal sealed class CapturingOtpProvider : IOtpProvider
{
    private readonly Dictionary<string, string> sent = new(StringComparer.Ordinal);

    public int SendCount { get; private set; }
    public string Otp { get; private set; } = string.Empty;
    public string? OtpFor(string phone) => sent.GetValueOrDefault(phone);

    public Task<OtpDeliveryResult> SendAsync(string normalizedPhone, string otp, CancellationToken cancellationToken = default)
    {
        SendCount++;
        Otp = otp;
        sent[normalizedPhone] = otp;
        return Task.FromResult(new OtpDeliveryResult(true));
    }
}

/// <summary>A distributed lock that can be made to report "already held".</summary>
internal sealed class ControllableLock : IDistributedLock
{
    public bool Unavailable { get; set; }

    public Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan expiry, CancellationToken cancellationToken = default) =>
        Task.FromResult<IAsyncDisposable?>(Unavailable ? null : new Lease());

    private sealed class Lease : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
