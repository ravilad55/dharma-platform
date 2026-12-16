using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Identity.Infrastructure;
using Dharma.Infrastructure.Auditing;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dharma.Unit.Tests;

/// <summary>
/// The shop-owner eligibility check over the in-memory role store, whose role-assignment lock is a
/// semaphore. The MySQL behaviour (row lock, locking reads) is covered by
/// <c>ShopOwnerEligibilityMySqlTests</c> in the Admin API tests.
/// </summary>
public sealed class ShopOwnerEligibilityTests : IDisposable
{
    private static readonly TimeSpan Blocked = TimeSpan.FromMilliseconds(300);
    private readonly InMemoryIdentityStore store = new();

    public void Dispose() => store.Dispose();

    [Fact]
    public async Task ActiveUserWithPoojaShop_IsEligible()
    {
        var owner = await SeedAsync("+919810000001", active: true, Role.Customer, Role.PoojaShop);

        await using var check = await new ShopOwnerEligibilityService(store).LockAndCheckAsync(owner);

        Assert.Equal(ShopOwnerEligibility.Eligible, check.Eligibility);
        Assert.True(check.IsEligible);
    }

    [Fact]
    public async Task InactiveUser_IsNotEligible_EvenWithPoojaShop()
    {
        var owner = await SeedAsync("+919810000002", active: false, Role.PoojaShop);

        await using var check = await new ShopOwnerEligibilityService(store).LockAndCheckAsync(owner);

        Assert.Equal(ShopOwnerEligibility.UserInactive, check.Eligibility);
        Assert.False(check.IsEligible);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UserWithoutPoojaShop_IsNotEligible(bool isAdmin)
    {
        var user = await SeedAsync("+919810000003", active: true, isAdmin ? [Role.Admin] : [Role.Customer]);

        await using var check = await new ShopOwnerEligibilityService(store).LockAndCheckAsync(user);

        Assert.Equal(ShopOwnerEligibility.MissingShopRole, check.Eligibility);
    }

    [Fact]
    public async Task UserWithNoRolesAtAll_IsNotEligible()
    {
        var user = await SeedAsync("+919810000004", active: true);

        await using var check = await new ShopOwnerEligibilityService(store).LockAndCheckAsync(user);

        Assert.Equal(ShopOwnerEligibility.MissingShopRole, check.Eligibility);
    }

    [Fact]
    public async Task UnknownOrEmptyUserId_IsUserNotFound()
    {
        var service = new ShopOwnerEligibilityService(store);

        await using (var unknown = await service.LockAndCheckAsync(Guid.NewGuid()))
            Assert.Equal(ShopOwnerEligibility.UserNotFound, unknown.Eligibility);
        await using (var empty = await service.LockAndCheckAsync(Guid.Empty))
            Assert.Equal(ShopOwnerEligibility.UserNotFound, empty.Eligibility);
    }

    [Fact]
    public async Task TheRoleLock_IsHeldUntilTheCheckIsDisposed()
    {
        var owner = await SeedAsync("+919810000005", active: true, Role.PoojaShop);
        var service = new ShopOwnerEligibilityService(store);

        var first = await service.LockAndCheckAsync(owner);
        var second = service.LockAndCheckAsync(owner);
        await Task.Delay(Blocked);
        Assert.False(second.IsCompleted);

        await first.DisposeAsync();
        await using var granted = await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(granted.IsEligible);
    }

    [Fact]
    public async Task RoleRemovalWaitsForTheOwnershipChange_ThenRefusesBecauseTheUserNowOwnsAShop()
    {
        var admin = await SeedAsync("+919810000006", active: true, Role.Admin);
        var owner = await SeedAsync("+919810000007", active: true, Role.PoojaShop);
        var shops = new MutableShopOwnership();
        var roles = RoleService(shops);

        // The ownership change: eligible under the lock, then (still under it) the shop is assigned.
        var check = await new ShopOwnerEligibilityService(store).LockAndCheckAsync(owner);
        Assert.True(check.IsEligible);
        var removal = roles.RemoveRoleAsync(new AuditActor(admin, Guid.NewGuid(), "race-1"), owner, RoleCodes.PoojaShop, RoleManagementService.VersionOf([RoleCodes.PoojaShop]));
        await Task.Delay(Blocked);
        Assert.False(removal.IsCompleted);
        shops.Owned[owner] = 1;
        await check.DisposeAsync(); // "commit"

        var refused = await Assert.ThrowsAsync<RoleManagementException>(() => removal.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("owns_shops", refused.Code);
        Assert.Equal([RoleCodes.PoojaShop], (await store.GetUserAccessAsync(owner, default))!.RoleCodes);
    }

    [Fact]
    public async Task OwnershipCheckWaitsForARoleRemovalInProgress_ThenSeesTheRoleGone()
    {
        var admin = await SeedAsync("+919810000008", active: true, Role.Admin);
        var owner = await SeedAsync("+919810000009", active: true, Role.PoojaShop);
        var gate = new GatedStore(store);
        var roles = new RoleManagementService(gate, new MutableShopOwnership(), new InMemoryAdminAuditTrail(),
            new NoOpTransactionBoundary(), TimeProvider.System, NullLogger<RoleManagementService>.Instance);

        // The removal takes the lock and passes its checks, then pauses before staging the change.
        var removal = roles.RemoveRoleAsync(new AuditActor(admin, Guid.NewGuid(), "race-2"), owner, RoleCodes.PoojaShop, RoleManagementService.VersionOf([RoleCodes.PoojaShop]));
        await gate.RemovalReached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var check = new ShopOwnerEligibilityService(store).LockAndCheckAsync(owner);
        await Task.Delay(Blocked);
        Assert.False(check.IsCompleted);

        gate.ReleaseRemoval.SetResult();
        await removal.WaitAsync(TimeSpan.FromSeconds(5));
        await using var result = await check.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ShopOwnerEligibility.MissingShopRole, result.Eligibility);
    }

    [Fact]
    public async Task MissingLockRow_FailsClosed_AndReleasesTheLock()
    {
        var owner = await SeedAsync("+919810000010", active: true, Role.PoojaShop);

        await Assert.ThrowsAsync<InvalidOperationException>(() => new ShopOwnerEligibilityService(new NoLockRowStore(store)).LockAndCheckAsync(owner));

        await using var next = await new ShopOwnerEligibilityService(store).LockAndCheckAsync(owner).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(next.IsEligible);
    }

    [Fact]
    public async Task AFailedRead_ReleasesTheLock()
    {
        var owner = await SeedAsync("+919810000011", active: true, Role.PoojaShop);

        await Assert.ThrowsAsync<TimeoutException>(() => new ShopOwnerEligibilityService(new FailingReadStore(store)).LockAndCheckAsync(owner));

        await using var next = await new ShopOwnerEligibilityService(store).LockAndCheckAsync(owner).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(next.IsEligible);
    }

    private RoleManagementService RoleService(IShopOwnershipQuery shops) =>
        new(store, shops, new InMemoryAdminAuditTrail(), new NoOpTransactionBoundary(), TimeProvider.System, NullLogger<RoleManagementService>.Instance);

    private async Task<Guid> SeedAsync(string phone, bool active, params Role[] roles)
    {
        var user = new User { Phone = new PhoneNumber(phone), IsActive = active };
        await store.SaveUserAsync(user, default);
        foreach (var role in roles)
        {
            await store.SaveRoleAsync(role, default);
            await store.SaveUserRoleAsync(new UserRole { UserId = user.Id, RoleId = role.Id }, default);
        }
        return user.Id;
    }

    private sealed class MutableShopOwnership : IShopOwnershipQuery
    {
        public Dictionary<Guid, int> Owned { get; } = [];

        public Task<int> CountShopsOwnedByAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Owned.GetValueOrDefault(userId));
    }

