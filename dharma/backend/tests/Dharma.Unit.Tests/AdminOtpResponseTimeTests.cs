using System.Diagnostics;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Unit.Tests.TestSupport;
using Microsoft.Extensions.Logging;

namespace Dharma.Unit.Tests;

/// <summary>
/// Admin OTP requests take at least the configured minimum response time, whether or not the phone
/// is eligible. Provider failures are contained and audited without revealing eligibility. These tests
/// use the real system clock: the minimum is a wall-clock guarantee.
/// </summary>
public sealed class AdminOtpResponseTimeTests
{
    private static readonly TimeSpan Minimum = TimeSpan.FromMilliseconds(400);
    private const string Device = "device";
    private const string AdminPhone = "+919810000001";
    private const string ShopPhone = "+919810000002";
    private const string CustomerPhone = "+919810000003";
    private const string InactiveAdminPhone = "+919810000004";
    private const string UnknownPhone = "+919810000099";

    private readonly RollbackIdentityDatabase database = new();
    private readonly ScriptedOtpProvider provider = new();
    private readonly CapturingLogger logger = new();

    public AdminOtpResponseTimeTests()
    {
        database.SeedUser(AdminPhone, true, RoleCodes.Admin);
        database.SeedUser(ShopPhone, true, RoleCodes.PoojaShop);
        database.SeedUser(CustomerPhone, true, RoleCodes.Customer);
        database.SeedUser(InactiveAdminPhone, false, RoleCodes.Admin);
    }

    private AuthService AdminService(TimeSpan? minimum = null) =>
        AuthServices.Create(database, provider, AuthClient.Admin, minimum ?? Minimum, logger);

    // 1. Eligible account receives an OTP, and the response respects the minimum duration.
    [Theory]
    [InlineData(AdminPhone)]
    [InlineData(ShopPhone)]
    public async Task EligibleAccount_ReceivesOtp_AndResponseTakesAtLeastTheMinimum(string phone)
    {
        var (result, elapsed) = await TimeAsync(() => AdminService().RequestAdminOtpAsync(new OtpRequest(phone, Device), null));

        Assert.True(elapsed >= Minimum, $"Took {elapsed.TotalMilliseconds} ms; minimum is {Minimum.TotalMilliseconds} ms.");
        Assert.Equal(1, provider.SendCount);
        Assert.Equal(phone, provider.LastPhone);
        Assert.NotEqual(Guid.Empty, result.ChallengeId);
        Assert.Single(database.Audits, a => a.EventType == "AdminOtpRequested" && a.Outcome == "Accepted");
    }

    // 2, 3, 4. Ineligible, unknown and inactive phones receive no OTP, create no account, and take the same minimum.
    [Theory]
    [InlineData(CustomerPhone, "NoPortalRole")]
    [InlineData(UnknownPhone, "UnknownUser")]
    [InlineData(InactiveAdminPhone, "InactiveUser")]
    public async Task IneligiblePhone_ReceivesNoOtp_CreatesNoAccount_AndTakesAtLeastTheMinimum(string phone, string reason)
    {
        var usersBefore = database.UserCount;

        var (result, elapsed) = await TimeAsync(() => AdminService().RequestAdminOtpAsync(new OtpRequest(phone, Device), null));

        Assert.True(elapsed >= Minimum, $"Took {elapsed.TotalMilliseconds} ms; minimum is {Minimum.TotalMilliseconds} ms.");
        Assert.Equal(0, provider.SendCount);
        Assert.Equal(usersBefore, database.UserCount);
        Assert.NotEqual(Guid.Empty, result.ChallengeId);
        Assert.Single(database.Audits, a => a.EventType == "AdminOtpRequested" && a.Outcome == "Suppressed" && a.Reason == reason);
    }

    [Fact]
    public async Task UnknownPhone_CreatesNoUserProfileOrRole_EvenAfterVerificationAttempts()
    {
        var service = AdminService(TimeSpan.Zero);
        var challenge = await service.RequestAdminOtpAsync(new OtpRequest(UnknownPhone, Device), null);

        var error = await Assert.ThrowsAsync<AuthException>(() =>
            service.VerifyAdminOtpAsync(new VerifyOtpRequest(challenge.ChallengeId, UnknownPhone, "123456", Device, null), null));

        Assert.Equal("otp_invalid", error.Code);
        Assert.DoesNotContain(database.Users, u => u.Phone.Normalized == UnknownPhone);
        Assert.Equal(0, database.ProfileCount);
        Assert.Equal(0, provider.SendCount);
    }

