using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Identity.Infrastructure;

public sealed class DevelopmentOtpProvider(IHostEnvironment environment) : IOtpProvider
{
    public Task<OtpDeliveryResult> SendAsync(string normalizedPhone, string otp, CancellationToken cancellationToken = default)
    {
        if (!environment.IsDevelopment() && !environment.IsEnvironment("Test"))
            return Task.FromResult(new OtpDeliveryResult(false));

        Console.WriteLine($"[DevelopmentOtpProvider] Verification code for {normalizedPhone}: {otp}");
        return Task.FromResult(new OtpDeliveryResult(true, "development-provider"));
    }
}

public sealed class NoOpDistributedLock : IDistributedLock
{
    public Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan expiry, CancellationToken cancellationToken = default) =>
        Task.FromResult<IAsyncDisposable?>(new Lease());

    private sealed class Lease : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class NoOpAuditPublisher : IAuditPublisher
{
    public Task PublishAsync(AuthAuditEvent auditEvent, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public sealed class NoOpTransactionBoundary : ITransactionBoundary
{
    public Task ExecuteAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default) => action(cancellationToken);
}

public sealed class JwtTokenService : ITokenService
{
    private readonly AuthPolicyOptions policy;
    private readonly byte[] key;

    public JwtTokenService(IOptions<AuthPolicyOptions> options)
    {
        policy = options.Value;
        key = string.IsNullOrWhiteSpace(policy.SigningKey)
            ? throw new InvalidOperationException("JWT signing key configuration is required.")
            : Encoding.UTF8.GetBytes(policy.SigningKey);
    }

    /// <summary>
    /// Issues one role claim per database role. A user with no roles gets no role claim and so passes
    /// only policies that require nothing beyond authentication.
    /// </summary>
    public (string Token, DateTimeOffset ExpiresAt) CreateAccessToken(User user, Session session, IReadOnlyCollection<string> roles)
    {
        var expires = DateTimeOffset.UtcNow.Add(policy.AccessTokenLifetime);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new("sid", session.Id.ToString())
        };
        claims.AddRange(roles.Distinct(StringComparer.Ordinal).Select(role => new Claim(ClaimTypes.Role, role)));
        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Issuer = policy.Issuer,
            Audience = policy.Audience,
            Expires = expires.UtcDateTime,
            // The kid lets validators pick the right key during a rotation overlap.
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(key) { KeyId = string.IsNullOrWhiteSpace(policy.SigningKeyId) ? null : policy.SigningKeyId },
                SecurityAlgorithms.HmacSha256)
        };
        var handler = new JwtSecurityTokenHandler();
        return (handler.WriteToken(handler.CreateToken(descriptor)), expires);
    }

    public string CreateRefreshToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
    public string HashRefreshToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

public static class IdentityDependencyInjection
{
    public static IServiceCollection AddIdentityInfrastructure(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddOptions<AuthPolicyOptions>()
            .Bind(configuration.GetSection("Authentication"))
            .Validate(options => options.AdminOtpMinimumResponseTime > TimeSpan.Zero
                    && options.AdminOtpMinimumResponseTime <= AuthPolicyOptions.MaxAdminOtpMinimumResponseTime,
                "Authentication:AdminOtpMinimumResponseTime must be greater than zero and at most 30 seconds.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<AuthPolicyOptions>>().Value);
        // One in-memory store serves both interfaces; Dharma.Infrastructure replaces both with MySQL stores.
        services.AddSingleton<InMemoryIdentityStore>();
        services.AddSingleton<IIdentityStore>(sp => sp.GetRequiredService<InMemoryIdentityStore>());
        services.AddSingleton<IRoleAdministrationStore>(sp => sp.GetRequiredService<InMemoryIdentityStore>());
        services.AddSingleton<IDistributedLock, NoOpDistributedLock>();
        services.AddSingleton<IAuthRateLimiter, NoOpAuthRateLimiter>();
        services.AddSingleton<IOtpProvider, DevelopmentOtpProvider>();
        services.AddSingleton<ITokenService, JwtTokenService>();
        services.AddSingleton<IAuditPublisher, NoOpAuditPublisher>();
        services.AddSingleton<ITransactionBoundary, NoOpTransactionBoundary>();
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<AdminBootstrapService>();
        services.AddScoped<IRoleManagementService, RoleManagementService>();
        // Scoped: it must use the request's role store (and, with MySQL, its DbContext and transaction).
        services.AddScoped<IShopOwnerEligibilityCheck, ShopOwnerEligibilityService>();
        services.AddScoped<IUserSummaryQuery, UserSummaryQuery>();

        // Admin username and password sign-in (additive; the OTP sign-in above is unchanged).
        services.AddOptions<PasswordLoginOptions>()
            .Bind(configuration.GetSection(PasswordLoginOptions.SectionName))
            .Validate(options => options.MaxAttemptsPerUsername > 0 && options.MaxAttemptsPerIpAddress > 0
                    && options.AttemptWindow > TimeSpan.Zero,
                "Authentication:PasswordLogin limits and window must be greater than zero.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<PasswordLoginOptions>>().Value);
        services.AddSingleton<ICredentialHasher, AspNetCoreCredentialHasher>();
        // Dharma.Infrastructure replaces this with the MySQL store when a database is configured.
        services.AddSingleton<IPasswordCredentialStore, InMemoryPasswordCredentialStore>();
        services.AddScoped<IAdminPasswordAuthService, AdminPasswordAuthService>();
        services.AddScoped<AdminCredentialService>();
        return services;
    }
}
