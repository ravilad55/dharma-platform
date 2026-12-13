using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Identity.Infrastructure;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.Options;

namespace Dharma.Unit.Tests;

/// <summary>
/// Verifies what survives the transaction in OTP verification. The store below behaves like the
/// database: it saves copies, and discards every write made in a transaction whose action throws.
/// </summary>
public sealed class OtpVerificationPersistenceTests
{
    private const string Phone = "+919876543210";
    private const string Device = "device";

    [Fact]
    public async Task FailedAttempts_ArePersistedWithAuditRecords()
    {
        var context = await Context.CreateAsync();

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var exception = await context.VerifyFailsAsync(context.WrongOtp);

            Assert.Equal("otp_invalid", exception.Code);
            Assert.Equal(attempt, context.Database.Challenge(context.ChallengeId).AttemptCount);
            Assert.Equal(attempt, context.Database.Audits.Count(x => x.EventType == "OtpVerificationFailed" && x.Outcome == "InvalidCode"));
        }
    }

    [Fact]
    public async Task FifthFailedAttempt_LocksChallenge_AndCorrectOtpIsThenRejected()
    {
        var context = await Context.CreateAsync();

        for (var attempt = 1; attempt <= 4; attempt++)
            Assert.Equal("otp_invalid", (await context.VerifyFailsAsync(context.WrongOtp)).Code);

        var fifth = await context.VerifyFailsAsync(context.WrongOtp);
        Assert.Equal("otp_attempts_exceeded", fifth.Code);
        Assert.Equal(429, fifth.StatusCode);
        Assert.Equal(OtpChallengeState.Locked, context.Database.Challenge(context.ChallengeId).State);
        Assert.Single(context.Database.Audits, x => x.Outcome == "Locked");

        var correct = await context.VerifyFailsAsync(context.Otp);
        Assert.Equal("otp_attempts_exceeded", correct.Code);
        Assert.Equal(429, correct.StatusCode);
        Assert.Single(context.Database.Audits, x => x.Outcome == "otp_attempts_exceeded");
        Assert.Equal(0, context.Database.UserCount);
        Assert.Equal(0, context.Database.SessionCount);
    }

    [Fact]
    public async Task UnknownChallenge_PersistsAuditRecord()
    {
        var context = await Context.CreateAsync();

        var exception = await Assert.ThrowsAsync<AuthException>(() =>
            context.Service.VerifyOtpAsync(new VerifyOtpRequest(Guid.NewGuid(), Phone, context.Otp, Device, null), null));

        Assert.Equal("otp_invalid", exception.Code);
        Assert.Single(context.Database.Audits, x => x.Outcome == "InvalidChallenge");
    }

    [Fact]
    public async Task CorrectOtp_PersistsUserSessionAndAudit()
    {
        var context = await Context.CreateAsync();
        await context.VerifyFailsAsync(context.WrongOtp);

        var session = await context.Service.VerifyOtpAsync(new VerifyOtpRequest(context.ChallengeId, Phone, context.Otp, Device, "Ravi"), null);

        Assert.Equal("Ravi", session.User.DisplayName);
        Assert.Equal(OtpChallengeState.Verified, context.Database.Challenge(context.ChallengeId).State);
        Assert.Equal(1, context.Database.UserCount);
        Assert.Equal(1, context.Database.SessionCount);
        Assert.Single(context.Database.Audits, x => x.EventType == "UserRegistered");
    }

    [Fact]
    public async Task AuditFailure_RollsBackTheAttemptCount()
    {
        var context = await Context.CreateAsync();
        context.Database.FailAuditWrites = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            context.Service.VerifyOtpAsync(new VerifyOtpRequest(context.ChallengeId, Phone, context.WrongOtp, Device, null), null));

        Assert.Equal(0, context.Database.Challenge(context.ChallengeId).AttemptCount);
    }

    private sealed class Context
    {
        public required AuthService Service { get; init; }
        public required RollbackDatabase Database { get; init; }
        public required Guid ChallengeId { get; init; }
        public required string Otp { get; init; }
        public string WrongOtp => Otp == "000000" ? "111111" : "000000";

        public static async Task<Context> CreateAsync()
        {
            var database = new RollbackDatabase();
            var provider = new CapturingOtpProvider();
            var policy = new AuthPolicyOptions { SigningKey = "test-key-test-key-test-key-test-key!" };
            var service = new AuthService(database, provider, new JwtTokenService(Options.Create(policy)), database, policy,
                new FakeTimeProvider(), new NoOpDistributedLock(), new NoOpAuthRateLimiter(), database);
            var challenge = await service.RequestOtpAsync(new OtpRequest(Phone, Device), null);
            return new Context { Service = service, Database = database, ChallengeId = challenge.ChallengeId, Otp = provider.Otp };
        }

        public Task<AuthException> VerifyFailsAsync(string otp) => Assert.ThrowsAsync<AuthException>(() =>
            Service.VerifyOtpAsync(new VerifyOtpRequest(ChallengeId, Phone, otp, Device, null), null));
    }

    private sealed class CapturingOtpProvider : IOtpProvider
    {
        public string Otp { get; private set; } = string.Empty;

        public Task<OtpDeliveryResult> SendAsync(string normalizedPhone, string otp, CancellationToken cancellationToken = default)
        {
            Otp = otp;
            return Task.FromResult(new OtpDeliveryResult(true));
        }
    }

    private sealed class RollbackDatabase : IIdentityStore, IAuditPublisher, ITransactionBoundary
    {
        private Dictionary<Guid, OtpChallenge> challenges = [];
        private Dictionary<Guid, User> users = [];
        private Dictionary<Guid, Session> sessions = [];
        private Dictionary<Guid, AuthAuditEvent> audits = [];

        public bool FailAuditWrites { get; set; }
        public IReadOnlyCollection<AuthAuditEvent> Audits => audits.Values;
        public int UserCount => users.Count;
        public int SessionCount => sessions.Count;
        public OtpChallenge Challenge(Guid id) => Copy(challenges[id]);

        public async Task ExecuteAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default)
        {
            var snapshot = (new Dictionary<Guid, OtpChallenge>(challenges), new Dictionary<Guid, User>(users),
                new Dictionary<Guid, Session>(sessions), new Dictionary<Guid, AuthAuditEvent>(audits));
            try { await action(cancellationToken); }
            catch
            {
                (challenges, users, sessions, audits) = snapshot;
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
        public Task SaveCustomerProfileAsync(CustomerProfile profile, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<CustomerProfile?> GetCustomerProfileAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<CustomerProfile?>(null);
        public Task SaveSessionAsync(Session session, CancellationToken cancellationToken) { sessions[session.Id] = session; return Task.CompletedTask; }
        public Task<Session?> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken) => Task.FromResult(sessions.GetValueOrDefault(sessionId));
        public Task<IReadOnlyList<Session>> GetSessionsAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Session>>(sessions.Values.Where(x => x.UserId == userId).ToArray());
        public Task SaveRefreshTokenAsync(RefreshTokenNode token, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<RefreshTokenNode?> GetRefreshTokenAsync(string hash, CancellationToken cancellationToken) => Task.FromResult<RefreshTokenNode?>(null);
        public Task<IReadOnlyList<RefreshTokenNode>> GetFamilyTokensAsync(Guid familyId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<RefreshTokenNode>>([]);
        public Task SaveRoleAsync(Role role, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<Role?> GetRoleByCodeAsync(string code, CancellationToken cancellationToken) => Task.FromResult<Role?>(null);
        public Task SaveUserRoleAsync(UserRole userRole, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<Role>> GetUserRolesAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Role>>([]);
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
}