    [Fact]
    public async Task EligibleAndIneligibleResponses_HaveTheSameShapeAndTimingFloor()
    {
        var service = AdminService();

        var (eligible, eligibleTime) = await TimeAsync(() => service.RequestAdminOtpAsync(new OtpRequest(AdminPhone, Device), null));
        var (ineligible, ineligibleTime) = await TimeAsync(() => service.RequestAdminOtpAsync(new OtpRequest(CustomerPhone, Device), null));

        Assert.True(eligibleTime >= Minimum && ineligibleTime >= Minimum);
        Assert.Equal(eligible.ExpiresAtUtc, ineligible.ExpiresAtUtc);
        Assert.Equal(eligible.ResendAvailableAtUtc, ineligible.ResendAvailableAtUtc);
        Assert.Equal(eligible.MaskedPhone.Length, ineligible.MaskedPhone.Length);
    }

    // 5. Provider failure does not expose account eligibility.
    [Theory]
    [InlineData(ScriptedOtpProvider.Behaviour.Reject, "ProviderRejected")]
    [InlineData(ScriptedOtpProvider.Behaviour.Throw, "ProviderException:HttpRequestException")]
    public async Task ProviderFailure_LooksLikeAnyOtherRequest_AndIsAuditedWithoutSecrets(ScriptedOtpProvider.Behaviour behaviour, string reason)
    {
        provider.Mode = behaviour;
        var service = AdminService();

        var (failed, failedTime) = await TimeAsync(() => service.RequestAdminOtpAsync(new OtpRequest(AdminPhone, Device), null));
        var (decoy, decoyTime) = await TimeAsync(() => service.RequestAdminOtpAsync(new OtpRequest(UnknownPhone, Device), null));

        // Same result shape and timing floor as a phone that never reaches the provider.
        Assert.True(failedTime >= Minimum && decoyTime >= Minimum);
        Assert.Equal(decoy.ExpiresAtUtc, failed.ExpiresAtUtc);
        Assert.Equal(decoy.ResendAvailableAtUtc, failed.ResendAvailableAtUtc);

        // The challenge stays current like a decoy, so verification fails identically.
        Assert.Equal(database.Challenge(decoy.ChallengeId).State, database.Challenge(failed.ChallengeId).State);
        var failedVerify = await Assert.ThrowsAsync<AuthException>(() =>
            service.VerifyAdminOtpAsync(new VerifyOtpRequest(failed.ChallengeId, AdminPhone, "000000", Device, null), null));
        var decoyVerify = await Assert.ThrowsAsync<AuthException>(() =>
            service.VerifyAdminOtpAsync(new VerifyOtpRequest(decoy.ChallengeId, UnknownPhone, "000000", Device, null), null));
        Assert.Equal((decoyVerify.Code, decoyVerify.StatusCode), (failedVerify.Code, failedVerify.StatusCode));

        // Recorded internally, without the code, the phone number or the provider's message.
        var audit = Assert.Single(database.Audits, a => a.EventType == "AdminOtpDeliveryFailed");
        Assert.Equal((failed.ChallengeId, "Failed", reason), (audit.ChallengeId!.Value, audit.Outcome, audit.Reason));
        var logged = Assert.Single(logger.Entries, e => e.EventId.Name == "AdminOtpDeliveryFailed");
        Assert.Equal(LogLevel.Warning, logged.Level);
        Assert.Null(logged.Exception);
        foreach (var text in logger.Entries.Select(e => e.Message).Concat(database.Audits.Select(a => $"{a.Reason} {a.SafeMetadata}")))
        {
            Assert.DoesNotContain(provider.LastOtp!, text, StringComparison.Ordinal);
            Assert.DoesNotContain(AdminPhone, text, StringComparison.Ordinal);
            Assert.DoesNotContain(ScriptedOtpProvider.SecretMessage, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ErrorResponses_AlsoTakeAtLeastTheMinimum()
    {
        var (error, elapsed) = await TimeAsync(async () =>
            await Assert.ThrowsAsync<AuthException>(() => AdminService().RequestAdminOtpAsync(new OtpRequest("not-a-phone", Device), null)));

        Assert.Equal(422, error.StatusCode);
        Assert.True(elapsed >= Minimum, $"Took {elapsed.TotalMilliseconds} ms.");
    }

    [Fact]
    public async Task RateLimitAndCooldown_AreUnchanged_AndAlsoPadded()
    {
        var service = AdminService();
        await service.RequestAdminOtpAsync(new OtpRequest(AdminPhone, Device), null);

        var (error, elapsed) = await TimeAsync(async () =>
            await Assert.ThrowsAsync<AuthException>(() => service.RequestAdminOtpAsync(new OtpRequest(AdminPhone, Device), null)));

        Assert.Equal(("rate_limited", 429), (error.Code, error.StatusCode));
        Assert.True(error.RetryAfter > TimeSpan.Zero);
        Assert.True(elapsed >= Minimum);
        Assert.Equal(1, provider.SendCount);
    }

    // 6. Cancellation is handled correctly.
    [Fact]
    public async Task CancellationDuringTheMinimumWait_StopsWaitingAndPropagates()
    {
        var service = AdminService(TimeSpan.FromSeconds(10));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var stopwatch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RequestAdminOtpAsync(new OtpRequest(UnknownPhone, Device), null, cancellation.Token));

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"Cancellation took {stopwatch.Elapsed.TotalMilliseconds} ms.");
        Assert.Equal(0, provider.SendCount);
    }

    [Fact]
    public async Task CancellationDuringDelivery_PropagatesWithoutBeingTreatedAsAProviderFailure()
    {
        provider.Mode = ScriptedOtpProvider.Behaviour.WaitForCancellation;
        var service = AdminService(TimeSpan.FromSeconds(10));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var stopwatch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RequestAdminOtpAsync(new OtpRequest(AdminPhone, Device), null, cancellation.Token));

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.DoesNotContain(database.Audits, a => a.EventType == "AdminOtpDeliveryFailed");
        Assert.DoesNotContain(logger.Entries, e => e.EventId.Name == "AdminOtpDeliveryFailed");
    }

