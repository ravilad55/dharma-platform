using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Identity.Infrastructure;
using Dharma.Unit.Tests.TestSupport;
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
        public required RollbackIdentityDatabase Database { get; init; }
        public required Guid ChallengeId { get; init; }
        public required string Otp { get; init; }
        public string WrongOtp => Otp == "000000" ? "111111" : "000000";

        public static async Task<Context> CreateAsync()
        {
            var database = new RollbackIdentityDatabase();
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
}
