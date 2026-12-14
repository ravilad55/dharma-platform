using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Infrastructure.Persistence;
using Dharma.Identity.Application;
using Dharma.Identity.Infrastructure;
using Dharma.Infrastructure.Redis;
using Dharma.SharedKernel.Abstractions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace Dharma.Integration.Tests;

public sealed class CapturingOtpProvider : IOtpProvider
{
    private readonly ConcurrentDictionary<string, string> _otps = new();

    public Task<OtpDeliveryResult> SendAsync(string normalizedPhone, string otp, CancellationToken cancellationToken = default)
    {
        _otps[normalizedPhone] = otp;
        return Task.FromResult(new OtpDeliveryResult(true, "test-provider"));
    }

    public bool TryGetOtp(string normalizedPhone, out string? otp) => _otps.TryGetValue(normalizedPhone, out otp);
}

public sealed class RedisMySqlWebApplicationFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly CapturingOtpProvider _otpProvider = new();

    /// <summary>
    /// The real Redis lock, wrapped so concurrency tests can force a genuine overlap. See
    /// <see cref="ContentionGateLock"/>.
    /// </summary>
    public ContentionGateLock LockGate { get; private set; } = null!;
    private readonly string _databaseName = $"dharma_it_customer_{Guid.NewGuid():N}";

    // Only the isolated test stack (docker-compose.test.yml) is accepted; see IsolatedTestInfrastructure.
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var (mySql, redis) = Dharma.Tests.Isolation.IsolatedTestInfrastructure.Resolve(_databaseName);
        builder.UseEnvironment("Test");
        builder.UseSetting("ConnectionStrings:Default", mySql);
        builder.UseSetting("Redis:ConnectionString", redis);
        // Known key so tests can mint tokens for crafted user/session combinations.
        builder.UseSetting("Authentication:SigningKey", SigningKey);
    }

    public const string SigningKey = "isolated-mysql-tests-signing-key-0123456789";

    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<IOtpProvider>(_otpProvider);
            services.AddSingleton<IAuthRateLimiter, NoOpAuthRateLimiter>();
            services.AddSingleton<IDistributedLock>(sp =>
                LockGate = new ContentionGateLock(new RedisDistributedLock(sp.GetRequiredService<IConnectionMultiplexer>())));
        });
        return base.CreateHost(builder);
    }

    public bool TryGetOtp(string normalizedPhone, out string? otp) => _otpProvider.TryGetOtp(normalizedPhone, out otp);

    public async Task InitializeAsync()
    {
        _ = CreateClient();
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        if (dbContext.Database.GetDbConnection().Database != _databaseName)
            throw new InvalidOperationException("Refusing to delete a database that this test run did not name.");
        await dbContext.Database.EnsureDeletedAsync();
        await dbContext.Database.MigrateAsync();
    }

    // Each fixture names its own database, so drop it afterwards to keep the isolated server clean.
    async Task IAsyncLifetime.DisposeAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        if (dbContext.Database.GetDbConnection().Database == _databaseName)
            await dbContext.Database.EnsureDeletedAsync();
    }
}