    [Fact]
    public async Task AlreadyCancelledRequest_DoesNotReturnASuccessResponse()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AdminService().RequestAdminOtpAsync(new OtpRequest(UnknownPhone, Device), null, cancellation.Token));
    }

    [Fact]
    public async Task ExceedingTheMinimum_IsLoggedWithoutAccountDetails()
    {
        provider.Delay = TimeSpan.FromMilliseconds(150);

        await AdminService(TimeSpan.FromMilliseconds(1)).RequestAdminOtpAsync(new OtpRequest(AdminPhone, Device), null);

        var entry = Assert.Single(logger.Entries, e => e.EventId.Name == "AdminOtpMinimumResponseTimeExceeded");
        Assert.DoesNotContain(AdminPhone, entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CustomerRequests_AreNotPadded_AndProviderFailureStillReturns503()
    {
        provider.Mode = ScriptedOtpProvider.Behaviour.Reject;
        var customerService = AuthServices.Create(database, provider, AuthClient.Customer, TimeSpan.FromSeconds(5), logger);

        var (error, elapsed) = await TimeAsync(async () =>
            await Assert.ThrowsAsync<AuthException>(() => customerService.RequestOtpAsync(new OtpRequest(CustomerPhone, Device), null)));

        Assert.Equal(("otp_provider_unavailable", 503), (error.Code, error.StatusCode));
        Assert.True(elapsed < TimeSpan.FromSeconds(2), $"Customer request took {elapsed.TotalMilliseconds} ms.");
        Assert.DoesNotContain(database.Audits, a => a.EventType == "AdminOtpDeliveryFailed");
    }

    private static async Task<(T Result, TimeSpan Elapsed)> TimeAsync<T>(Func<Task<T>> action)
    {
        var stopwatch = Stopwatch.StartNew();
        var result = await action();
        return (result, stopwatch.Elapsed);
    }
}

public sealed class ScriptedOtpProvider : IOtpProvider
{
    public const string SecretMessage = "provider said: secret-diagnostic";

    public enum Behaviour
    {
        Accept,
        Reject,
        Throw,
        WaitForCancellation
    }

    public Behaviour Mode { get; set; } = Behaviour.Accept;
    public TimeSpan Delay { get; set; } = TimeSpan.Zero;
    public int SendCount { get; private set; }
    public string? LastPhone { get; private set; }
    public string? LastOtp { get; private set; }

    public async Task<OtpDeliveryResult> SendAsync(string normalizedPhone, string otp, CancellationToken cancellationToken = default)
    {
        SendCount++;
        LastPhone = normalizedPhone;
        LastOtp = otp;
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
        return Mode switch
        {
            Behaviour.Accept => new OtpDeliveryResult(true, "test"),
            Behaviour.Reject => new OtpDeliveryResult(false),
            // A provider error whose message contains the phone, the code and a diagnostic: none may be recorded.
            Behaviour.Throw => throw new HttpRequestException($"{SecretMessage} {normalizedPhone} {otp}"),
            _ => await WaitForeverAsync(cancellationToken)
        };
    }

    private static async Task<OtpDeliveryResult> WaitForeverAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        throw new InvalidOperationException("Unreachable.");
    }
}

internal sealed class CapturingLogger : ILogger<AuthService>
{
    public sealed record Entry(LogLevel Level, EventId EventId, string Message, Exception? Exception);

    private readonly List<Entry> entries = [];

    public IReadOnlyList<Entry> Entries
    {
        get { lock (entries) return entries.ToArray(); }
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (entries) entries.Add(new Entry(logLevel, eventId, formatter(state, exception), exception));
    }
}
