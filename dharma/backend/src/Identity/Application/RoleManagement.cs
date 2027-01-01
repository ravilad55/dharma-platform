using System.Security.Cryptography;
using System.Text;
using Dharma.Identity.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.Logging;

namespace Dharma.Identity.Application;

/// <summary>A role the role-management API can grant or remove.</summary>
public sealed record ManagedRoleDto(string Code, string? Description);

/// <summary>
/// A user as the role-management API shows it. The phone number is masked; <see cref="Version"/>
/// changes whenever the user's roles change and is sent back in <c>If-Match</c>.
/// </summary>
public sealed record AdminUserDto(Guid Id, string? DisplayName, string MaskedPhone, bool IsActive, IReadOnlyList<string> Roles, DateTimeOffset CreatedAtUtc, string Version);

public sealed record AdminUserPage(IReadOnlyList<AdminUserDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>A user and their current role codes, read for role management.</summary>
public sealed record UserAccessSnapshot(Guid Id, string? DisplayName, string PhoneNormalized, bool IsActive, DateTimeOffset CreatedAtUtc, IReadOnlyList<string> RoleCodes);

public sealed record UserAccessPage(IReadOnlyList<UserAccessSnapshot> Items, int TotalCount);

/// <summary>A user's active flag and current role codes, read under lock for an authorization decision.</summary>
public sealed record LockedUserAccess(bool IsActive, IReadOnlyList<string> RoleCodes);

/// <summary>A user's name, phone and active flag, read in batches for <see cref="UserSummaryQuery"/>, which masks the phone.</summary>
public sealed record UserSummarySnapshot(Guid Id, string? DisplayName, string PhoneNormalized, bool IsActive);

public enum AdminUserSort
{
    CreatedNewest,
    CreatedOldest,
    NameAscending,
    NameDescending
}

public sealed record AdminUserQuery
{
    public const int MaxPageSize = 100;
    public const int MaxSearchLength = 100;

    public int Page { get; }
    public int PageSize { get; }
    /// <summary>Exact phone match when the search is a phone number; otherwise a display-name match.</summary>
    public string? PhoneSearch { get; }
    public string? NameSearch { get; }
    public string? RoleCode { get; }
    public AdminUserSort Sort { get; }
    public int Skip => (Page - 1) * PageSize;

    private AdminUserQuery(int page, int pageSize, string? phoneSearch, string? nameSearch, string? roleCode, AdminUserSort sort)
    {
        Page = page;
        PageSize = pageSize;
        PhoneSearch = phoneSearch;
        NameSearch = nameSearch;
        RoleCode = roleCode;
        Sort = sort;
    }

    public static AdminUserQuery Create(int page = 1, int pageSize = 20, string? search = null, string? role = null, string? sort = null)
    {
        if (page < 1 || pageSize is < 1 or > MaxPageSize)
            throw new RoleManagementException("users_query_invalid", 400, "Use page >= 1 and pageSize between 1 and 100.");
        if (!Paging.OffsetFits(page, pageSize))
            throw new RoleManagementException("users_query_invalid", 400, Paging.PageTooLargeMessage);
        var term = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        if (term?.Length > MaxSearchLength)
            throw new RoleManagementException("users_query_invalid", 400, "Use a search term of at most 100 characters.");
        var roleCode = string.IsNullOrWhiteSpace(role) ? null : role.Trim().ToUpperInvariant();
        if (roleCode is not null && roleCode is not (RoleCodes.Admin or RoleCodes.PoojaShop or RoleCodes.Customer or RoleCodes.ContentApprover or RoleCodes.BookingContact))
            throw new RoleManagementException("users_query_invalid", 400, "Unknown role filter.");
        AdminUserSort parsedSort;
        if (string.IsNullOrWhiteSpace(sort)) parsedSort = AdminUserSort.CreatedNewest;
        else if (!SortNames.TryGetValue(sort.Trim(), out parsedSort))
            throw new RoleManagementException("users_query_invalid", 400, "Use sort createdAt, -createdAt, name or -name.");

        string? phone = null;
        string? name = null;
        if (term is not null)
        {
            if (term.StartsWith('+') && PhoneNumber.TryCreate(term, out var parsed)) phone = parsed!.Normalized;
            else name = term;
        }
        return new AdminUserQuery(page, pageSize, phone, name, roleCode, parsedSort);
    }

    private static readonly Dictionary<string, AdminUserSort> SortNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["-createdAt"] = AdminUserSort.CreatedNewest,
        ["createdAt"] = AdminUserSort.CreatedOldest,
        ["name"] = AdminUserSort.NameAscending,
        ["-name"] = AdminUserSort.NameDescending
    };
}

