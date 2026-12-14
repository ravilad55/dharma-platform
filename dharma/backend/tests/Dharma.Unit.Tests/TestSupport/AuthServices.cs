using Dharma.Identity.Application;
using Dharma.Identity.Infrastructure;
using Microsoft.Extensions.Options;

namespace Dharma.Unit.Tests.TestSupport;

internal static class AuthServices
{
    public const string SigningKey = "test-key-test-key-test-key-test-key!";

    /// <summary>An AuthService configured like the given API host, over the given fake database.</summary>
    public static AuthService Create(RollbackIdentityDatabase database, CapturingOtpProvider provider, AuthClient client)
    {
        var policy = new AuthPolicyOptions
        {
            SigningKey = SigningKey,
            Audience = client == AuthClient.Admin ? AuthPolicyOptions.AdminAudience : AuthPolicyOptions.CustomerAudience,
            Client = client
        };
        return new AuthService(database, provider, new JwtTokenService(Options.Create(policy)), database, policy,
            new FakeTimeProvider(), new NoOpDistributedLock(), new NoOpAuthRateLimiter(), database);
    }
}
