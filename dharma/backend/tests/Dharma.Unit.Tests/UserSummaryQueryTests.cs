using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Identity.Infrastructure;

namespace Dharma.Unit.Tests;

/// <summary>The Identity contract other modules use to show a user: masked phone, one batch, unknown ids left out.</summary>
public sealed class UserSummaryQueryTests : IDisposable
{
    private readonly InMemoryIdentityStore identity = new();

    [Fact]
    public async Task Summaries_MaskThePhoneLikeTheUsersPage_AndCarryNameAndActiveFlag()
    {
        var asha = await SeedAsync("+919876543210", "Asha", active: true);
        var ravi = await SeedAsync("+919800000001", null, active: false);

        var summaries = await new UserSummaryQuery(identity).GetUserSummariesAsync([asha, ravi]);

        Assert.Equal(("Asha", "+91******3210", true), (summaries[asha].DisplayName, summaries[asha].MaskedPhone, summaries[asha].IsActive));
        Assert.Equal(((string?)null, "+91******0001", false), (summaries[ravi].DisplayName, summaries[ravi].MaskedPhone, summaries[ravi].IsActive));
        Assert.Equal(RoleManagementService.MaskPhone("+919876543210"), summaries[asha].MaskedPhone);
        Assert.DoesNotContain(summaries.Values, summary => summary.MaskedPhone.Contains("98765432", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UnknownIds_AreLeftOut_AndDuplicatesAndEmptyIdsAreIgnored()
    {
        var known = await SeedAsync("+919800000002", "Known", active: true);
        var store = new CountingStore(identity);

        var summaries = await new UserSummaryQuery(store).GetUserSummariesAsync([known, known, Guid.NewGuid(), Guid.Empty]);

        Assert.Equal([known], summaries.Keys);
        // One read, for the known id once and the unknown id; the empty id is dropped before the read.
        var request = Assert.Single(store.Requests);
        Assert.Equal(2, request.Count);
    }

    [Fact]
    public async Task NoIds_ReadNothing()
    {
        var store = new CountingStore(identity);

        Assert.Empty(await new UserSummaryQuery(store).GetUserSummariesAsync([]));
        Assert.Empty(await new UserSummaryQuery(store).GetUserSummariesAsync([Guid.Empty]));
        Assert.Empty(store.Requests);
    }

    public void Dispose() => identity.Dispose();

    private async Task<Guid> SeedAsync(string phone, string? name, bool active)
    {
        var user = new User { Phone = new PhoneNumber(phone), DisplayName = name, IsActive = active };
        await identity.SaveUserAsync(user, default);
        return user.Id;
    }

    /// <summary>Records each batch; every other member is never used by <see cref="UserSummaryQuery"/>.</summary>
    private sealed class CountingStore(InMemoryIdentityStore inner) : IRoleAdministrationStore
    {
        public List<IReadOnlyCollection<Guid>> Requests { get; } = [];

        public Task<IReadOnlyList<UserSummarySnapshot>> GetUserSummariesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
        {
            Requests.Add(userIds);
            return inner.GetUserSummariesAsync(userIds, cancellationToken);
        }

        public Task<IAsyncDisposable> LockRoleAssignmentsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> RoleAssignmentLockRowExistsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<UserAccessSnapshot?> GetUserAccessAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<LockedUserAccess?> GetUserAccessForShareAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<UserAccessPage> ListUsersAsync(AdminUserQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<int> CountActiveUsersWithRoleAsync(string roleCode, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StageRoleAssignmentAsync(Guid userId, Role role, DateTimeOffset assignedAt, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StageRoleRemovalAsync(Guid userId, Role role, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
