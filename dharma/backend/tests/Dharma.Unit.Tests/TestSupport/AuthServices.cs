using Dharma.Identity.Application;
using Dharma.Identity.Infrastructure;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Dharma.Unit.Tests.TestSupport;

internal static class AuthServices
{
    public const string SigningKey = "test-key-test-key-test-key-test-key!";

    /// <summary>An AuthService configured like the given API host, over the given fake database.</summary>
    /// <remarks>
    /// The admin minimum response time defaults to zero here so tests that are not about timing stay
    /// fast; real hosts reject zero through options validation.
    /// </remarks>
    public static AuthService Create(RollbackIdentityDatabase database, IOtpProvider provider, AuthClient client,
        TimeSpan? adminMinimumResponseTime = null, ILogger<AuthService>? logger = null, IAuthRateLimiter? rateLimiter = null,
        IDistributedLock? distributedLock = null)
    {
        var policy = new AuthPolicyOptions
        {
            SigningKey = SigningKey,
            Audience = client == AuthClient.Admin ? AuthPolicyOptions.AdminAudience : AuthPolicyOptions.CustomerAudience,
            Client = client,
            AdminOtpMinimumResponseTime = adminMinimumResponseTime ?? TimeSpan.Zero
        };
        return new AuthService(database, provider, new JwtTokenService(Options.Create(policy)), database, policy,
            new FakeTimeProvider(), distributedLock ?? new NoOpDistributedLock(), rateLimiter ?? new NoOpAuthRateLimiter(), database, logger);
    }
}