/// <summary>A refused or invalid role-management request. <see cref="Audited"/> refusals are written to the audit trail.</summary>
public sealed class RoleManagementException(string code, int status, string message, bool audited = false) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
    public bool Audited { get; } = audited;
}

/// <summary>Role data access for role management. Changes are staged and committed by the caller's transaction.</summary>
public interface IRoleAdministrationStore
{
    /// <summary>
    /// Serializes role changes until the surrounding transaction ends (row lock on the ADMIN role in
    /// MySQL), so concurrent requests cannot both pass the last-administrator check.
    /// </summary>
    Task<IAsyncDisposable> LockRoleAssignmentsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Whether the row that <see cref="LockRoleAssignmentsAsync"/> locks exists. Without it the MySQL
    /// lock is only a gap lock, which does not serialize role changes, so callers that rely on the
    /// lock must refuse to continue.
    /// </summary>
    Task<bool> RoleAssignmentLockRowExistsAsync(CancellationToken cancellationToken);

    Task<UserAccessSnapshot?> GetUserAccessAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// The user's active flag and role codes, read with locking reads inside the current transaction
    /// (MySQL <c>FOR SHARE</c>): always the latest committed values, whatever the transaction read
    /// earlier, and protected from change until it ends. Null when the user does not exist.
    /// </summary>
    Task<LockedUserAccess?> GetUserAccessForShareAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Those of <paramref name="userIds"/> that exist (unknown ids are left out), in one read.</summary>
    Task<IReadOnlyList<UserSummarySnapshot>> GetUserSummariesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);
    Task<UserAccessPage> ListUsersAsync(AdminUserQuery query, CancellationToken cancellationToken);
    Task<int> CountActiveUsersWithRoleAsync(string roleCode, CancellationToken cancellationToken);
    /// <summary>Stages the role row if it is missing, then the assignment.</summary>
    Task StageRoleAssignmentAsync(Guid userId, Role role, DateTimeOffset assignedAt, CancellationToken cancellationToken);
    Task StageRoleRemovalAsync(Guid userId, Role role, CancellationToken cancellationToken);
}

public interface IRoleManagementService
{
    IReadOnlyList<ManagedRoleDto> ListManageableRoles();
    Task<AdminUserPage> ListUsersAsync(AdminUserQuery query, CancellationToken cancellationToken = default);
    Task<AdminUserDto?> GetUserAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<AdminUserDto> AssignRoleAsync(AuditActor actor, Guid userId, string roleCode, string? expectedVersion, CancellationToken cancellationToken = default);
    Task<AdminUserDto> RemoveRoleAsync(AuditActor actor, Guid userId, string roleCode, string? expectedVersion, CancellationToken cancellationToken = default);
}

