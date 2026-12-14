using Dharma.Identity.Application;
using Dharma.SharedKernel.Abstractions;
using Dharma.Unit.Tests.TestSupport;

namespace Dharma.Unit.Tests;

/// <summary>
/// Refresh fails safe when the distributed lock is unavailable: neither a lock-store error (for
/// example a Redis timeout) nor a lock held by another request consumes or revokes the token, so the
/// client can retry. This is the failure mode suspected behind the intermittent
/// ConcurrentRefreshTests result in which neither of two simultaneous refreshes succeeded.
/// </summary>
public sealed class RefreshLockFailureTests
{
    private const string Phone = "+919820000001";
    private const string Device = "device";

    private readonly RollbackIdentityDatabase database = new();
    private readonly CapturingOtpProvider provider = new();

    private async Task<string> SignInAsync()
    {
        var service = AuthServices.Create(database, provider, AuthClient.Customer);
        var challenge = await service.RequestOtpAsync(new OtpRequest(Phone, Device), null);
        var session = await service.VerifyOtpAsync(new VerifyOtpRequest(challenge.ChallengeId, Phone, provider.Otp, Device, null), null);
        return session.RefreshToken;
    }

    [Fact]
    public async Task LockStoreFailure_LeavesTheTokenUsable()
    {
        var refreshToken = await SignInAsync();
        var failing = AuthServices.Create(database, provider, AuthClient.Customer, distributedLock: new ThrowingLock());

        await Assert.ThrowsAsync<TimeoutException>(() => failing.RefreshAsync(new RefreshRequest(refreshToken, Device)));

        var working = AuthServices.Create(database, provider, AuthClient.Customer);
        var renewed = await working.RefreshAsync(new RefreshRequest(refreshToken, Device));
        Assert.NotEqual(refreshToken, renewed.RefreshToken);
        Assert.DoesNotContain(database.Audits, a => a.EventType == "RefreshReuseDetected");
    }

    [Fact]
    public async Task LockHeldElsewhere_Returns409_AndLeavesTheTokenUsable()
    {
        var refreshToken = await SignInAsync();
        var busy = AuthServices.Create(database, provider, AuthClient.Customer, distributedLock: new ControllableLock { Unavailable = true });

        var error = await Assert.ThrowsAsync<AuthException>(() => busy.RefreshAsync(new RefreshRequest(refreshToken, Device)));
        Assert.Equal(("refresh_concurrent", 409), (error.Code, error.StatusCode));

        var working = AuthServices.Create(database, provider, AuthClient.Customer);
        var renewed = await working.RefreshAsync(new RefreshRequest(refreshToken, Device));
        Assert.NotEqual(refreshToken, renewed.RefreshToken);
    }

    private sealed class ThrowingLock : IDistributedLock
    {
        public Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan expiry, CancellationToken cancellationToken = default) =>
            throw new TimeoutException("Simulated lock-store timeout.");
    }
}
