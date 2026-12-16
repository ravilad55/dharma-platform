using Dharma.SharedKernel.Abstractions;

namespace Dharma.Identity.Application;

/// <summary>
/// <see cref="IUserSummaryQuery"/> over the role-management store. Phones are masked here, with the
/// same masking as the Users page, so other modules only ever receive the masked form.
/// </summary>
public sealed class UserSummaryQuery(IRoleAdministrationStore store) : IUserSummaryQuery
{
    private static readonly IReadOnlyDictionary<Guid, UserSummary> None = new Dictionary<Guid, UserSummary>();

    public async Task<IReadOnlyDictionary<Guid, UserSummary>> GetUserSummariesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        var ids = userIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0) return None;
        var users = await store.GetUserSummariesAsync(ids, cancellationToken);
        return users.ToDictionary(
            user => user.Id,
            user => new UserSummary(user.Id, user.DisplayName, RoleManagementService.MaskPhone(user.PhoneNormalized), user.IsActive));
    }
}