/// <summary>
/// Grants and removes the ADMIN, POOJA_SHOP, CONTENT_APPROVER and BOOKING_CONTACT roles. Rules, all checked on the server:
/// <list type="bullet">
/// <item>Only an active ADMIN may change roles (the API policy, re-checked inside the transaction).</item>
/// <item>Nobody grants roles to themselves. Removing one of your own roles is allowed, so an
/// administrator can step down, but never if that would leave no active ADMIN.</item>
/// <item>CUSTOMER is not managed here: customers get it by signing up.</item>
/// <item>The last active ADMIN cannot lose the role.</item>
/// <item>ADMIN cannot be granted to a deactivated account.</item>
/// <item><c>If-Match</c> must name the user's current role version, so a stale screen cannot overwrite a newer change.</item>
/// </list>
/// Every change is audited in the same transaction. Refusals and failures are audited separately and
/// change nothing. The admin API re-reads roles on each request, so a change applies on the user's
/// next request.
/// </summary>
public sealed partial class RoleManagementService(
    IRoleAdministrationStore store,
    IShopOwnershipQuery shopOwnership,
    IAdminAuditTrail auditTrail,
    ITransactionBoundary transactionBoundary,
    TimeProvider clock,
    ILogger<RoleManagementService> logger) : IRoleManagementService
{
    public const string AssignAction = "identity.role.assign";
    public const string RemoveAction = "identity.role.remove";
    public const string TargetType = "user";

    private static readonly IReadOnlyDictionary<string, Role> Manageable = new Dictionary<string, Role>(StringComparer.Ordinal)
    {
        [RoleCodes.Admin] = Role.Admin,
        [RoleCodes.PoojaShop] = Role.PoojaShop,
        [RoleCodes.ContentApprover] = Role.ContentApprover,
        [RoleCodes.BookingContact] = Role.BookingContact
    };

    public IReadOnlyList<ManagedRoleDto> ListManageableRoles() =>
        Manageable.Values.Select(role => new ManagedRoleDto(role.Code, role.Description)).ToArray();

    public async Task<AdminUserPage> ListUsersAsync(AdminUserQuery query, CancellationToken cancellationToken = default)
    {
        var page = await store.ListUsersAsync(query, cancellationToken);
        return new AdminUserPage(page.Items.Select(ToDto).ToArray(), query.Page, query.PageSize, page.TotalCount);
    }

    public async Task<AdminUserDto?> GetUserAsync(Guid userId, CancellationToken cancellationToken = default) =>
        await store.GetUserAccessAsync(userId, cancellationToken) is { } user ? ToDto(user) : null;

    public Task<AdminUserDto> AssignRoleAsync(AuditActor actor, Guid userId, string roleCode, string? expectedVersion, CancellationToken cancellationToken = default) =>
        ChangeAsync(actor, userId, roleCode, expectedVersion, assign: true, cancellationToken);

    public Task<AdminUserDto> RemoveRoleAsync(AuditActor actor, Guid userId, string roleCode, string? expectedVersion, CancellationToken cancellationToken = default) =>
        ChangeAsync(actor, userId, roleCode, expectedVersion, assign: false, cancellationToken);

    /// <summary>The user's role version: a short hash of the sorted role codes.</summary>
    public static string VersionOf(IEnumerable<string> roleCodes)
    {
        var canonical = string.Join('|', roleCodes.Order(StringComparer.Ordinal));
        return "r1-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))[..16].ToLowerInvariant();
    }

    /// <summary>Shows the country code and the last four digits only, e.g. <c>+91******3210</c>.</summary>
    public static string MaskPhone(string phone) =>
        phone.Length <= 7 ? new string('*', phone.Length) : phone[..3] + new string('*', phone.Length - 7) + phone[^4..];

    private async Task<AdminUserDto> ChangeAsync(AuditActor actor, Guid userId, string roleCode, string? expectedVersion, bool assign, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var code = roleCode?.Trim().ToUpperInvariant() ?? string.Empty;
        if (!Manageable.TryGetValue(code, out var role))
            throw new RoleManagementException("role_not_manageable", 400, "Only ADMIN, POOJA_SHOP, CONTENT_APPROVER and BOOKING_CONTACT can be granted or removed here.");
        if (string.IsNullOrWhiteSpace(expectedVersion))
            throw new RoleManagementException("precondition_required", 428, "Send the user's current version in the If-Match header.");

        var action = assign ? AssignAction : RemoveAction;
        try
        {
            // Self-service grants are refused before any data is read.
            if (assign && actor.UserId == userId)
                throw Denied("self_grant_forbidden", 403, "You cannot grant roles to yourself. Ask another administrator.");

            AdminUserDto? result = null;
            await transactionBoundary.ExecuteAsync(async ct =>
            {
                await using var roleLock = await store.LockRoleAssignmentsAsync(ct);

                // Re-checked under the lock: an administrator demoted or deactivated a moment ago cannot act.
                var actorAccess = await store.GetUserAccessAsync(actor.UserId, ct);
                if (actorAccess is null || !actorAccess.IsActive || !actorAccess.RoleCodes.Contains(RoleCodes.Admin))
                    throw Denied("actor_not_admin", 403, "Only an active administrator can change roles.");

                var target = await store.GetUserAccessAsync(userId, ct)
                    ?? throw new RoleManagementException("user_not_found", 404, "The user was not found.");
                if (!string.Equals(VersionOf(target.RoleCodes), NormalizeVersion(expectedVersion), StringComparison.Ordinal))
                    throw Denied("version_mismatch", 412, "The user's roles changed since you loaded them. Reload and try again.");

                var holds = target.RoleCodes.Contains(code);
                if (assign == holds)
                {
                    // Already in the requested state: nothing changes and nothing is audited.
                    result = ToDto(target);
                    return;
                }

                if (assign && !target.IsActive)
                    throw Denied("user_inactive", 409, "Roles cannot be granted to a deactivated account.");
                if (!assign && code == RoleCodes.Admin && target.IsActive
                    && await store.CountActiveUsersWithRoleAsync(RoleCodes.Admin, ct) <= 1)
                    throw Denied("last_admin", 409, "This is the last active administrator. Grant ADMIN to someone else first.");
                // A shop owner keeps POOJA_SHOP until every shop they own is reassigned (approved Phase 0 decision 4).
                if (!assign && code == RoleCodes.PoojaShop
                    && await shopOwnership.CountShopsOwnedByAsync(userId, ct) > 0)
                    throw Denied("owns_shops", 409, "This user still owns a shop. Reassign or transfer the shop first.");

                var now = clock.GetUtcNow();
                if (assign) await store.StageRoleAssignmentAsync(userId, role, now, ct);
                else await store.StageRoleRemovalAsync(userId, role, ct);

                var after = assign ? target.RoleCodes.Append(code).ToArray() : target.RoleCodes.Where(r => r != code).ToArray();
                auditTrail.Stage(AdminAuditEntry.Create(actor, action, TargetType, userId.ToString(), AdminAuditOutcome.Succeeded, now,
                    before: RoleValues(target.RoleCodes, code), after: RoleValues(after, code)));
                result = ToDto(target with { RoleCodes = after });
            }, cancellationToken);
            return result!;
        }
        catch (RoleManagementException exception) when (exception.Audited)
        {
            await WriteOutcomeAsync(actor, action, userId, code, AdminAuditOutcome.Denied, exception.Code);
            throw;
        }
        catch (Exception exception) when (exception is not RoleManagementException and not OperationCanceledException)
        {
            await WriteOutcomeAsync(actor, action, userId, code, AdminAuditOutcome.Failed, "unexpected_error");
            throw;
        }
    }

    private static RoleManagementException Denied(string code, int status, string message) => new(code, status, message, audited: true);

    private static string NormalizeVersion(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.StartsWith("W/", StringComparison.Ordinal)) trimmed = trimmed[2..];
        return trimmed.Trim('"');
    }

    private static Dictionary<string, string?> RoleValues(IEnumerable<string> roles, string changedRole) => new(StringComparer.Ordinal)
    {
        ["roles"] = string.Join(',', roles.Order(StringComparer.Ordinal)),
        ["role"] = changedRole
    };

    // Denials and failures are recorded outside the rolled-back transaction. A failure to write the
    // record is logged and never hides the original outcome from the caller.
    private async Task WriteOutcomeAsync(AuditActor actor, string action, Guid userId, string code, AdminAuditOutcome outcome, string reason)
    {
        try
        {
            await auditTrail.WriteIndependentlyAsync(AdminAuditEntry.Create(actor, action, TargetType, userId.ToString(), outcome, clock.GetUtcNow(), reason,
                after: new Dictionary<string, string?>(StringComparer.Ordinal) { ["role"] = code }), CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogAuditWriteFailed(logger, action, outcome.ToString(), exception);
        }
    }

    private static AdminUserDto ToDto(UserAccessSnapshot user)
    {
        var roles = user.RoleCodes.Order(StringComparer.Ordinal).ToArray();
        return new AdminUserDto(user.Id, user.DisplayName, MaskPhone(user.PhoneNormalized), user.IsActive, roles, user.CreatedAtUtc, VersionOf(roles));
    }

    [LoggerMessage(EventId = 3001, Level = LogLevel.Error, Message = "Could not write the {Outcome} audit record for {Action}.")]
    private static partial void LogAuditWriteFailed(ILogger logger, string action, string outcome, Exception exception);
}