public sealed class ConcurrentRefreshTests(RedisMySqlWebApplicationFactory factory) : IClassFixture<RedisMySqlWebApplicationFactory>
{
    private readonly HttpClient client = factory.CreateClient();
    private readonly RedisMySqlWebApplicationFactory webFactory = factory;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task SingleRefresh_ThenReuse_Works()
    {
        var phone = "+919876543220";
        var deviceId = "single-refresh-device";

        var requestResponse = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = deviceId });
        Assert.Equal(HttpStatusCode.Accepted, requestResponse.StatusCode);
        var requestBody = await requestResponse.Content.ReadFromJsonAsync<OtpRequestResponse>(JsonOptions);
        Assert.NotNull(requestBody);

        Assert.True(webFactory.TryGetOtp(phone, out var otp));
        Assert.NotNull(otp);

        var verifyResponse = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new
        {
            challengeId = requestBody!.ChallengeId,
            phoneNumber = phone,
            otp = otp,
            deviceId = deviceId
        });
        Assert.Equal(HttpStatusCode.OK, verifyResponse.StatusCode);
        var verifyBody = await verifyResponse.Content.ReadFromJsonAsync<AuthSessionResponse>(JsonOptions);
        Assert.NotNull(verifyBody);
        var refreshToken = verifyBody!.RefreshToken;

        var refreshResponse1 = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = refreshToken, deviceId = deviceId });
        Assert.Equal(HttpStatusCode.OK, refreshResponse1.StatusCode);
        var refreshBody1 = await refreshResponse1.Content.ReadFromJsonAsync<AuthSessionResponse>(JsonOptions);
        Assert.NotNull(refreshBody1);
        var newRefreshToken = refreshBody1!.RefreshToken;
        Assert.False(string.IsNullOrEmpty(newRefreshToken));
        Assert.NotEqual(refreshToken, newRefreshToken);

        var refreshResponse2 = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = newRefreshToken, deviceId = deviceId });
        Assert.Equal(HttpStatusCode.OK, refreshResponse2.StatusCode);
    }

    [Fact]
    public async Task ConcurrentRefresh_WithSameToken_RotatesExactlyOnce_AndPreventsReuse()
    {
        var phone = "+919876543210";
        var deviceId = "concurrent-device";

        var requestResponse = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = deviceId });
        Assert.Equal(HttpStatusCode.Accepted, requestResponse.StatusCode);
        var requestBody = await requestResponse.Content.ReadFromJsonAsync<OtpRequestResponse>(JsonOptions);
        Assert.NotNull(requestBody);

        Assert.True(webFactory.TryGetOtp(phone, out var otp));
        Assert.NotNull(otp);

        var verifyResponse = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new
        {
            challengeId = requestBody!.ChallengeId,
            phoneNumber = phone,
            otp = otp,
            deviceId = deviceId
        });
        Assert.Equal(HttpStatusCode.OK, verifyResponse.StatusCode);
        var verifyBody = await verifyResponse.Content.ReadFromJsonAsync<AuthSessionResponse>(JsonOptions);
        Assert.NotNull(verifyBody);
        var refreshToken = verifyBody!.RefreshToken;
        var sessionId = verifyBody.SessionId;

        var (response1, response2) = await RefreshConcurrentlyAsync(refreshToken, deviceId);

        var succeeded = new[] { response1, response2 }.Count(r => r.StatusCode == HttpStatusCode.OK);
        var failed = new[] { response1, response2 }.Count(r => r.StatusCode == HttpStatusCode.Conflict);

        Assert.True(succeeded == 1 && failed == 1, await DescribeAsync(sessionId, response1, response2));

        var failingResponse = succeeded == 1 ? (response1.StatusCode == HttpStatusCode.Conflict ? response1 : response2) : null;
        Assert.NotNull(failingResponse);
        var failingContent = await failingResponse.Content.ReadAsStringAsync();
        Assert.Contains("refresh_concurrent", failingContent);

        var successResponse = succeeded == 1 ? (response1.StatusCode == HttpStatusCode.OK ? response1 : response2) : null;
        Assert.NotNull(successResponse);
        var successBody = await successResponse.Content.ReadFromJsonAsync<AuthSessionResponse>(JsonOptions);
        Assert.NotNull(successBody);
        var newRefreshToken = successBody!.RefreshToken;
        Assert.False(string.IsNullOrEmpty(newRefreshToken));
        Assert.NotEqual(refreshToken, newRefreshToken);

        await using (var scope = webFactory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
            var session = await dbContext.IdentitySessions.AsNoTracking().SingleAsync(x => x.Id == sessionId);
            var familyTokens = await dbContext.IdentityRefreshTokens.AsNoTracking().Where(x => x.FamilyId == session.FamilyId).ToListAsync();
            var originalHash = HashRefreshToken(refreshToken);
            var successorHash = HashRefreshToken(newRefreshToken);

            Assert.Equal(2, familyTokens.Count);
            Assert.Equal(1, familyTokens.Count(x => x.TokenHash == successorHash));
            Assert.Equal(1, familyTokens.Count(x => x.TokenHash == originalHash && x.ConsumedAt.HasValue));
            Assert.Equal(1, familyTokens.Count(x => x.TokenHash == successorHash && x.ConsumedAt is null && x.RevokedAt is null));
        }

        var reuseResponse = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = refreshToken, deviceId = deviceId });
        Assert.Equal(HttpStatusCode.Unauthorized, reuseResponse.StatusCode);
        var reuseBody = await reuseResponse.Content.ReadAsStringAsync();
        Assert.Contains("refresh_reuse_detected", reuseBody);

        await using (var scope = webFactory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
            var session = await dbContext.IdentitySessions.AsNoTracking().SingleAsync(x => x.Id == sessionId);
            var familyTokens = await dbContext.IdentityRefreshTokens.AsNoTracking().Where(x => x.FamilyId == session.FamilyId).ToListAsync();

            Assert.Equal(Dharma.Identity.Domain.SessionState.SecurityRevoked, session.State);
            Assert.All(familyTokens, token => Assert.NotNull(token.RevokedAt));
        }

        var reuseWithNewResponse = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = newRefreshToken, deviceId = deviceId });
        Assert.Equal(HttpStatusCode.Unauthorized, reuseWithNewResponse.StatusCode);
    }

    [Fact]
    public async Task ConcurrentRefresh_Repeated_RunsSafely()
    {
        for (var iteration = 0; iteration < 3; iteration++)
        {
            var phone = $"+91987654321{iteration}";
            var deviceId = $"concurrent-device-{iteration}";

            var requestResponse = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = deviceId });
            Assert.Equal(HttpStatusCode.Accepted, requestResponse.StatusCode);
            var requestBody = await requestResponse.Content.ReadFromJsonAsync<OtpRequestResponse>(JsonOptions);
            Assert.NotNull(requestBody);

            Assert.True(webFactory.TryGetOtp(phone, out var otp));
            Assert.NotNull(otp);

            var verifyResponse = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new
            {
                challengeId = requestBody!.ChallengeId,
                phoneNumber = phone,
                otp = otp,
                deviceId = deviceId
            });
            Assert.Equal(HttpStatusCode.OK, verifyResponse.StatusCode);
            var verifyBody = await verifyResponse.Content.ReadFromJsonAsync<AuthSessionResponse>(JsonOptions);
            Assert.NotNull(verifyBody);
            var refreshToken = verifyBody!.RefreshToken;

            var (response1, response2) = await RefreshConcurrentlyAsync(refreshToken, deviceId);

            var succeeded = new[] { response1, response2 }.Count(r => r.StatusCode == HttpStatusCode.OK);
            var failed = new[] { response1, response2 }.Count(r => r.StatusCode == HttpStatusCode.Conflict);

            Assert.True(succeeded == 1 && failed == 1, await DescribeAsync(verifyBody.SessionId, response1, response2));
        }
    }

    /// <summary>
    /// Reproduces the intermittent ConcurrentRefresh failure deterministically. Under full-suite load
    /// the second "concurrent" request sometimes reached the lock only after the first had finished
    /// and released it. It then found the token consumed, which is reuse by design: 401
    /// refresh_reuse_detected and the whole family revoked. That gave one 200 and one 401 instead of
    /// one 200 and one 409. The failing runs' SQL logs show these same revocation writes during the
    /// concurrent step.
    /// </summary>
    [Fact]
    public async Task DuplicateRefresh_ArrivingAfterTheFirstCompleted_IsTreatedAsReuse()
    {
        var (refreshToken, sessionId) = await SignInAsync("+919876543230", "sequential-duplicate-device");

        using var first = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken, deviceId = "sequential-duplicate-device" });
        using var second = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken, deviceId = "sequential-duplicate-device" });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
        Assert.Contains("refresh_reuse_detected", await second.Content.ReadAsStringAsync());

        // The pre-gate concurrency assertion would have seen exactly this: one success, zero 409s.
        var conflicts = new[] { first, second }.Count(r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(0, conflicts);

        await using var scope = webFactory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var session = await dbContext.IdentitySessions.AsNoTracking().SingleAsync(x => x.Id == sessionId);
        var family = await dbContext.IdentityRefreshTokens.AsNoTracking().Where(x => x.FamilyId == session.FamilyId).ToListAsync();
        Assert.Equal(2, family.Count);
        Assert.All(family, node => Assert.NotNull(node.RevokedAt));
        Assert.True(await dbContext.AuthAuditEvents.AsNoTracking().AnyAsync(e => e.SessionId == sessionId && e.EventType == "RefreshReuseDetected"));
    }

    /// <summary>
    /// Sends two refreshes with the same token so that they really overlap: the request that wins
    /// the real Redis lock holds it until the other has tried and failed. Without this gate the test
    /// depended on scheduling, and on a loaded machine the second request could arrive after the
    /// first had finished.
    /// </summary>
    private async Task<(HttpResponseMessage First, HttpResponseMessage Second)> RefreshConcurrentlyAsync(string refreshToken, string deviceId)
    {
        webFactory.LockGate.Enabled = true;
        try
        {
            var task1 = client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken, deviceId });
            var task2 = client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken, deviceId });
            await Task.WhenAll(task1, task2);
            return (await task1, await task2);
        }
        finally
        {
            webFactory.LockGate.Enabled = false;
        }
    }

    private async Task<(string RefreshToken, Guid SessionId)> SignInAsync(string phone, string deviceId)
    {
        var requestResponse = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId });
        Assert.Equal(HttpStatusCode.Accepted, requestResponse.StatusCode);
        var requestBody = await requestResponse.Content.ReadFromJsonAsync<OtpRequestResponse>(JsonOptions);
        Assert.True(webFactory.TryGetOtp(phone, out var otp));
        var verifyResponse = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = requestBody!.ChallengeId, phoneNumber = phone, otp, deviceId });
        Assert.Equal(HttpStatusCode.OK, verifyResponse.StatusCode);
        var verifyBody = await verifyResponse.Content.ReadFromJsonAsync<AuthSessionResponse>(JsonOptions);
        return (verifyBody!.RefreshToken, verifyBody.SessionId);
    }

    /// <summary>Failure diagnostics: both responses, the lock contention seen, and the session's audit trail.</summary>
    private async Task<string> DescribeAsync(Guid sessionId, HttpResponseMessage response1, HttpResponseMessage response2)
    {
        await using var scope = webFactory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var audit = await dbContext.AuthAuditEvents.AsNoTracking().Where(e => e.SessionId == sessionId)
            .OrderBy(e => e.OccurredAt).Select(e => e.EventType + "/" + e.Outcome).ToListAsync();
        return $"Expected one 200 and one 409. Got {(int)response1.StatusCode} {await response1.Content.ReadAsStringAsync()} | " +
               $"{(int)response2.StatusCode} {await response2.Content.ReadAsStringAsync()}. " +
               $"Lock gate: {webFactory.LockGate.LastOutcome}. Session audit: [{string.Join(", ", audit)}]";
    }

    private static string HashRefreshToken(string token)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    private sealed record OtpRequestResponse(Guid ChallengeId, string MaskedPhone, DateTimeOffset ExpiresAtUtc, DateTimeOffset ResendAvailableAtUtc);
    private sealed record AuthSessionResponse(Guid SessionId, string AccessToken, DateTimeOffset AccessTokenExpiresAtUtc, string RefreshToken, DateTimeOffset RefreshTokenExpiresAtUtc, string TokenType);
}

