using System.Security.Cryptography;
using Dharma.Identity.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Identity.Application;

/// <summary>The API host an <see cref="AuthService"/> serves. Set by the host in code, never by clients.</summary>
public enum AuthClient
{
    /// <summary>Dharma.Api: customer login (registers new phones), customer token audience.</summary>
    Customer,
    /// <summary>Dharma.Admin.Api: admin login (existing ADMIN/POOJA_SHOP only), admin token audience.</summary>
    Admin
}

/// <summary>A validation-only signing key kept during rotation.</summary>
public sealed class JwtSigningKey
{
    public string KeyId { get; init; } = string.Empty;
    public string Key { get; init; } = string.Empty;
}

public sealed record AuthPolicyOptions
{
    public const string CustomerAudience = "dharma-customer";
    public const string AdminAudience = "dharma-admin-api";
    public const string CustomerIssuer = "dharma-api";
    public const string AdminIssuer = "dharma-admin-api";

    /// <summary>HMAC-SHA256 keys must be at least 256 bits (32 bytes of the UTF-8 key string).</summary>
    public const int MinimumSigningKeyBytes = 32;

    /// <summary>
    /// Start of every refresh token issued by the admin API. The stored hash covers the whole token,
    /// prefix included, so the prefix cannot be added or removed without invalidating the token.
    /// Base64 never contains '.', so no customer token can start with it.
    /// </summary>
    public const string AdminRefreshTokenPrefix = "adm.";

    /// <summary>Set by the API host (see DharmaHostOptions); not bound from configuration.</summary>
    public AuthClient Client { get; set; } = AuthClient.Customer;