    /// <summary>Delegates everything; pauses a role removal after its checks, before it is staged.</summary>
    private sealed class GatedStore(InMemoryIdentityStore inner) : DelegatingStore(inner)
    {
        public TaskCompletionSource RemovalReached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseRemoval { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task StageRoleRemovalAsync(Guid userId, Role role, CancellationToken cancellationToken)
        {
            RemovalReached.SetResult();
            await ReleaseRemoval.Task;
            await base.StageRoleRemovalAsync(userId, role, cancellationToken);
        }
    }

    private sealed class NoLockRowStore(InMemoryIdentityStore inner) : DelegatingStore(inner)
    {
        public override Task<bool> RoleAssignmentLockRowExistsAsync(CancellationToken cancellationToken) => Task.FromResult(false);
    }

    private sealed class FailingReadStore(InMemoryIdentityStore inner) : DelegatingStore(inner)
    {
        public override Task<LockedUserAccess?> GetUserAccessForShareAsync(Guid userId, CancellationToken cancellationToken) => throw new TimeoutException("database timeout");
    }

    private abstract class DelegatingStore(IRoleAdministrationStore inner) : IRoleAdministrationStore
    {
        public Task<IAsyncDisposable> LockRoleAssignmentsAsync(CancellationToken cancellationToken) => inner.LockRoleAssignmentsAsync(cancellationToken);
        public virtual Task<bool> RoleAssignmentLockRowExistsAsync(CancellationToken cancellationToken) => inner.RoleAssignmentLockRowExistsAsync(cancellationToken);
        public Task<UserAccessSnapshot?> GetUserAccessAsync(Guid userId, CancellationToken cancellationToken) => inner.GetUserAccessAsync(userId, cancellationToken);
        public virtual Task<LockedUserAccess?> GetUserAccessForShareAsync(Guid userId, CancellationToken cancellationToken) => inner.GetUserAccessForShareAsync(userId, cancellationToken);
        public Task<IReadOnlyList<UserSummarySnapshot>> GetUserSummariesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) => inner.GetUserSummariesAsync(userIds, cancellationToken);
        public Task<UserAccessPage> ListUsersAsync(AdminUserQuery query, CancellationToken cancellationToken) => inner.ListUsersAsync(query, cancellationToken);
        public Task<int> CountActiveUsersWithRoleAsync(string roleCode, CancellationToken cancellationToken) => inner.CountActiveUsersWithRoleAsync(roleCode, cancellationToken);
        public Task StageRoleAssignmentAsync(Guid userId, Role role, DateTimeOffset assignedAt, CancellationToken cancellationToken) => inner.StageRoleAssignmentAsync(userId, role, assignedAt, cancellationToken);
        public virtual Task StageRoleRemovalAsync(Guid userId, Role role, CancellationToken cancellationToken) => inner.StageRoleRemovalAsync(userId, role, cancellationToken);
    }
}
