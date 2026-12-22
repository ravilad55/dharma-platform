using Dharma.Identity.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Identity.Application;

/// <summary>
/// Admin sign-in with a username and password, on Dharma.Admin.Api only. It is separate from
/// <see cref="AuthService"/>, which keeps the OTP sign-in unchanged, and it issues exactly the same
/// session model: a <see cref="Session"/> row, an admin-prefixed refresh token in a new family, and an
/// access token with the admin audience from <see cref="ITokenService"/>. Refresh, logout, <c>/auth/me</c>
/// and the per-request authorization therefore treat both kinds of session alike.
/// <list type="bullet">
/// <item>Only ADMIN accounts: POOJA_SHOP and CUSTOMER accounts keep their OTP sign-in.</item>
/// <item>One generic failure, <c>invalid_credentials</c> (401), for an unknown username, a wrong password,
/// an inactive account and an account without ADMIN. Unknown usernames are checked against a dummy hash,
/// so they take as long as a wrong password.</item>
/// <item>Attempts are limited per username and per client address (<see cref="PasswordLoginOptions"/>).</item>
/// <item>The username, the password and the hash are never logged or audited: audits carry the user id and a reason.</item>
/// </list>
/// </summary>
public sealed class AdminPasswordAuthService(
    IIdentityStore store,
    IPasswordCredentialStore credentials,
    ICredentialHasher hasher,
    ITokenService tokenService,
    IAuditPublisher auditPublisher,
    AuthPolicyOptions policy,
    PasswordLoginOptions options,
    TimeProvider clock,
    IAuthRateLimiter rateLimiter,
    ITransactionBoundary transactionBoundary) : IAdminPasswordAuthService
{
    public const string InvalidCredentialsCode = "invalid_credentials";
    private const string InvalidCredentialsMessage = "The username or password is incorrect.";

    public async Task<AuthSession> LoginAsync(AdminPasswordLoginRequest request, string? ipAddress, CancellationToken cancellationToken = default)
    {
        if (policy.Client != AuthClient.Admin)
            throw new InvalidOperationException($"The admin password sign-in is not available on the {policy.Client} API.");

        var username = request.Username?.Trim();
        var password = request.Password;
        if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password)
            || username.Length > Username.MaxLength || password.Length > PasswordPolicy.MaxLength)
            throw new AuthException("validation_error", 422, "The request is invalid.");

        var normalized = Username.Normalize(username);

        // Both limits are counted for every attempt, before the credential is read, so a limited
        // response says nothing about whether the username exists.
        var usernameLimit = await rateLimiter.CheckAsync($"password:login:user:{normalized}", options.MaxAttemptsPerUsername, options.AttemptWindow, cancellationToken);
        var ipLimit = await rateLimiter.CheckAsync($"password:login:ip:{ipAddress ?? "unknown"}", options.MaxAttemptsPerIpAddress, options.AttemptWindow, cancellationToken);
        if (!usernameLimit.Allowed || !ipLimit.Allowed)
        {
            await AuditAsync("AdminPasswordLoginFailed", null, null, "RateLimited", cancellationToken);
            throw new AuthException("rate_limited", 429, "Too many sign-in attempts. Please wait and try again.")
            {
                RetryAfter = usernameLimit.RetryAfter > ipLimit.RetryAfter ? usernameLimit.RetryAfter : ipLimit.RetryAfter
            };
        }

        var credential = await credentials.GetByNormalizedUsernameAsync(normalized, cancellationToken);
        var verification = hasher.Verify(credential?.PasswordHash, password);
        if (credential is null || verification == PasswordVerification.Failed)
        {
            // The username is not recorded: people often type their password into the username field.
            await AuditAsync("AdminPasswordLoginFailed", credential?.UserId, null, credential is null ? "UnknownUsername" : "WrongPassword", cancellationToken);
            throw InvalidCredentials();
        }

        AuthSession? result = null;
        AuthException? failure = null;
        await transactionBoundary.ExecuteAsync(async ct =>
        {
            var now = clock.GetUtcNow();
            var user = await store.GetUserAsync(credential.UserId, ct);
            var roles = user is null ? [] : await GetRoleCodesAsync(user.Id, ct);
            var denial = user is null ? "UnknownUser"
                : !user.IsActive ? "InactiveUser"
                : !roles.Contains(RoleCodes.Admin, StringComparer.Ordinal) ? "NoAdminRole"
                : null;
            if (denial is not null)
            {
                // Reported only after a correct password, and with the same response as a wrong one.
                await auditPublisher.PublishAsync(NewAudit("AdminPasswordLoginDenied", user?.Id, null, denial), ct);
                failure = InvalidCredentials();
                return;
            }

            if (verification == PasswordVerification.SuccessRehashNeeded)
            {
                credential.PasswordHash = hasher.Hash(password);
                credential.UpdatedAt = now;
                await credentials.SaveAsync(credential, ct);
            }

            // The same session model as AuthService.CreateSessionAsync (admin OTP sign-in).
            var session = new Session { UserId = user!.Id, ExpiresAt = now.Add(policy.RefreshTokenLifetime) };
            await store.SaveSessionAsync(session, ct);
            var refresh = AuthPolicyOptions.AdminRefreshTokenPrefix + tokenService.CreateRefreshToken();
            await store.SaveRefreshTokenAsync(new RefreshTokenNode
            {
                SessionId = session.Id,
                FamilyId = session.FamilyId,
                TokenHash = tokenService.HashRefreshToken(refresh),
                ExpiresAt = session.ExpiresAt
            }, ct);
            var access = tokenService.CreateAccessToken(user, session, roles);
            result = new AuthSession(
                new CurrentUser(user.Id, user.DisplayName, RoleCodes.PrimaryScope(roles), session.Id, roles),
                access.Token, access.ExpiresAt, refresh, session.ExpiresAt, session.Id);

            await auditPublisher.PublishAsync(NewAudit("AdminPasswordAuthenticated", user.Id, session.Id, null, "Success"), ct);
        }, cancellationToken);

        if (failure is not null) throw failure;
        return result!;
    }

    private static AuthException InvalidCredentials() => new(InvalidCredentialsCode, 401, InvalidCredentialsMessage);

    private Task AuditAsync(string eventType, Guid? userId, Guid? sessionId, string reason, CancellationToken cancellationToken) =>
        transactionBoundary.ExecuteAsync(ct => auditPublisher.PublishAsync(NewAudit(eventType, userId, sessionId, reason), ct), cancellationToken);

    private AuthAuditEvent NewAudit(string eventType, Guid? userId, Guid? sessionId, string? reason, string outcome = "Denied") => new()
    {
        EventType = eventType,
        UserId = userId,
        SessionId = sessionId,
        Outcome = outcome,
        Reason = reason,
        CorrelationId = Guid.NewGuid().ToString(),
        OccurredAt = clock.GetUtcNow(),
        SafeMetadata = "password"
    };

    private async Task<IReadOnlyList<string>> GetRoleCodesAsync(Guid userId, CancellationToken cancellationToken) =>
        (await store.GetUserRolesAsync(userId, cancellationToken))
            .Select(role => role.Code)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
}
