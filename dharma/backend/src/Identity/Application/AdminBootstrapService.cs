using Dharma.Identity.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Identity.Application;

public enum AdminBootstrapOutcome
{
    /// <summary>A new account was created and given the ADMIN role.</summary>
    Created,
    /// <summary>This phone already belongs to an administrator; nothing was changed.</summary>
    AlreadyBootstrapped,
    /// <summary>Another administrator exists; bootstrap is no longer allowed.</summary>
    AdminAlreadyExists,
    /// <summary>The phone belongs to an existing account, which bootstrap never promotes.</summary>
    ExistingAccountNotEligible,
    InvalidInput,
    /// <summary>Another bootstrap run holds the lock.</summary>
    Busy
}

public sealed record AdminBootstrapResult(AdminBootstrapOutcome Outcome, Guid? UserId, string Message)
{
    public bool Succeeded => Outcome is AdminBootstrapOutcome.Created or AdminBootstrapOutcome.AlreadyBootstrapped;
}

/// <summary>
/// Creates the first platform administrator. It is run by an operator as a one-off command with the
/// deployment's own database credentials (see <c>bootstrap-admin</c> in Dharma.Admin.Api); there is no HTTP
/// endpoint for it.
/// <list type="bullet">
/// <item>It works only while no account holds ADMIN. Once one does, later administrators need a
/// separately approved role-management feature.</item>
/// <item>It always creates a new, dedicated account. An existing account, such as a customer, is
/// never promoted.</item>
/// <item>Running it again with the same phone changes nothing and reports success.</item>
/// <item>Every outcome, refusals included, is written to <c>auth_audit_events</c>.</item>
/// <item>The ADMIN grant and the refusals are also written to <c>admin_audit_events</c>, in the same
/// transaction, with the system operator as the actor (approved Phase 0 decision 5).</item>
/// </list>
/// </summary>
public sealed class AdminBootstrapService(
    IIdentityStore store,
    IAuditPublisher auditPublisher,
    IDistributedLock distributedLock,
    ITransactionBoundary transactionBoundary,
    IAdminAuditTrail adminAuditTrail,
    TimeProvider? clock = null)
{
    public const int MaxDisplayNameLength = 200;
    public const string AuditAction = "identity.admin.bootstrap";
    private const string LockKey = "identity:admin-bootstrap";

    public async Task<AdminBootstrapResult> BootstrapAsync(string? phoneNumber, string? displayName, CancellationToken cancellationToken = default)
    {
        if (!PhoneNumber.TryCreate(phoneNumber, out var phone))
            return new(AdminBootstrapOutcome.InvalidInput, null, "The phone number must be in E.164 format, for example +919876543210.");

        var name = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim();
        if (name?.Length > MaxDisplayNameLength)
            return new(AdminBootstrapOutcome.InvalidInput, null, $"The display name must be at most {MaxDisplayNameLength} characters.");

        await using var lease = await distributedLock.TryAcquireAsync(LockKey, TimeSpan.FromSeconds(30), cancellationToken);
        if (lease is null)
            return new(AdminBootstrapOutcome.Busy, null, "Another bootstrap run is in progress. Try again later.");

        AdminBootstrapResult? result = null;
        var actor = AuditActor.SystemOperator();
        await transactionBoundary.ExecuteAsync(async ct =>
        {
            var existing = await store.GetUserByPhoneAsync(phone!.Normalized, ct);

            if (await store.AnyUserHasRoleAsync(RoleCodes.Admin, ct))
            {
                var isSameAdmin = existing is not null
                    && (await store.GetUserRolesAsync(existing.Id, ct)).Any(role => role.Code == RoleCodes.Admin);
                result = isSameAdmin
                    ? new(AdminBootstrapOutcome.AlreadyBootstrapped, existing!.Id, "This phone number already belongs to an administrator. Nothing was changed.")
                    : new(AdminBootstrapOutcome.AdminAlreadyExists, null, "An administrator already exists. Bootstrap is disabled.");
                await AuditAsync(isSameAdmin ? "Skipped" : "Refused", isSameAdmin ? null : "AdminAlreadyExists", existing?.Id, phone, ct);
                // A repeat run changes nothing, so only the refusal is an administrative event.
                if (!isSameAdmin) StageAdminAudit(actor, existing?.Id, AdminAuditOutcome.Denied, "admin_already_exists");
                return;
            }

            if (existing is not null)
            {
                result = new(AdminBootstrapOutcome.ExistingAccountNotEligible, null,
                    "An account with this phone number already exists and cannot be promoted. Use a phone number with no Dharma account.");
                await AuditAsync("Refused", "ExistingAccount", existing.Id, phone, ct);
                StageAdminAudit(actor, existing.Id, AdminAuditOutcome.Denied, "existing_account");
                return;
            }

            var user = new User { Phone = phone, DisplayName = name };
            await store.SaveUserAsync(user, ct);

            var adminRole = await store.GetRoleByCodeAsync(RoleCodes.Admin, ct);
            if (adminRole is null)
            {
                adminRole = Role.Admin;
                await store.SaveRoleAsync(adminRole, ct);
            }

            await store.SaveUserRoleAsync(new UserRole { UserId = user.Id, RoleId = adminRole.Id }, ct);
            await AuditAsync("Success", null, user.Id, phone, ct);
            StageAdminAudit(actor, user.Id, AdminAuditOutcome.Succeeded, null);
            result = new(AdminBootstrapOutcome.Created, user.Id, "Administrator account created.");
        }, cancellationToken);

        return result!;
    }

    // Role codes only: the phone number and display name are not recorded.
    private void StageAdminAudit(AuditActor actor, Guid? userId, AdminAuditOutcome outcome, string? reason) =>
        adminAuditTrail.Stage(AdminAuditEntry.Create(
            actor, AuditAction, "user", userId?.ToString() ?? "unknown", outcome, (clock ?? TimeProvider.System).GetUtcNow(), reason,
            after: outcome == AdminAuditOutcome.Succeeded
                ? new Dictionary<string, string?>(StringComparer.Ordinal) { ["roles"] = RoleCodes.Admin, ["role"] = RoleCodes.Admin }
                : null));

    private Task AuditAsync(string outcome, string? reason, Guid? userId, PhoneNumber phone, CancellationToken cancellationToken) =>
        auditPublisher.PublishAsync(new AuthAuditEvent
        {
            EventType = "AdminBootstrap",
            UserId = userId,
            Outcome = outcome,
            Reason = reason,
            CorrelationId = Guid.NewGuid().ToString(),
            SafeMetadata = PhoneMasking.Mask(phone.Normalized)
        }, cancellationToken);
}

internal static class PhoneMasking
{
    public static string Mask(string phone) => phone.Length < 7 ? "***" : $"{phone[..3]}****{phone[^2..]}";
}
