using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Auditing;
using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Shop-owner eligibility against the isolated MySQL test server. An "ownership assignment" here is
/// what the shop command does: in one transaction, check the owner under the role lock, then stage a
/// partner shop owned by them. Role removals go through the real <see cref="RoleManagementService"/>.
/// The invariant under test: no committed shop is ever owned by a user without POOJA_SHOP.
/// </summary>
public sealed class ShopOwnerEligibilityMySqlTests(AdminMySqlFactory factory) : IClassFixture<AdminMySqlFactory>
{
    private static readonly TimeSpan Blocked = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Finish = TimeSpan.FromSeconds(30);
    private static int phoneSequence;

    [Fact]
    public async Task ActiveUserWithPoojaShop_IsEligible()
    {
        await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = await SeedUserAsync(active: true, RoleCodes.Customer, RoleCodes.PoojaShop);

        Assert.Equal(ShopOwnerEligibility.Eligible, await CheckAsync(owner));
    }

    [Fact]
    public async Task InactiveUser_IsNotEligible()
    {
        await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = await SeedUserAsync(active: false, RoleCodes.PoojaShop);

        Assert.Equal(ShopOwnerEligibility.UserInactive, await CheckAsync(owner));
    }

    [Fact]
    public async Task UserWithoutPoojaShop_IsNotEligible()
    {
        await SeedUserAsync(active: true, RoleCodes.Admin);
        var customer = await SeedUserAsync(active: true, RoleCodes.Customer);
        var roleless = await SeedUserAsync(active: true);

        Assert.Equal(ShopOwnerEligibility.MissingShopRole, await CheckAsync(customer));
        Assert.Equal(ShopOwnerEligibility.MissingShopRole, await CheckAsync(roleless));
    }

    [Fact]
    public async Task NonexistentUser_IsNotFound()
    {
        await SeedUserAsync(active: true, RoleCodes.Admin);

        Assert.Equal(ShopOwnerEligibility.UserNotFound, await CheckAsync(Guid.NewGuid()));
        Assert.Equal(ShopOwnerEligibility.UserNotFound, await CheckAsync(Guid.Empty));
    }

