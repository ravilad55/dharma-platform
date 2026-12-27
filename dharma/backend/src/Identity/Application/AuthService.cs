using System.Security.Cryptography;
using Dharma.Identity.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dharma.Identity.Application;

public sealed class AuthService(
    IIdentityStore store,
    IOtpProvider otpProvider,
    ITokenService tokenService,
    IAuditPublisher auditPublisher,
    AuthPolicyOptions policy,
    TimeProvider clock,
    IDistributedLock distributedLock,
    IAuthRateLimiter rateLimiter,
    ITransactionBoundary transactionBoundary,
    ILogger<AuthService>? logger = null,
    IPartnerMembers? partnerMembers = null) : IAuthService
{
    private readonly ILogger log = logger ?? NullLogger<AuthService>.Instance;

    // Never include the phone number, the OTP or provider messages: only ids, durations and type names.
    private static readonly Action<ILogger, Guid, string, Exception?> LogAdminOtpDeliveryFailed =
        LoggerMessage.Define<Guid, string>(LogLevel.Warning, new EventId(1001, "AdminOtpDeliveryFailed"),
            "Admin OTP delivery failed for challenge {ChallengeId} ({Failure}); the caller received the generic response.");
    private static readonly Action<ILogger, Guid, string, Exception?> LogAdminOtpDeliveryAuditFailed =
        LoggerMessage.Define<Guid, string>(LogLevel.Error, new EventId(1002, "AdminOtpDeliveryAuditFailed"),
            "Could not audit the failed admin OTP delivery for challenge {ChallengeId} ({ExceptionType}).");
    private static readonly Action<ILogger, double, double, Exception?> LogAdminOtpMinimumExceeded =
        LoggerMessage.Define<double, double>(LogLevel.Warning, new EventId(1003, "AdminOtpMinimumResponseTimeExceeded"),
            "Admin OTP request took {ElapsedMs} ms, longer than the configured minimum of {MinimumMs} ms; response timing may reveal account eligibility. Raise Authentication:AdminOtpMinimumResponseTime.");

    /// <summary>
    /// Customer mode registers unknown phones as customers. Admin mode never registers anyone and
    /// admits only existing, active accounts that hold ADMIN or POOJA_SHOP or are an active member of a
    /// partner organisation (food business). Both share one OTP implementation:
    /// the same challenges, expiry, cooldown, rate limits, lockout and audit trail.
    /// </summary>
    private enum LoginMode
    {
        Customer,
        Admin
    }

    // Each host serves exactly one login flow. Calling the other flow is a wiring error, not a client error.
    public Task<OtpRequestResult> RequestOtpAsync(OtpRequest request, string? ipAddress, CancellationToken cancellationToken = default) =>
        RequestOtpCoreAsync(request, ipAddress, RequireClient(AuthClient.Customer, LoginMode.Customer), cancellationToken);

    /// <summary>
    /// Admin OTP request. Every outcome that is not a cancellation (code sent, decoy challenge,
    /// provider failure, validation error or rate limit) completes no sooner than
    /// <see cref="AuthPolicyOptions.AdminOtpMinimumResponseTime"/> after this method starts, so the time
    /// taken does not reveal whether the phone belongs to an eligible account.
    /// </summary>
    public async Task<OtpRequestResult> RequestAdminOtpAsync(OtpRequest request, string? ipAddress, CancellationToken cancellationToken = default)
    {
        var mode = RequireClient(AuthClient.Admin, LoginMode.Admin);
        var started = clock.GetTimestamp();
        OtpRequestResult result;
        try
        {
            result = await RequestOtpCoreAsync(request, ipAddress, mode, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await WaitForAdminMinimumResponseTimeAsync(started, cancellationToken);
            throw;
        }
        await WaitForAdminMinimumResponseTimeAsync(started, cancellationToken);
        return result;
    }

    private async Task WaitForAdminMinimumResponseTimeAsync(long started, CancellationToken cancellationToken)
    {
        var minimum = policy.AdminOtpMinimumResponseTime;
        var elapsed = clock.GetElapsedTime(started);
        if (elapsed >= minimum)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (minimum > TimeSpan.Zero)
                LogAdminOtpMinimumExceeded(log, Math.Round(elapsed.TotalMilliseconds), minimum.TotalMilliseconds, null);
            return;
        }

        // Timers run on a coarse system tick and may fire slightly early, so wait until the
        // high-resolution elapsed time has really reached the minimum.
        while (elapsed < minimum)
        {
            var wait = TimeSpan.FromMilliseconds(Math.Ceiling((minimum - elapsed).TotalMilliseconds));
            await Task.Delay(wait, clock, cancellationToken);
            elapsed = clock.GetElapsedTime(started);
        }
    }

    public Task<AuthSession> VerifyOtpAsync(VerifyOtpRequest request, string? ipAddress, CancellationToken cancellationToken = default) =>
        VerifyOtpCoreAsync(request, ipAddress, RequireClient(AuthClient.Customer, LoginMode.Customer), cancellationToken);

    public Task<AuthSession> VerifyAdminOtpAsync(VerifyOtpRequest request, string? ipAddress, CancellationToken cancellationToken = default) =>
        VerifyOtpCoreAsync(request, ipAddress, RequireClient(AuthClient.Admin, LoginMode.Admin), cancellationToken);

    private LoginMode RequireClient(AuthClient required, LoginMode mode) =>
        policy.Client == required ? mode : throw new InvalidOperationException($"The {mode} login flow is not available on the {policy.Client} API.");

    private async Task<OtpRequestResult> RequestOtpCoreAsync(OtpRequest request, string? ipAddress, LoginMode mode, CancellationToken cancellationToken)
    {
        if (!PhoneNumber.TryCreate(request.PhoneNumber, out var phone) || string.IsNullOrWhiteSpace(request.DeviceId))
            throw new AuthException("validation_error", 422, "The request is invalid.");

        var requestLimit = await rateLimiter.CheckAsync($"otp:request:phone:{phone!.Normalized}", policy.MaxOtpRequestsPerWindow, policy.OtpRequestWindow, cancellationToken);
        var ipLimit = await rateLimiter.CheckAsync($"otp:request:ip:{ipAddress ?? "unknown"}", policy.MaxOtpRequestsPerWindow, policy.OtpRequestWindow, cancellationToken);
        if (!requestLimit.Allowed || !ipLimit.Allowed)
            throw new AuthException("rate_limited", 429, "Please wait before requesting another code.") { RetryAfter = requestLimit.RetryAfter > ipLimit.RetryAfter ? requestLimit.RetryAfter : ipLimit.RetryAfter };

        var now = clock.GetUtcNow();
        await using var challengeLock = await distributedLock.TryAcquireAsync($"auth:challenge:{phone!.Normalized}", TimeSpan.FromSeconds(5), cancellationToken)
            ?? throw new AuthException("rate_limited", 429, "Please wait before requesting another code.") { RetryAfter = policy.ResendCooldown };

        var latest = await store.GetLatestChallengeAsync(phone.Normalized, cancellationToken);
        if (latest is not null && latest.IsCurrent(now) && latest.ResendAvailableAt > now)
            throw new AuthException("rate_limited", 429, "Please wait before requesting another code.") { RetryAfter = latest.ResendAvailableAt - now };

        // In admin mode an ineligible phone still gets a normal challenge, so the response, cooldown
        // and later verification behave exactly as for an eligible one. Its code is never sent, so
        // nobody knows it, and every verification attempt fails as a wrong code until lockout.
        var denial = mode == LoginMode.Admin ? await GetAdminDenialReasonAsync(phone.Normalized, cancellationToken) : null;
        var deliver = denial is null;

        if (latest is not null && latest.IsCurrent(now)) latest.Supersede();

        var otp = RandomNumberGenerator.GetInt32(100000, 1000000).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var challenge = new OtpChallenge
        {
            Phone = phone,
            CodeHash = PasswordHash.Hash(otp),
            ExpiresAt = now.Add(policy.OtpLifetime),
            ResendAvailableAt = now.Add(policy.ResendCooldown)
        };

        await transactionBoundary.ExecuteAsync(async ct =>
        {
            if (latest is not null) await store.SaveChallengeAsync(latest, ct);
            await store.SaveChallengeAsync(challenge, ct);
            await auditPublisher.PublishAsync(new AuthAuditEvent
            {
                EventType = mode == LoginMode.Admin ? "AdminOtpRequested" : "OtpRequested",
                ChallengeId = challenge.Id,
                Outcome = deliver ? "Accepted" : "Suppressed",
                Reason = denial,
                CorrelationId = Guid.NewGuid().ToString(),
                SafeMetadata = Mask(phone.Normalized)
            }, ct);
        }, cancellationToken);

        if (deliver && mode == LoginMode.Admin)
        {
            await DeliverAdminOtpAsync(phone.Normalized, otp, challenge.Id, cancellationToken);
        }
        else if (deliver)
        {
            var delivery = await otpProvider.SendAsync(phone.Normalized, otp, cancellationToken);
            if (!delivery.Accepted)
            {
                challenge.Expire();
                await store.SaveChallengeAsync(challenge, cancellationToken);
                throw new AuthException("otp_provider_unavailable", 503, "The verification service is temporarily unavailable.");
            }
        }

        return new OtpRequestResult(challenge.Id, Mask(phone.Normalized), challenge.ExpiresAt, challenge.ResendAvailableAt);
    }

    /// <summary>
    /// Sends an admin OTP. If the provider rejects the request or throws, the caller still receives
    /// the generic accepted response: a 503 would reveal that the phone is eligible, because ineligible
    /// phones never reach the provider. The challenge is left exactly like a decoy challenge (current,
    /// with a code nobody knows), so verification also behaves identically. The failure is logged and
    /// audited without the phone number, the code or provider messages. Cancellation still propagates.
    /// </summary>
    private async Task DeliverAdminOtpAsync(string normalizedPhone, string otp, Guid challengeId, CancellationToken cancellationToken)
    {
        string? failure;
        try
        {
            var delivery = await otpProvider.SendAsync(normalizedPhone, otp, cancellationToken);
            failure = delivery.Accepted ? null : "ProviderRejected";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) // any provider error is contained; only its type name is recorded
        {
            failure = Truncate($"ProviderException:{ex.GetType().Name}", 100);
        }

        if (failure is null) return;

        LogAdminOtpDeliveryFailed(log, challengeId, failure, null);
        try
        {
            await transactionBoundary.ExecuteAsync(ct => auditPublisher.PublishAsync(new AuthAuditEvent
            {
                EventType = "AdminOtpDeliveryFailed",
                ChallengeId = challengeId,
                Outcome = "Failed",
                Reason = failure,
                CorrelationId = Guid.NewGuid().ToString(),
                SafeMetadata = Mask(normalizedPhone)
            }, ct), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogAdminOtpDeliveryAuditFailed(log, challengeId, ex.GetType().Name, null);
        }
    }

    private static string Truncate(string value, int maxLength) => value.Length <= maxLength ? value : value[..maxLength];

    private async Task<AuthSession> VerifyOtpCoreAsync(VerifyOtpRequest request, string? ipAddress, LoginMode mode, CancellationToken cancellationToken)
    {
        if (!PhoneNumber.TryCreate(request.PhoneNumber, out var phone) || request.Otp.Length != 6 || request.Otp.Any(c => !char.IsDigit(c)))
            throw new AuthException("validation_error", 422, "The request is invalid.");

        var verificationLimit = await rateLimiter.CheckAsync($"otp:verify:{phone!.Normalized}:{ipAddress ?? "unknown"}", policy.MaxOtpVerificationsPerWindow, policy.OtpVerificationWindow, cancellationToken);
        if (!verificationLimit.Allowed)
            throw new AuthException("rate_limited", 429, "Too many verification attempts.") { RetryAfter = verificationLimit.RetryAfter };

        var now = clock.GetUtcNow();
        await using var verifyLock = await distributedLock.TryAcquireAsync($"auth:verify:{request.ChallengeId}", TimeSpan.FromSeconds(5), cancellationToken)
            ?? throw new AuthException("otp_superseded", 409, "The verification code is no longer valid.");

        AuthSession? result = null;
        AuthException? failure = null;
        // Rejections are thrown only after the transaction commits, so that the attempt count,
        // lockout and audit record are not rolled back with it.
        await transactionBoundary.ExecuteAsync(async ct =>
        {
            var challenge = await store.GetChallengeAsync(request.ChallengeId, ct);
            if (challenge is null || challenge.Phone.Normalized != phone!.Normalized)
            {
                await auditPublisher.PublishAsync(new AuthAuditEvent
                {
                    EventType = "OtpVerificationFailed",
                    Outcome = "InvalidChallenge",
                    CorrelationId = Guid.NewGuid().ToString(),
                    SafeMetadata = Mask(phone.Normalized)
                }, ct);
                failure = new AuthException("otp_invalid", 401, "The verification code is invalid.");
                return;
            }

            if (!challenge.IsCurrent(now))
            {
                var code = challenge.State == OtpChallengeState.Superseded ? "otp_superseded"
                    : challenge.State == OtpChallengeState.Expired ? "otp_expired"
                    : "otp_attempts_exceeded";
                var status = challenge.State == OtpChallengeState.Superseded ? 409 : challenge.State == OtpChallengeState.Locked ? 429 : 401;
                await auditPublisher.PublishAsync(new AuthAuditEvent
                {
                    EventType = "OtpVerificationFailed",
                    ChallengeId = challenge.Id,
                    Outcome = code,
                    CorrelationId = Guid.NewGuid().ToString(),
                    SafeMetadata = Mask(phone.Normalized)
                }, ct);
                failure = new AuthException(code, status, code == "otp_attempts_exceeded" ? "Too many verification attempts." : "The verification code is invalid or expired.");
                return;
            }

            if (!PasswordHash.Verify(request.Otp, challenge.CodeHash))
            {
                challenge.RegisterFailure(policy.MaxOtpAttempts);
                await store.SaveChallengeAsync(challenge, ct);
                var locked = challenge.State == OtpChallengeState.Locked;
                await auditPublisher.PublishAsync(new AuthAuditEvent
                {
                    EventType = "OtpVerificationFailed",
                    ChallengeId = challenge.Id,
                    Outcome = locked ? "Locked" : "InvalidCode",
                    CorrelationId = Guid.NewGuid().ToString(),
                    SafeMetadata = Mask(phone.Normalized)
                }, ct);
                failure = new AuthException(locked ? "otp_attempts_exceeded" : "otp_invalid", locked ? 429 : 401, locked ? "Too many verification attempts." : "The verification code is invalid.");
                return;
            }

            challenge.Verify(now);
            await store.SaveChallengeAsync(challenge, ct);

            var user = await store.GetUserByPhoneAsync(phone.Normalized, ct);

            if (mode == LoginMode.Customer && user is { IsActive: false })
            {
                // Reported only after a correct code, so the account status cannot be probed without
                // access to the phone. The challenge stays consumed.
                await auditPublisher.PublishAsync(new AuthAuditEvent
                {
                    EventType = "LoginDenied",
                    UserId = user.Id,
                    ChallengeId = challenge.Id,
                    Outcome = "Denied",
                    Reason = "InactiveUser",
                    CorrelationId = Guid.NewGuid().ToString(),
                    SafeMetadata = Mask(phone.Normalized)
                }, ct);
                failure = new AuthException("account_inactive", 403, "This account is inactive.");
                return;
            }

            if (mode == LoginMode.Admin)
            {
                // Eligibility is checked again here: roles may have changed since the code was
                // requested, or the challenge may come from the customer login. The challenge stays
                // consumed and the response matches a wrong code, so nothing about the account leaks.
                var denial = await GetAdminDenialReasonAsync(user, ct);
                if (denial is not null)
                {
                    await auditPublisher.PublishAsync(new AuthAuditEvent
                    {
                        EventType = "AdminLoginDenied",
                        UserId = user?.Id,
                        ChallengeId = challenge.Id,
                        Outcome = "Denied",
                        Reason = denial,
                        CorrelationId = Guid.NewGuid().ToString(),
                        SafeMetadata = Mask(phone.Normalized)
                    }, ct);
                    failure = new AuthException("otp_invalid", 401, "The verification code is invalid.");
                    return;
                }
            }

            var created = user is null;
            user ??= new User { Phone = phone, DisplayName = request.DisplayName };
            if (created) await store.SaveUserAsync(user, ct);

            if (created)
            {
                await store.SaveCustomerProfileAsync(new CustomerProfile { UserId = user.Id }, ct);
                await store.SaveRoleAsync(Role.Customer, ct);
                await store.SaveUserRoleAsync(new UserRole { UserId = user.Id, RoleId = Role.Customer.Id }, ct);
            }

            var session = NewSession(user.Id, now);
            await store.SaveSessionAsync(session, ct);
            result = await CreateSessionAsync(user, session, now, ct);

            await auditPublisher.PublishAsync(new AuthAuditEvent
            {
                EventType = mode == LoginMode.Admin ? "AdminAuthenticated" : created ? "UserRegistered" : "UserAuthenticated",
                UserId = user.Id,
                SessionId = session.Id,
                ChallengeId = challenge.Id,
                Outcome = "Success",
                CorrelationId = Guid.NewGuid().ToString(),
                SafeMetadata = Mask(phone.Normalized)
            }, ct);
        }, cancellationToken);

        if (failure is not null) throw failure;
        return result!;
    }

    public async Task<AuthSession> RefreshAsync(RefreshRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
            throw new AuthException("validation_error", 422, "The request is invalid.");

        // A refresh token works only on the host that issued it. A token from the other host is
        // refused before any lookup, so it is neither consumed nor treated as reuse.
        var isAdminToken = request.RefreshToken.StartsWith(AuthPolicyOptions.AdminRefreshTokenPrefix, StringComparison.Ordinal);
        if (isAdminToken != (policy.Client == AuthClient.Admin))
        {
            await transactionBoundary.ExecuteAsync(ct => auditPublisher.PublishAsync(new AuthAuditEvent
            {
                EventType = "RefreshRejected",
                Outcome = "WrongHost",
                Reason = isAdminToken ? "AdminTokenOnCustomerApi" : "CustomerTokenOnAdminApi",
                CorrelationId = Guid.NewGuid().ToString()
            }, ct), cancellationToken);
            throw new AuthException("refresh_invalid", 401, "The session is no longer valid.");
        }

        var hash = tokenService.HashRefreshToken(request.RefreshToken);
        await using var refreshLock = await distributedLock.TryAcquireAsync($"auth:refresh:{hash}", TimeSpan.FromSeconds(10), cancellationToken)
            ?? throw new AuthException("refresh_concurrent", 409, "The session refresh is already being processed.");

        AuthSession? result = null;
        AuthException? failure = null;
        await transactionBoundary.ExecuteAsync(async ct =>
        {
            var node = await store.GetRefreshTokenAsync(hash, ct);
            if (node is null) throw new AuthException("refresh_invalid", 401, "The session is no longer valid.");

            var session = await store.GetSessionAsync(node.SessionId, ct);
            if (session is null || !session.IsActive(clock.GetUtcNow()))
                throw new AuthException("session_revoked", 401, "The session is no longer valid.");

            if (!node.IsUsable(clock.GetUtcNow()))
            {
                foreach (var familyNode in await store.GetFamilyTokensAsync(node.FamilyId, ct))
                {
                    familyNode.Revoke(clock.GetUtcNow());
                    await store.SaveRefreshTokenAsync(familyNode, ct);
                }
                session.Revoke(true);
                await store.SaveSessionAsync(session, ct);
                await auditPublisher.PublishAsync(new AuthAuditEvent
                {
                    EventType = "RefreshReuseDetected",
                    UserId = session.UserId,
                    SessionId = session.Id,
                    Outcome = "SecurityRevoked",
                    CorrelationId = Guid.NewGuid().ToString()
                }, ct);
                failure = new AuthException("refresh_reuse_detected", 401, "The session is no longer valid.");
                return;
            }

            var user = await store.GetUserAsync(session.UserId, ct) ?? throw new AuthException("refresh_invalid", 401, "The session is no longer valid.");

            // Deactivated accounts, and on the admin API accounts that lost their portal role, cannot
            // renew: the session is revoked and the revocation is committed before the error.
            var denial = !user.IsActive ? "InactiveUser"
                : policy.Client == AuthClient.Admin ? await GetAdminDenialReasonAsync(user, ct)
                : null;
            if (denial is not null)
            {
                session.Revoke();
                await store.SaveSessionAsync(session, ct);
                await auditPublisher.PublishAsync(new AuthAuditEvent
                {
                    EventType = "SessionRevoked",
                    UserId = user.Id,
                    SessionId = session.Id,
                    Outcome = "Denied",
                    Reason = denial,
                    CorrelationId = Guid.NewGuid().ToString()
                }, ct);
                failure = new AuthException("session_revoked", 401, "The session is no longer valid.");
                return;
            }

            node.Consume(clock.GetUtcNow());
            session.Touch(clock.GetUtcNow());
            await store.SaveRefreshTokenAsync(node, ct);
            await store.SaveSessionAsync(session, ct);
            // Roles are re-read from the database, so a role change applies at the next refresh.
            result = await CreateSessionAsync(user, session, clock.GetUtcNow(), ct);

            await auditPublisher.PublishAsync(new AuthAuditEvent
            {
                EventType = "SessionRefreshed",
                UserId = user.Id,
                SessionId = result.SessionId,
                Outcome = "Success",
                CorrelationId = Guid.NewGuid().ToString()
            }, ct);
        }, cancellationToken);

        if (failure is not null) throw failure;
        return result!;
    }

    public async Task LogoutAsync(Guid userId, LogoutRequest request, CancellationToken cancellationToken = default)
    {
        var all = request.AllSessions ? await store.GetSessionsAsync(userId, cancellationToken) : Array.Empty<Session>();
        var single = request.SessionId.HasValue ? await store.GetSessionAsync(request.SessionId.Value, cancellationToken) : null;
        var sessions = all.Concat(single is not null ? [single] : []).Where(s => s.UserId == userId).ToList();

        foreach (var session in sessions) session.Revoke();

        await transactionBoundary.ExecuteAsync(async ct =>
        {
            foreach (var session in sessions) await store.SaveSessionAsync(session, ct);
            await auditPublisher.PublishAsync(new AuthAuditEvent
            {
                EventType = "SessionRevoked",
                UserId = userId,
                Outcome = "Success",
                CorrelationId = Guid.NewGuid().ToString(),
                SafeMetadata = sessions.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
            }, ct);
        }, cancellationToken);
    }

    public async Task<CurrentUser> GetCurrentUserAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        var user = await store.GetUserAsync(userId, cancellationToken);
        var session = await store.GetSessionAsync(sessionId, cancellationToken);
        if (user is null || !user.IsActive || session is null || session.UserId != userId || !session.IsActive(clock.GetUtcNow()))
            throw new AuthException("unauthenticated", 401, "Authentication is required.");
        var roles = await GetRoleCodesAsync(user.Id, cancellationToken);
        return ToCurrentUser(user, session, roles);
    }

    public async Task<AccountAccess?> GetAccountAccessAsync(Guid userId, Guid sessionId, bool includeRoles = true, CancellationToken cancellationToken = default)
    {
        var user = await store.GetUserAsync(userId, cancellationToken);
        if (user is null) return null;
        var session = await store.GetSessionAsync(sessionId, cancellationToken);
        var sessionActive = session is not null && session.UserId == userId && session.IsActive(clock.GetUtcNow());
        var roles = includeRoles ? await GetRoleCodesAsync(userId, cancellationToken) : [];
        return new AccountAccess(user.IsActive, sessionActive, roles);
    }

    private Session NewSession(Guid userId, DateTimeOffset now) => new() { UserId = userId, ExpiresAt = now.Add(policy.RefreshTokenLifetime) };

    private async Task<AuthSession> CreateSessionAsync(User user, Session session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var roles = await GetRoleCodesAsync(user.Id, cancellationToken);
        var refresh = policy.Client == AuthClient.Admin
            ? AuthPolicyOptions.AdminRefreshTokenPrefix + tokenService.CreateRefreshToken()
            : tokenService.CreateRefreshToken();
        await store.SaveRefreshTokenAsync(new RefreshTokenNode { SessionId = session.Id, FamilyId = session.FamilyId, TokenHash = tokenService.HashRefreshToken(refresh), ExpiresAt = session.ExpiresAt }, cancellationToken);
        var access = tokenService.CreateAccessToken(user, session, roles);
        return new AuthSession(ToCurrentUser(user, session, roles), access.Token, access.ExpiresAt, refresh, session.ExpiresAt, session.Id);
    }

    /// <summary>The user's role codes from <c>user_roles</c>, de-duplicated and sorted.</summary>
    private async Task<IReadOnlyList<string>> GetRoleCodesAsync(Guid userId, CancellationToken cancellationToken) =>
        (await store.GetUserRolesAsync(userId, cancellationToken))
            .Select(role => role.Code)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private async Task<string?> GetAdminDenialReasonAsync(string normalizedPhone, CancellationToken cancellationToken) =>
        await GetAdminDenialReasonAsync(await store.GetUserByPhoneAsync(normalizedPhone, cancellationToken), cancellationToken);

    /// <summary>
    /// Why the account may not use the admin login, or null when it may. For audit only. A membership admits
    /// to the sign-in and to nothing else: it adds no role, and every endpoint keeps its own policy. Without
    /// a source of memberships (customer host without a database) nobody is admitted by one.
    /// </summary>
    private async Task<string?> GetAdminDenialReasonAsync(User? user, CancellationToken cancellationToken)
    {
        if (user is null) return "UnknownUser";
        if (!user.IsActive) return "InactiveUser";
        var roles = await GetRoleCodesAsync(user.Id, cancellationToken);
        if (roles.Any(RoleCodes.Portal.Contains)) return null;
        return partnerMembers is not null && (await partnerMembers.ListActiveMembershipsAsync(user.Id, cancellationToken)).Count > 0
            ? null : "NoPortalRole";
    }

    private static CurrentUser ToCurrentUser(User user, Session session, IReadOnlyList<string> roles) =>
        new(user.Id, user.DisplayName, RoleCodes.PrimaryScope(roles), session.Id, roles);

    private static string Mask(string phone) => PhoneMasking.Mask(phone);
}

public static class PasswordHash
{
    public static string Hash(string value)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(value, salt, 120_000, HashAlgorithmName.SHA256, 32);
        return $"{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string value, string encoded)
    {
        var parts = encoded.Split('.');
        if (parts.Length != 2) return false;
        var salt = Convert.FromBase64String(parts[0]);
        var expected = Convert.FromBase64String(parts[1]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(value, salt, 120_000, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