/// <summary>
/// Test-only decorator over the real distributed lock. While <see cref="Enabled"/>, the first request
/// to acquire a key starting with <see cref="GatedKeyPrefix"/> (by default <c>auth:refresh:*</c>) holds
/// it until a second request has tried that key and failed, or for at most five seconds. Two requests
/// then genuinely overlap however the machine schedules them (for example when one of them is still
/// opening a database connection for the per-request access check). Every acquisition still goes
/// through Redis.
/// </summary>
public sealed class ContentionGateLock(IDistributedLock inner) : IDistributedLock
{
    private static readonly TimeSpan MaxHold = TimeSpan.FromSeconds(5);
    private readonly ConcurrentDictionary<string, int> attempts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource> contended = new(StringComparer.Ordinal);

    private volatile bool enabled;

    public bool Enabled
    {
        get => enabled;
        set => enabled = value;
    }

    /// <summary>Keys this gate holds open; others pass straight through.</summary>
    public string GatedKeyPrefix { get; set; } = "auth:refresh:";

    /// <summary>What the gate saw for the most recent gated key (for failure messages).</summary>
    public string LastOutcome { get; private set; } = "none";

    public async Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan expiry, CancellationToken cancellationToken = default)
    {
        if (!enabled || !key.StartsWith(GatedKeyPrefix, StringComparison.Ordinal))
            return await inner.TryAcquireAsync(key, expiry, cancellationToken);

        var signal = contended.GetOrAdd(key, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var attempt = attempts.AddOrUpdate(key, 1, (_, count) => count + 1);
        var lease = await inner.TryAcquireAsync(key, expiry, cancellationToken);

        if (lease is null)
        {
            signal.TrySetResult();
            LastOutcome = $"attempt {attempt} refused while held";
            return null;
        }

        if (attempt == 1)
        {
            var overlapped = await Task.WhenAny(signal.Task, Task.Delay(MaxHold, cancellationToken)) == signal.Task;
            LastOutcome = overlapped ? "holder waited for the competing attempt" : "no competing attempt within 5 s";
        }
        else
        {
            signal.TrySetResult();
            LastOutcome = $"attempt {attempt} acquired";
        }
        return lease;
    }
}