    [Fact]
    public async Task OutsideATransaction_TheCheckRefusesToRun()
    {
        var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
        await using var scope = factory.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IShopOwnerEligibilityCheck>().LockAndCheckAsync(owner));
    }

    [Fact]
    public async Task AssignmentFirst_RoleRemovalWaitsForIt_ThenRefusesBecauseTheUserOwnsTheShop()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var shopId = Guid.NewGuid();
        var checkedOwner = NewSignal();
        var finishAssignment = NewSignal();

        var assignment = AssignShopAsync(owner, shopId, afterCheck: async () =>
        {
            checkedOwner.SetResult();
            await finishAssignment.Task;
        });
        await checkedOwner.Task.WaitAsync(Finish);
        var removal = RemovePoojaShopAsync(admin, owner);
        await Task.Delay(Blocked);
        Assert.False(removal.IsCompleted, "The role removal must wait for the role lock held by the assignment.");

        finishAssignment.SetResult();
        Assert.Equal(ShopOwnerEligibility.Eligible, await assignment.WaitAsync(Finish));
        Assert.Equal("owns_shops", await removal.WaitAsync(Finish));
        await AssertConsistentAsync(owner, expectShop: shopId, expectRole: true);
    }

    [Fact]
    public async Task RemovalFirst_AssignmentWaitsForIt_ThenSeesTheRoleGone()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var shopId = Guid.NewGuid();

        await using var removalScope = factory.Services.CreateAsyncScope();
        var db = removalScope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var gate = new GatedRemovalStore(new EfRoleAdministrationStore(db));
        var roles = new RoleManagementService(gate, removalScope.ServiceProvider.GetRequiredService<IShopOwnershipQuery>(),
            new EfAdminAuditTrail(db, removalScope.ServiceProvider.GetRequiredService<IServiceScopeFactory>()),
            new EfTransactionBoundary(db), TimeProvider.System, NullLogger<RoleManagementService>.Instance);

        // The removal holds the lock and has passed its checks (the user owns no shop yet).
        var removal = roles.RemoveRoleAsync(new AuditActor(admin, Guid.NewGuid(), $"elig-removal-{owner:N}"), owner, RoleCodes.PoojaShop,
            RoleManagementService.VersionOf([RoleCodes.PoojaShop]));
        await gate.RemovalReached.Task.WaitAsync(Finish);
        var assignment = AssignShopAsync(owner, shopId);
        await Task.Delay(Blocked);
        Assert.False(assignment.IsCompleted, "The ownership check must wait for the role lock held by the removal.");

        gate.ReleaseRemoval.SetResult();
        await removal.WaitAsync(Finish);
        Assert.Equal(ShopOwnerEligibility.MissingShopRole, await assignment.WaitAsync(Finish));
        await AssertConsistentAsync(owner, expectShop: null, expectRole: false);
    }

    [Fact]
    public async Task AnEarlierSnapshotRead_DoesNotMakeTheCheckStale()
    {
        // REPEATABLE READ: once the transaction has read anything, plain reads keep that snapshot even
        // after the lock is granted. The check must still see the removal committed in between.
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var shopId = Guid.NewGuid();
        var snapshotTaken = NewSignal();
        var removalCommitted = NewSignal();
        var staleSnapshotStillShowsTheRole = false;

        var assignment = AssignShopAsync(owner, shopId,
            beforeCheck: async db =>
            {
                await HasPoojaShopAsync(db, owner); // the transaction's snapshot starts here
                snapshotTaken.SetResult();
                await removalCommitted.Task;
            },
            afterCheck: null,
            afterCheckAlways: async db => staleSnapshotStillShowsTheRole = await HasPoojaShopAsync(db, owner));
        await snapshotTaken.Task.WaitAsync(Finish);
        Assert.Equal("ok", await RemovePoojaShopAsync(admin, owner));
        removalCommitted.SetResult();

        Assert.Equal(ShopOwnerEligibility.MissingShopRole, await assignment.WaitAsync(Finish));
        Assert.True(staleSnapshotStillShowsTheRole, "Control: a plain read in the same transaction is stale, which is why the check uses locking reads.");
        await AssertConsistentAsync(owner, expectShop: null, expectRole: false);
    }

    [Fact]
    public async Task ConcurrentRemovalAndAssignment_NeverLeaveAShopOwnedByAUserWithoutPoojaShop()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        for (var round = 0; round < 10; round++)
        {
            var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
            var shopId = Guid.NewGuid();
            var start = NewSignal();
            var assignment = Task.Run(async () => { await start.Task; return await AssignShopAsync(owner, shopId); });
            var removal = Task.Run(async () => { await start.Task; return await RemovePoojaShopAsync(admin, owner); });
            start.SetResult();

            var assigned = await assignment.WaitAsync(Finish);
            var removed = await removal.WaitAsync(Finish);

            // Exactly one of them wins, and the loser is refused for the right reason.
            if (assigned == ShopOwnerEligibility.Eligible)
            {
                Assert.Equal("owns_shops", removed);
                await AssertConsistentAsync(owner, expectShop: shopId, expectRole: true);
            }
            else
            {
                Assert.Equal(ShopOwnerEligibility.MissingShopRole, assigned);
                Assert.Equal("ok", removed);
                await AssertConsistentAsync(owner, expectShop: null, expectRole: false);
            }
        }
    }

    // ---- helpers ----

    private async Task<ShopOwnerEligibility> CheckAsync(Guid userId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var result = ShopOwnerEligibility.UserNotFound;
        await scope.ServiceProvider.GetRequiredService<ITransactionBoundary>().ExecuteAsync(async ct =>
        {
            await using var check = await scope.ServiceProvider.GetRequiredService<IShopOwnerEligibilityCheck>().LockAndCheckAsync(userId, ct);
            result = check.Eligibility;
        });
        return result;
    }

    /// <summary>The shape of the shop ownership command: check under the lock, then stage the owner, in one transaction.</summary>
    private async Task<ShopOwnerEligibility> AssignShopAsync(
        Guid ownerId,
        Guid shopId,
        Func<DharmaDbContext, Task>? beforeCheck = null,
        Func<Task>? afterCheck = null,
        Func<DharmaDbContext, Task>? afterCheckAlways = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var eligibility = scope.ServiceProvider.GetRequiredService<IShopOwnerEligibilityCheck>();
        var result = ShopOwnerEligibility.UserNotFound;
        await scope.ServiceProvider.GetRequiredService<ITransactionBoundary>().ExecuteAsync(async ct =>
        {
            if (beforeCheck is not null) await beforeCheck(db);
            await using var check = await eligibility.LockAndCheckAsync(ownerId, ct);
            result = check.Eligibility;
            if (afterCheckAlways is not null) await afterCheckAlways(db);
            if (!check.IsEligible) return;
            var now = DateTimeOffset.UtcNow;
            db.PoojaShops.Add(new PoojaShopRecord
            {
                Id = shopId, OperatedBy = ShopOperatedBy.Partner, OwnerUserId = ownerId, Name = $"Race shop {shopId:N}",
                IsActive = false, CreatedAtUtc = now, UpdatedAtUtc = now
            });
            if (afterCheck is not null) await afterCheck();
        });
        return result;
    }

    private async Task<string> RemovePoojaShopAsync(Guid adminId, Guid ownerId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        try
        {
            await scope.ServiceProvider.GetRequiredService<IRoleManagementService>().RemoveRoleAsync(
                new AuditActor(adminId, Guid.NewGuid(), $"elig-{Guid.NewGuid():N}"), ownerId, RoleCodes.PoojaShop, RoleManagementService.VersionOf([RoleCodes.PoojaShop]));
            return "ok";
        }
        catch (RoleManagementException exception)
        {
            return exception.Code;
        }
    }

    private async Task AssertConsistentAsync(Guid ownerId, Guid? expectShop, bool expectRole)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var owned = await db.PoojaShops.AsNoTracking().Where(shop => shop.OwnerUserId == ownerId).Select(shop => shop.Id).ToListAsync();
        var hasRole = await HasPoojaShopAsync(db, ownerId);
        Assert.Equal(expectShop is { } id ? [id] : [], owned);
        Assert.Equal(expectRole, hasRole);
        Assert.False(owned.Count > 0 && !hasRole, "A shop is owned by a user without POOJA_SHOP.");
    }

    private static Task<bool> HasPoojaShopAsync(DharmaDbContext db, Guid userId) =>
        db.IdentityUserRoles.AsNoTracking()
            .Join(db.IdentityRoles.AsNoTracking(), ur => ur.RoleId, role => role.Id, (ur, role) => new { ur.UserId, role.Code })
            .AnyAsync(x => x.UserId == userId && x.Code == RoleCodes.PoojaShop);

    private async Task<Guid> SeedUserAsync(bool active, params string[] roleCodes)
    {
        var id = Guid.NewGuid();
        var phone = $"+91971{Interlocked.Increment(ref phoneSequence):D7}";
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var now = DateTimeOffset.UtcNow;
        db.IdentityUsers.Add(new IdentityUserRecord { Id = id, PhoneNormalized = phone, PhoneLookupHash = phone, DisplayName = "Eligibility", IsActive = active, CreatedAt = now, UpdatedAt = now });
        foreach (var role in new[] { Role.Admin, Role.PoojaShop, Role.Customer })
        {
            if (!await db.IdentityRoles.AnyAsync(r => r.Code == role.Code))
                db.IdentityRoles.Add(new IdentityRoleRecord { Id = role.Id, Code = role.Code, Description = role.Description });
        }
        await db.SaveChangesAsync();
        foreach (var code in roleCodes)
        {
            var roleId = (await db.IdentityRoles.SingleAsync(r => r.Code == code)).Id;
            db.IdentityUserRoles.Add(new IdentityUserRoleRecord { UserId = id, RoleId = roleId, AssignedAt = now });
        }
        await db.SaveChangesAsync();
        return id;
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Pauses a role removal after its checks (lock held, user owns no shop), before it is staged.</summary>
    private sealed class GatedRemovalStore(IRoleAdministrationStore inner) : IRoleAdministrationStore
    {
        public TaskCompletionSource RemovalReached { get; } = NewSignal();
        public TaskCompletionSource ReleaseRemoval { get; } = NewSignal();

        public Task<IAsyncDisposable> LockRoleAssignmentsAsync(CancellationToken cancellationToken) => inner.LockRoleAssignmentsAsync(cancellationToken);
        public Task<bool> RoleAssignmentLockRowExistsAsync(CancellationToken cancellationToken) => inner.RoleAssignmentLockRowExistsAsync(cancellationToken);
        public Task<UserAccessSnapshot?> GetUserAccessAsync(Guid userId, CancellationToken cancellationToken) => inner.GetUserAccessAsync(userId, cancellationToken);
        public Task<LockedUserAccess?> GetUserAccessForShareAsync(Guid userId, CancellationToken cancellationToken) => inner.GetUserAccessForShareAsync(userId, cancellationToken);
        public Task<IReadOnlyList<UserSummarySnapshot>> GetUserSummariesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) => inner.GetUserSummariesAsync(userIds, cancellationToken);
        public Task<UserAccessPage> ListUsersAsync(AdminUserQuery query, CancellationToken cancellationToken) => inner.ListUsersAsync(query, cancellationToken);
        public Task<int> CountActiveUsersWithRoleAsync(string roleCode, CancellationToken cancellationToken) => inner.CountActiveUsersWithRoleAsync(roleCode, cancellationToken);
        public Task StageRoleAssignmentAsync(Guid userId, Role role, DateTimeOffset assignedAt, CancellationToken cancellationToken) => inner.StageRoleAssignmentAsync(userId, role, assignedAt, cancellationToken);

        public async Task StageRoleRemovalAsync(Guid userId, Role role, CancellationToken cancellationToken)
        {
            RemovalReached.SetResult();
            await ReleaseRemoval.Task;
            await inner.StageRoleRemovalAsync(userId, role, cancellationToken);
        }
    }
}
