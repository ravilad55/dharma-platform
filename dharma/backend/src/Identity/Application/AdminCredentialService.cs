using Dharma.Identity.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Identity.Application;

public enum AdminCredentialOutcome
{
    /// <summary>A username and password were given to an administrator that had none.</summary>
    Assigned,
    /// <summary>The administrator's password was replaced and every session of the account was revoked.</summary>
    Rotated,
    InvalidInput,
    /// <summary>No account matches the phone number, user id or username given.</summary>
    NotFound,
    /// <summary>The account is inactive or does not hold the ADMIN role. Nobody is ever promoted.</summary>
    NotEligible,
    /// <summary>Another account already uses this username (compared without case).</summary>
    UsernameTaken,
    /// <summary>The administrator already has a username; use rotation to change the password.</summary>
    AlreadyAssigned,
    /// <summary>Another credential command holds the lock.</summary>
    Busy
}

public sealed record AdminCredentialResult(AdminCredentialOutcome Outcome, Guid? UserId, string Message)
{
    public bool Succeeded => Outcome is AdminCredentialOutcome.Assigned or AdminCredentialOutcome.Rotated;
}

/// <summary>
/// Gives an existing administrator a username and password, and rotates the password. Run by an
/// operator through the <c>admin-credentials</c> command of Dharma.Admin.Api; there is no HTTP endpoint.
/// <list type="bullet">
/// <item>Only an existing, active account that already holds ADMIN. A customer or shop owner is refused,
/// never promoted.</item>
/// <item>Usernames are unique without regard to case; the database enforces it as well.</item>
/// <item>A rotation revokes every session of the account, so a leaked password or session stops working.</item>
/// <item>Every outcome, refusals included, is audited in <c>auth_audit_events</c> and <c>admin_audit_events</c>
/// with the system operator as actor. Passwords and hashes are never audited, printed or logged.</item>
/// </list>
/// </summary>
public sealed class AdminCredentialService(
    IIdentityStore store,
    IPasswordCredentialStore credentials,
    ICredentialHasher hasher,
    IAuditPublisher auditPublisher,
    IDistributedLock distributedLock,
    ITransactionBoundary transactionBoundary,
    IAdminAuditTrail adminAuditTrail,
    TimeProvider? clock = null)
{
    public const string AssignAuditAction = "identity.admin.credentials.assign";
    public const string RotateAuditAction = "identity.admin.password.rotate";
    private const string LockKey = "identity:admin-credentials";

    private TimeProvider Clock => clock ?? TimeProvider.System;

    /// <summary>Identify the administrator by exactly one of <paramref name="phoneNumber"/> and <paramref name="userId"/>.</summary>
    public async Task<AdminCredentialResult> AssignAsync(string? phoneNumber, Guid? userId, string? username, string? password, CancellationToken cancellationToken = default)
    {
        if ((phoneNumber is null) == (userId is null))
            return Invalid("Give either a phone number or a user id, not both.");
        PhoneNumber? phone = null;
        if (phoneNumber is not null && !PhoneNumber.TryCreate(phoneNumber, out phone))
            return Invalid("The phone number must be in E.164 format, for example +919876543210.");
        if (!Username.TryCreate(username, out var name, out var normalized))
            return Invalid($"The username must be {Username.MinLength}–{Username.MaxLength} characters: letters, digits, '.', '_' or '-', starting and ending with a letter or digit.");
        if (PasswordPolicy.Validate(password, name) is { } passwordProblem)
            return Invalid(passwordProblem);

        await using var lease = await distributedLock.TryAcquireAsync(LockKey, TimeSpan.FromSeconds(30), cancellationToken);
        if (lease is null) return new(AdminCredentialOutcome.Busy, null, "Another credential command is in progress. Try again later.");

        // Hashing is slow, so it happens before the transaction opens.
        var hash = hasher.Hash(password!);
        AdminCredentialResult? result = null;
        await transactionBoundary.ExecuteAsync(async ct =>
        {
            var user = phone is not null ? await store.GetUserByPhoneAsync(phone.Normalized, ct) : await store.GetUserAsync(userId!.Value, ct);
            if (user is null)
            {
                result = await RefuseAsync(AssignAuditAction, null, AdminCredentialOutcome.NotFound, "UnknownUser", "No account matches. Nothing was changed.", ct);
                return;
            }

            if (await GetDenialAsync(user, ct) is { } denial)
            {
                result = await RefuseAsync(AssignAuditAction, user.Id, AdminCredentialOutcome.NotEligible, denial,
                    "Only an active account that already holds the ADMIN role can receive a username and password. Nothing was changed.", ct);
                return;
            }

            if (await credentials.GetByUserIdAsync(user.Id, ct) is not null)
            {
                result = await RefuseAsync(AssignAuditAction, user.Id, AdminCredentialOutcome.AlreadyAssigned, "AlreadyAssigned",
                    "This administrator already has a username. Use 'rotate' to set a new password. Nothing was changed.", ct);
                return;
            }

            if (await credentials.GetByNormalizedUsernameAsync(normalized!, ct) is not null)
            {
                result = await RefuseAsync(AssignAuditAction, user.Id, AdminCredentialOutcome.UsernameTaken, "UsernameTaken",
                    "This username is already in use. Choose another. Nothing was changed.", ct);
                return;
            }

            var now = Clock.GetUtcNow();
            await credentials.SaveAsync(new PasswordCredential
            {
                UserId = user.Id,
                Username = name!,
                NormalizedUsername = normalized!,
                PasswordHash = hash,
                CreatedAt = now,
                UpdatedAt = now,
                PasswordChangedAt = now
            }, ct);
            await auditPublisher.PublishAsync(NewAudit("AdminCredentialsAssigned", user.Id, "Success", null), ct);
            adminAuditTrail.Stage(AdminAuditEntry.Create(AuditActor.SystemOperator(), AssignAuditAction, "user", user.Id.ToString(),
                AdminAuditOutcome.Succeeded, now, after: new Dictionary<string, string?>(StringComparer.Ordinal) { ["username"] = name }));
            result = new(AdminCredentialOutcome.Assigned, user.Id, "Username and password assigned.");
        }, cancellationToken);

        return result!;
    }

    /// <summary>Replaces the password of the administrator with this username and revokes all of the account's sessions.</summary>
    public async Task<AdminCredentialResult> RotatePasswordAsync(string? username, string? newPassword, CancellationToken cancellationToken = default)
    {
        var trimmed = username?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > Username.MaxLength)
            return Invalid("Give the administrator's username.");
        if (PasswordPolicy.Validate(newPassword, trimmed) is { } passwordProblem)
            return Invalid(passwordProblem);

        await using var lease = await distributedLock.TryAcquireAsync(LockKey, TimeSpan.FromSeconds(30), cancellationToken);
        if (lease is null) return new(AdminCredentialOutcome.Busy, null, "Another credential command is in progress. Try again later.");

        var hash = hasher.Hash(newPassword!);
        AdminCredentialResult? result = null;
        await transactionBoundary.ExecuteAsync(async ct =>
        {
            var credential = await credentials.GetByNormalizedUsernameAsync(Username.Normalize(trimmed), ct);
            var user = credential is null ? null : await store.GetUserAsync(credential.UserId, ct);
            if (credential is null || user is null)
            {
                result = await RefuseAsync(RotateAuditAction, null, AdminCredentialOutcome.NotFound, "UnknownUsername", "No administrator has this username. Nothing was changed.", ct);
                return;
            }

            if (await GetDenialAsync(user, ct) is { } denial)
            {
                result = await RefuseAsync(RotateAuditAction, user.Id, AdminCredentialOutcome.NotEligible, denial,
                    "The account is inactive or no longer holds the ADMIN role. Nothing was changed.", ct);
                return;
            }

            var now = Clock.GetUtcNow();
            credential.PasswordHash = hash;
            credential.UpdatedAt = now;
            credential.PasswordChangedAt = now;
            await credentials.SaveAsync(credential, ct);

            var revoked = 0;
            foreach (var session in await store.GetSessionsAsync(user.Id, ct))
            {
                if (!session.IsActive(now)) continue;
                session.Revoke();
                await store.SaveSessionAsync(session, ct);
                revoked++;
            }

            await auditPublisher.PublishAsync(NewAudit("AdminPasswordRotated", user.Id, "Success", null), ct);
            adminAuditTrail.Stage(AdminAuditEntry.Create(AuditActor.SystemOperator(), RotateAuditAction, "user", user.Id.ToString(),
                AdminAuditOutcome.Succeeded, now, after: new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["sessionsRevoked"] = revoked.ToString(System.Globalization.CultureInfo.InvariantCulture)
                }));
            result = new(AdminCredentialOutcome.Rotated, user.Id, $"Password changed. {revoked} active session(s) revoked.");
        }, cancellationToken);

        return result!;
    }

    private static AdminCredentialResult Invalid(string message) => new(AdminCredentialOutcome.InvalidInput, null, message);

    private async Task<string?> GetDenialAsync(User user, CancellationToken cancellationToken)
    {
        if (!user.IsActive) return "InactiveUser";
        var roles = await store.GetUserRolesAsync(user.Id, cancellationToken);
        return roles.Any(role => role.Code == RoleCodes.Admin) ? null : "NoAdminRole";
    }

    private async Task<AdminCredentialResult> RefuseAsync(string action, Guid? userId, AdminCredentialOutcome outcome, string reason, string message, CancellationToken cancellationToken)
    {
        await auditPublisher.PublishAsync(NewAudit(action == AssignAuditAction ? "AdminCredentialsAssigned" : "AdminPasswordRotated", userId, "Refused", reason), cancellationToken);
        adminAuditTrail.Stage(AdminAuditEntry.Create(AuditActor.SystemOperator(), action, "user", userId?.ToString() ?? "unknown",
            AdminAuditOutcome.Denied, Clock.GetUtcNow(), ToSnakeCase(reason)));
        return new(outcome, userId, message);
    }

    private static string ToSnakeCase(string reason) =>
        string.Concat(reason.Select((c, i) => char.IsUpper(c) ? (i == 0 ? "" : "_") + char.ToLowerInvariant(c) : c.ToString()));

    private AuthAuditEvent NewAudit(string eventType, Guid? userId, string outcome, string? reason) => new()
    {
        EventType = eventType,
        UserId = userId,
        Outcome = outcome,
        Reason = reason,
        CorrelationId = Guid.NewGuid().ToString(),
        OccurredAt = Clock.GetUtcNow(),
        SafeMetadata = "operator"
    };
}