    public TimeSpan OtpLifetime { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan ResendCooldown { get; init; } = TimeSpan.FromSeconds(30);
    public int MaxOtpAttempts { get; init; } = 5;
    public int MaxOtpRequestsPerWindow { get; init; } = 5;
    public TimeSpan OtpRequestWindow { get; init; } = TimeSpan.FromMinutes(15);
    public int MaxOtpVerificationsPerWindow { get; init; } = 10;
    public TimeSpan OtpVerificationWindow { get; init; } = TimeSpan.FromMinutes(15);
    public TimeSpan AccessTokenLifetime { get; init; } = TimeSpan.FromMinutes(10);
    public TimeSpan RefreshTokenLifetime { get; init; } = TimeSpan.FromDays(30);
    public TimeSpan RefreshTokenIdleLifetime { get; init; } = TimeSpan.FromDays(7);
    public string Issuer { get; init; } = CustomerIssuer;
    public string Audience { get; init; } = CustomerAudience;

    /// <summary>
    /// The host's active signing key: signs every access token this host issues. Each API host has
    /// its own key (its own secret), so neither host can validate the other's tokens.
    /// </summary>
    public string SigningKey { get; init; } = string.Empty;

    /// <summary>
    /// Identifier of <see cref="SigningKey"/>, written as the JWT <c>kid</c> header. Required in
    /// Production so keys can be rotated. Tokens issued without a <c>kid</c> are still validated
    /// against every accepted key.
    /// </summary>
    public string? SigningKeyId { get; init; }

    /// <summary>
    /// Earlier keys of this host, accepted for validation only during a rotation overlap and never
    /// used for signing. Remove each one once every token it signed has expired (access-token
    /// lifetime plus clock skew).
    /// </summary>
    public IReadOnlyList<JwtSigningKey> PreviousSigningKeys { get; init; } = [];
    public int MaxSessionsPerUser { get; init; } = 5;

    /// <summary>
    /// Admin API only: every admin OTP request takes at least this long, measured from the start of
    /// the request handling, whether or not the phone is eligible and a code is sent. This hides the
    /// SMS-provider round trip that only eligible phones incur. Set it above the provider's
    /// worst-case latency. Configured as <c>Authentication:AdminOtpMinimumResponseTime</c>.
    /// </summary>
    public TimeSpan AdminOtpMinimumResponseTime { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Upper bound accepted for <see cref="AdminOtpMinimumResponseTime"/>.</summary>
    public static readonly TimeSpan MaxAdminOtpMinimumResponseTime = TimeSpan.FromSeconds(30);
}

public sealed record OtpRequest(string PhoneNumber, string DeviceId);
public sealed record OtpRequestResult(Guid ChallengeId, string MaskedPhone, DateTimeOffset ExpiresAtUtc, DateTimeOffset ResendAvailableAtUtc);
public sealed record VerifyOtpRequest(Guid ChallengeId, string PhoneNumber, string Otp, string DeviceId, string? DisplayName);
public sealed record RefreshRequest(string RefreshToken, string DeviceId);
public sealed record LogoutRequest(Guid? SessionId, bool AllSessions);
/// <summary>
/// The signed-in user. <see cref="Roles"/> holds every role code assigned in <c>user_roles</c>.
/// <see cref="Scope"/> is kept for existing clients and is the most privileged of those roles.
/// </summary>
public sealed record CurrentUser(Guid Id, string? DisplayName, string Scope, Guid SessionId, IReadOnlyList<string> Roles);
/// <summary>The current state of an account and session, read from the database.</summary>
public sealed record AccountAccess(bool IsActive, bool SessionActive, IReadOnlyList<string> Roles)
{
    public bool IsUsable => IsActive && SessionActive;
}

public sealed record AuthSession(CurrentUser User, string AccessToken, DateTimeOffset AccessTokenExpiresAtUtc, string RefreshToken, DateTimeOffset RefreshTokenExpiresAtUtc, Guid SessionId, string TokenType = "Bearer");

public interface IOtpProvider
{
    Task<OtpDeliveryResult> SendAsync(string normalizedPhone, string otp, CancellationToken cancellationToken = default);
}

public sealed record OtpDeliveryResult(bool Accepted, string? ProviderReference = null);

public interface IAuthService
{
    Task<OtpRequestResult> RequestOtpAsync(OtpRequest request, string? ipAddress, CancellationToken cancellationToken = default);
    Task<AuthSession> VerifyOtpAsync(VerifyOtpRequest request, string? ipAddress, CancellationToken cancellationToken = default);
    Task<AuthSession> RefreshAsync(RefreshRequest request, CancellationToken cancellationToken = default);
    Task LogoutAsync(Guid userId, LogoutRequest request, CancellationToken cancellationToken = default);
    Task<CurrentUser> GetCurrentUserAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Admin login, step 1. Same validation, rate limits, cooldown and response as
    /// <see cref="RequestOtpAsync"/>, but a code is sent only to an existing, active ADMIN or
    /// POOJA_SHOP account. Any other phone receives an identical response and no code.
    /// </summary>
    Task<OtpRequestResult> RequestAdminOtpAsync(OtpRequest request, string? ipAddress, CancellationToken cancellationToken = default);

    /// <summary>Admin login, step 2. Never registers a user; refuses accounts without a portal role.</summary>
    Task<AuthSession> VerifyAdminOtpAsync(VerifyOtpRequest request, string? ipAddress, CancellationToken cancellationToken = default);

    /// <summary>
    /// The account's current status, session status and roles from the database, or null when the
    /// user does not exist. Used to authorize admin API requests without trusting token claims.
    /// </summary>
    /// <summary>
    /// The account's current state for per-request authorization: active flag, whether the given
    /// session exists, belongs to the user and is active (not revoked, not expired), and, when
    /// <paramref name="includeRoles"/> is true, the current role codes. Null if the user does not exist.
    /// </summary>
    Task<AccountAccess?> GetAccountAccessAsync(Guid userId, Guid sessionId, bool includeRoles = true, CancellationToken cancellationToken = default);
}

public sealed class AuthException(string code, int statusCode, string message) : Exception(message)
{
    public string Code { get; } = code;
    public int StatusCode { get; } = statusCode;
    public TimeSpan? RetryAfter { get; init; }
}

public interface ITokenService
{
    (string Token, DateTimeOffset ExpiresAt) CreateAccessToken(User user, Session session, IReadOnlyCollection<string> roles);
    string CreateRefreshToken();
    string HashRefreshToken(string token);
}

public sealed record RateLimitDecision(bool Allowed, TimeSpan RetryAfter);

public interface IAuthRateLimiter
{
    Task<RateLimitDecision> CheckAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken = default);
}

public interface IIdentityStore
{
    Task<OtpChallenge?> GetChallengeAsync(Guid challengeId, CancellationToken cancellationToken);
    Task<OtpChallenge?> GetLatestChallengeAsync(string phone, CancellationToken cancellationToken);
    Task SaveChallengeAsync(OtpChallenge challenge, CancellationToken cancellationToken);
    Task<User?> GetUserByPhoneAsync(string phone, CancellationToken cancellationToken);
    Task<User?> GetUserAsync(Guid userId, CancellationToken cancellationToken);
    Task SaveUserAsync(User user, CancellationToken cancellationToken);
    Task SaveCustomerProfileAsync(CustomerProfile profile, CancellationToken cancellationToken);
    Task<CustomerProfile?> GetCustomerProfileAsync(Guid userId, CancellationToken cancellationToken);
    Task SaveSessionAsync(Session session, CancellationToken cancellationToken);
    Task<Session?> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken);
    Task<IReadOnlyList<Session>> GetSessionsAsync(Guid userId, CancellationToken cancellationToken);
    Task SaveRefreshTokenAsync(RefreshTokenNode token, CancellationToken cancellationToken);
    Task<RefreshTokenNode?> GetRefreshTokenAsync(string hash, CancellationToken cancellationToken);
    Task<IReadOnlyList<RefreshTokenNode>> GetFamilyTokensAsync(Guid familyId, CancellationToken cancellationToken);
    Task SaveRoleAsync(Role role, CancellationToken cancellationToken);
    Task<Role?> GetRoleByCodeAsync(string code, CancellationToken cancellationToken);
    Task SaveUserRoleAsync(UserRole userRole, CancellationToken cancellationToken);
    Task<IReadOnlyList<Role>> GetUserRolesAsync(Guid userId, CancellationToken cancellationToken);
    Task<bool> AnyUserHasRoleAsync(string roleCode, CancellationToken cancellationToken);
    Task SaveAuthAuditEventAsync(AuthAuditEvent auditEvent, CancellationToken cancellationToken);
}

public interface IAuditPublisher
{
    Task PublishAsync(AuthAuditEvent auditEvent, CancellationToken cancellationToken = default);
}
