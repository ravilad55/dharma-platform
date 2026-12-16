using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Domain;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Shop commands against the isolated MySQL test server: one transaction per command with its audit
/// record, the role lock held until commit, the partner owner check in every order of concurrent
/// events, the ownership check constraint, optimistic concurrency, and products, carts and orders
/// untouched by ownership changes.
/// </summary>
public sealed class ShopAdministrationMySqlTests(AdminMySqlFactory factory) : IClassFixture<AdminMySqlFactory>
{
    private static readonly TimeSpan Blocked = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Finish = TimeSpan.FromSeconds(30);
    private static readonly string[] OwnershipCorrelations = ["mysql-own-1", "mysql-own-2", "mysql-own-3"];
    private static readonly string[] OwnershipChangeKinds = ["partner_transfer", "partner_to_dharma", "dharma_to_partner"];
    private static int phoneSequence;

    [Fact]
    public async Task Create_PersistsDharmaAndPartnerShops_Inactive_WithTheirAuditRecordsAndNoContactDetails()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);

        var dharma = await RunAsync(admin, "mysql-shop-create-d", (s, a) => s.CreateAsync(a, new CreateShopInput("Dharma Central", "dharma", City: "Pune")));
        var partner = await RunAsync(admin, "mysql-shop-create-p", (s, a) => s.CreateAsync(a,
            new CreateShopInput("Ganesh Mart", "partner", owner, "Since 1990", "+91 98111 22233", "ganesh@example.com", "Thane")));

        await ExecuteAsync(async db =>
        {
            var d = await db.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == dharma.Id);
            var p = await db.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == partner.Id);
            Assert.Equal((ShopOperatedBy.Dharma, (Guid?)null, false), (d.OperatedBy, d.OwnerUserId, d.IsActive));
            Assert.Equal((ShopOperatedBy.Partner, (Guid?)owner, false, "+91 98111 22233"), (p.OperatedBy, p.OwnerUserId, p.IsActive, p.ContactPhone));
            Assert.Equal(EntityVersion.Of(p.UpdatedAtUtc), partner.Version); // the version round-trips through datetime(6)

            foreach (var (correlation, id) in new[] { ("mysql-shop-create-d", dharma.Id), ("mysql-shop-create-p", partner.Id) })
            {
                var record = await SingleAuditAsync(db, correlation);
                Assert.Equal((AdminAuditOutcome.Succeeded, "catalog.shop.create", "pooja_shop", id.ToString()), (record.Outcome, record.Action, record.TargetType, record.TargetId));
                AssertNoContactDetails(record.Changes);
            }
        });
    }

    [Theory]
    [InlineData("inactive", "owner_inactive")]
    [InlineData("customer", "owner_missing_role")]
    [InlineData("missing", "owner_not_found")]
    public async Task CreatePartner_WithAnIneligibleOwner_IsDenied_AndOnlyTheDenialIsRecorded(string kind, string reason)
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = kind switch
        {
            "inactive" => await SeedUserAsync(active: false, RoleCodes.PoojaShop),
            "customer" => await SeedUserAsync(active: true, RoleCodes.Customer),
            _ => Guid.NewGuid()
        };
        var correlation = $"mysql-shop-inelig-{kind}";

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() =>
            RunAsync(admin, correlation, (s, a) => s.CreateAsync(a, new CreateShopInput("Refused shop", "partner", owner))));

        Assert.Equal(("owner_not_eligible", 409), (error.Code, error.Status));
        await ExecuteAsync(async db =>
        {
            Assert.False(await db.PoojaShops.AnyAsync(s => s.Name == "Refused shop" && s.OwnerUserId == owner));
            var record = await SingleAuditAsync(db, correlation);
            Assert.Equal((AdminAuditOutcome.Denied, reason), (record.Outcome, record.Reason));
        });
    }

    [Fact]
    public async Task OwnershipChanges_TransferAndConvert_KeepProductsCartsAndOrdersOnTheSameShop()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var ownerA = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var ownerB = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var customer = await SeedUserAsync(active: true, RoleCodes.Customer);
        var shopId = await SeedShopAsync(ShopOperatedBy.Partner, ownerA, active: true);
        var (productId, cartId, orderId) = await SeedTradeAsync(shopId, customer);
        var before = await TradeFingerprintAsync(shopId);

        var transfer = await RunAsync(admin, "mysql-own-1", async (s, a) => await s.ChangeOwnershipAsync(a, shopId, new ShopOwnershipInput("partner", ownerB), await VersionAsync(shopId)));
        var toDharma = await RunAsync(admin, "mysql-own-2", (s, a) => s.ChangeOwnershipAsync(a, shopId, new ShopOwnershipInput("dharma"), transfer.Version));
        var toPartner = await RunAsync(admin, "mysql-own-3", (s, a) => s.ChangeOwnershipAsync(a, shopId, new ShopOwnershipInput("partner", ownerA), toDharma.Version));

        Assert.Equal(("partner", (Guid?)ownerB), (transfer.OperatedBy, transfer.OwnerUserId));
        Assert.Equal(("dharma", (Guid?)null), (toDharma.OperatedBy, toDharma.OwnerUserId));
        Assert.Equal(("partner", (Guid?)ownerA, true), (toPartner.OperatedBy, toPartner.OwnerUserId, toPartner.IsActive));
        Assert.Equal(before, await TradeFingerprintAsync(shopId));
        await ExecuteAsync(async db =>
        {
            Assert.Equal(shopId, (await db.Products.AsNoTracking().SingleAsync(p => p.Id == productId)).PoojaShopId);
            Assert.Equal(shopId, (await db.Carts.AsNoTracking().SingleAsync(c => c.Id == cartId)).ShopId);
            Assert.Equal(shopId, (await db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId)).ShopId);
            var kinds = new List<string>();
            foreach (var correlation in OwnershipCorrelations)
            {
                var record = await SingleAuditAsync(db, correlation);
                Assert.Equal((AdminAuditOutcome.Succeeded, "catalog.shop.ownership_change"), (record.Outcome, record.Action));
                using var changes = JsonDocument.Parse(record.Changes!);
                kinds.Add(changes.RootElement.GetProperty("after").GetProperty("change").GetString()!);
            }
            Assert.Equal(OwnershipChangeKinds, kinds);
        });
    }

    [Fact]
    public async Task ActivationAndDeactivation_StoreTheirReasonCodes_AndTheExplanation_InTheAuditRecord()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var shopId = await SeedShopAsync(ShopOperatedBy.Dharma, null, active: false);

        var on = await RunAsync(admin, "mysql-act-1", async (s, a) => await s.ActivateAsync(a, shopId, await VersionAsync(shopId)));
        await RunAsync(admin, "mysql-act-2", (s, a) => s.DeactivateAsync(a, shopId, new ShopDeactivationInput("quality_issue", "Expired kumkum on the shelf"), on.Version));

        await ExecuteAsync(async db =>
        {
            Assert.False((await db.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == shopId)).IsActive);
            var activation = await SingleAuditAsync(db, "mysql-act-1");
            var deactivation = await SingleAuditAsync(db, "mysql-act-2");
            Assert.Equal(("catalog.shop.activate", "admin_activated"), (activation.Action, activation.Reason));
            Assert.Equal(("catalog.shop.deactivate", "quality_issue"), (deactivation.Action, deactivation.Reason));
            using var changes = JsonDocument.Parse(deactivation.Changes!);
            Assert.Equal("Expired kumkum on the shelf", changes.RootElement.GetProperty("after").GetProperty("explanation").GetString());
            Assert.False(changes.RootElement.GetProperty("before").TryGetProperty("explanation", out _));
        });
    }

    [Theory]
    [InlineData("inactive", "owner_inactive")]
    [InlineData("role_removed", "owner_missing_role")]
    public async Task ActivatingAPartnerShop_WhoseOwnerIsNoLongerEligible_IsDenied_AndTheShopStaysInactive(string kind, string reason)
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var shopId = await SeedShopAsync(ShopOperatedBy.Partner, owner, active: false, name: $"Lapsed owner {kind}");
        // After the shop was assigned: the account is deactivated, or (legacy data, as for the
        // development seed's owner) the user has no POOJA_SHOP although they own a shop.
        await ExecuteAsync(async db =>
        {
            if (kind == "inactive")
                await db.IdentityUsers.Where(u => u.Id == owner).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsActive, false));
            else
                await db.IdentityUserRoles.Where(ur => ur.UserId == owner).ExecuteDeleteAsync();
        });
        var version = await VersionAsync(shopId);
        var correlation = $"mysql-act-lapsed-{kind}";

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => RunAsync(admin, correlation, (s, a) => s.ActivateAsync(a, shopId, version)));

        Assert.Equal(("owner_not_eligible", 409), (error.Code, error.Status));
        Assert.Equal(version, await VersionAsync(shopId));
        await ExecuteAsync(async db =>
        {
            Assert.False((await db.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == shopId)).IsActive);
            var record = await SingleAuditAsync(db, correlation);
            Assert.Equal(("catalog.shop.activate", AdminAuditOutcome.Denied, reason), (record.Action, record.Outcome, record.Reason));
        });
        // The refusal released the role lock: a role change goes through at once.
        Assert.Equal("ok", await AssignPoojaShopAsync(admin, await SeedUserAsync(active: true, RoleCodes.Customer)).WaitAsync(Finish));
    }

    [Fact]
    public async Task ActivatingAPartnerShop_HoldsTheRoleLockUntilCommit_SoARoleRemovalWaitsThenIsRefused()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var shopId = await SeedShopAsync(ShopOperatedBy.Partner, owner, active: false, name: "Held activation");
        var version = await VersionAsync(shopId);
        var staged = NewSignal();
        var release = NewSignal();

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var service = Service(scope, new PausingStore(new EfShopStore(db), staged, release));
        var activation = service.ActivateAsync(new AuditActor(admin, Guid.NewGuid(), "mysql-act-held"), shopId, version);
        await staged.Task.WaitAsync(Finish);
        var removal = RemovePoojaShopAsync(admin, owner);
        await Task.Delay(Blocked);
        Assert.False(removal.IsCompleted, "The role removal must wait until the activation has committed.");

        release.SetResult();
        Assert.True((await activation.WaitAsync(Finish)).IsActive);
        Assert.Equal("owns_shops", await removal.WaitAsync(Finish));
        await ExecuteAsync(async check =>
            Assert.Equal((AdminAuditOutcome.Succeeded, "admin_activated"), Pick(await SingleAuditAsync(check, "mysql-act-held"))));

        static (AdminAuditOutcome, string?) Pick(AdminAuditEventRecord record) => (record.Outcome, record.Reason);
    }

    [Fact]
    public async Task WhenAnActivationCommitFails_ItRollsBack_AFailedRecordIsWritten_AndTheRoleLockIsReleased()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var shopId = await SeedShopAsync(ShopOperatedBy.Partner, owner, active: false, name: "Rollback activation");
        var version = await VersionAsync(shopId);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
            var service = Service(scope, new FailingCommitStore(new EfShopStore(db), db));
            await Assert.ThrowsAnyAsync<DbUpdateException>(() =>
                service.ActivateAsync(new AuditActor(admin, Guid.NewGuid(), "mysql-act-rollback"), shopId, version));
        }

        await ExecuteAsync(async db =>
        {
            Assert.False((await db.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == shopId)).IsActive);
            var record = await SingleAuditAsync(db, "mysql-act-rollback"); // the staged success record rolled back with the change
            Assert.Equal((AdminAuditOutcome.Failed, "unexpected_error"), (record.Outcome, record.Reason));
        });
        var retried = await RunAsync(admin, "mysql-act-retry", (s, a) => s.ActivateAsync(a, shopId, version)).WaitAsync(Finish);
        Assert.True(retried.IsActive);
    }

    [Fact]
    public async Task NoOpCommands_WriteNothing_AndLeaveNoAuditRecord()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var shopId = await SeedShopAsync(ShopOperatedBy.Partner, owner, active: false, name: "Quiet shop");
        var version = await VersionAsync(shopId);

        await RunAsync(admin, "mysql-noop", (s, a) => s.UpdateAsync(a, shopId, new ShopProfileInput(" Quiet shop "), version));
        await RunAsync(admin, "mysql-noop", (s, a) => s.DeactivateAsync(a, shopId, new ShopDeactivationInput("other"), version));
        await RunAsync(admin, "mysql-noop", (s, a) => s.ChangeOwnershipAsync(a, shopId, new ShopOwnershipInput("partner", owner), version));

        Assert.Equal(version, await VersionAsync(shopId));
        await ExecuteAsync(async db => Assert.False(await db.AdminAuditEvents.AnyAsync(e => e.CorrelationId == "mysql-noop")));
    }

    [Fact]
    public async Task AStaleVersion_IsRefusedWith412_AndTheOtherWritersChangeSurvives()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var shopId = await SeedShopAsync(ShopOperatedBy.Dharma, null, active: false, name: "Race shop");
        var version = await VersionAsync(shopId);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var service = Service(scope, new ConcurrentWriterStore(new EfShopStore(db), factory));
        var error = await Assert.ThrowsAsync<CatalogAdminException>(() =>
            service.UpdateAsync(new AuditActor(admin, Guid.NewGuid(), "mysql-stale"), shopId, new ShopProfileInput("Mine"), version));

        Assert.Equal(("version_mismatch", 412), (error.Code, error.Status));
        await ExecuteAsync(async check =>
        {
            Assert.Equal("Theirs", (await check.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == shopId)).Name);
            Assert.Equal((AdminAuditOutcome.Denied, "version_mismatch"), Pick(await SingleAuditAsync(check, "mysql-stale")));
        });

        static (AdminAuditOutcome, string?) Pick(AdminAuditEventRecord record) => (record.Outcome, record.Reason);
    }

    [Fact]
    public async Task TwoEditsFromTheSameVersion_OnlyOneWins()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var shopId = await SeedShopAsync(ShopOperatedBy.Dharma, null, active: false, name: "Contended");
        var version = await VersionAsync(shopId);

        var results = await Task.WhenAll(
            Task.Run(() => AttemptAsync(admin, (s, a) => s.UpdateAsync(a, shopId, new ShopProfileInput("Edit A"), version))),
            Task.Run(() => AttemptAsync(admin, (s, a) => s.UpdateAsync(a, shopId, new ShopProfileInput("Edit B"), version))));

        Assert.Equal(1, results.Count(code => code == "ok"));
        Assert.Equal(1, results.Count(code => code == "version_mismatch"));
    }

    [Fact]
    public async Task WhenTheCommitFails_TheChangeAndItsSuccessRecordRollBack_AFailedRecordIsWritten_AndTheLockIsReleased()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var shopId = await SeedShopAsync(ShopOperatedBy.Dharma, null, active: false, name: "Rollback shop");
        var version = await VersionAsync(shopId);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
            // Stages the real change (after the owner check, under the lock), then a row that breaks the
            // ownership check constraint, so the save fails after the success record was staged.
            var service = Service(scope, new FailingCommitStore(new EfShopStore(db), db));
            await Assert.ThrowsAnyAsync<DbUpdateException>(() => service.ChangeOwnershipAsync(
                new AuditActor(admin, Guid.NewGuid(), "mysql-rollback-shop"), shopId, new ShopOwnershipInput("partner", owner), version));
        }

        await ExecuteAsync(async db =>
        {
            var shop = await db.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == shopId);
            Assert.Equal((ShopOperatedBy.Dharma, (Guid?)null), (shop.OperatedBy, shop.OwnerUserId));
            var record = await SingleAuditAsync(db, "mysql-rollback-shop");
            Assert.Equal((AdminAuditOutcome.Failed, "unexpected_error"), (record.Outcome, record.Reason));
        });
        // The role lock was released with the rolled-back transaction: the same change now succeeds.
        var retried = await RunAsync(admin, "mysql-rollback-retry", (s, a) => s.ChangeOwnershipAsync(a, shopId, new ShopOwnershipInput("partner", owner), version))
            .WaitAsync(Finish);
        Assert.Equal(owner, retried.OwnerUserId);
    }

    [Fact]
    public async Task TheRoleLock_IsHeldUntilTheOwnershipChangeCommits_SoARoleRemovalWaitsThenIsRefused()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var shopId = await SeedShopAsync(ShopOperatedBy.Dharma, null, active: false, name: "Held shop");
        var version = await VersionAsync(shopId);
        var staged = NewSignal();
        var release = NewSignal();

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var service = Service(scope, new PausingStore(new EfShopStore(db), staged, release));
        var change = service.ChangeOwnershipAsync(new AuditActor(admin, Guid.NewGuid(), "mysql-held"), shopId, new ShopOwnershipInput("partner", owner), version);
        await staged.Task.WaitAsync(Finish);
        var removal = RemovePoojaShopAsync(admin, owner);
        await Task.Delay(Blocked);
        Assert.False(removal.IsCompleted, "The role removal must wait until the ownership change has committed.");

        release.SetResult();
        Assert.Equal(owner, (await change.WaitAsync(Finish)).OwnerUserId);
        Assert.Equal("owns_shops", await removal.WaitAsync(Finish));
        await AssertNoShopOwnedWithoutRoleAsync(owner);
    }

    [Fact]
    public async Task ConcurrentOwnershipChangeAndRoleRemoval_NeverLeaveAShopOwnedByAUserWithoutPoojaShop()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        for (var round = 0; round < 10; round++)
        {
            var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
            var shopId = await SeedShopAsync(ShopOperatedBy.Dharma, null, active: false, name: $"Round {round}");
            var version = await VersionAsync(shopId);
            var start = NewSignal();
            var change = Task.Run(async () =>
            {
                await start.Task;
                return await AttemptAsync(admin, (s, a) => s.ChangeOwnershipAsync(a, shopId, new ShopOwnershipInput("partner", owner), version));
            });
            var removal = Task.Run(async () => { await start.Task; return await RemovePoojaShopAsync(admin, owner); });
            start.SetResult();

            var changed = await change.WaitAsync(Finish);
            var removed = await removal.WaitAsync(Finish);

            if (changed == "ok") Assert.Equal("owns_shops", removed);
            else Assert.Equal(("owner_not_eligible", "ok"), (changed, removed));
            await AssertNoShopOwnedWithoutRoleAsync(owner);
        }
    }

    // ---- The partner owner check under concurrency ----
    // An activation reads the shop first, which fixes its MySQL snapshot (REPEATABLE READ), then takes the
    // role lock and reads the owner with locking reads. These tests cover each order of events.

    [Fact]
    public async Task ARoleChangeCommittedWhileAnActivationWaitsForTheLock_IsSeen_ThoughTheActivationsSnapshotIsOlder()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var shopId = await SeedShopAsync(ShopOperatedBy.Partner, owner, active: false, name: "Waiting activation");
        var version = await VersionAsync(shopId);

        // A role change in progress: it holds the role lock and has removed the owner's POOJA_SHOP. The role
        // service refuses that for a shop owner, so this stands for any owner change made under the lock.
        await using var holderScope = factory.Services.CreateAsyncScope();
        var holderDb = holderScope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        await using var holder = await holderDb.Database.BeginTransactionAsync();
        await holderScope.ServiceProvider.GetRequiredService<IRoleAdministrationStore>().LockRoleAssignmentsAsync(CancellationToken.None);
        await holderDb.IdentityUserRoles.Where(ur => ur.UserId == owner).ExecuteDeleteAsync();

        var checking = NewSignal();
        await using var scope = factory.Services.CreateAsyncScope();
        var (service, eligibility) = ObservedService(scope, checking);
        var activation = service.ActivateAsync(new AuditActor(admin, Guid.NewGuid(), "mysql-act-waits"), shopId, version);
        await checking.Task.WaitAsync(Finish); // the activation has read the shop
        await Task.Delay(Blocked);
        Assert.False(activation.IsCompleted, "The activation must wait for the role lock.");

        await holder.CommitAsync();
        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => activation.WaitAsync(Finish));

        Assert.Equal(("owner_not_eligible", 409), (error.Code, error.Status));
        // In the same transaction, after the lock, a plain snapshot read still showed the removed role:
        // only the locking read was up to date.
        Assert.Equal(1, eligibility.RoleRowsInSnapshot);
        Assert.Equal(version, await VersionAsync(shopId));
        await ExecuteAsync(async check =>
        {
            Assert.False((await check.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == shopId)).IsActive);
            Assert.Equal((AdminAuditOutcome.Denied, "owner_missing_role"), OutcomeOf(await SingleAuditAsync(check, "mysql-act-waits")));
        });
    }

    [Theory]
    [InlineData("account_deactivated", "owner_inactive")]
    [InlineData("role_row_deleted", "owner_missing_role")]
    public async Task AnOwnerChangeInProgressWithoutTheRoleLock_MakesTheActivationWait_ThenRefuse(string change, string reason)
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var shopId = await SeedShopAsync(ShopOperatedBy.Partner, owner, active: false, name: $"Owner changing {change}");
        var version = await VersionAsync(shopId);
        var correlation = $"mysql-act-row-wait-{change}";

        // Not committed yet, and made without the role lock, as an account deactivation or a direct edit would be.
        await using var writerScope = factory.Services.CreateAsyncScope();
        var writerDb = writerScope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        await using var writer = await writerDb.Database.BeginTransactionAsync();
        await ChangeOwnerAsync(writerDb, owner, change);

        var checking = NewSignal();
        await using var scope = factory.Services.CreateAsyncScope();
        var (service, _) = ObservedService(scope, checking);
        var activation = service.ActivateAsync(new AuditActor(admin, Guid.NewGuid(), correlation), shopId, version);
        await checking.Task.WaitAsync(Finish);
        await Task.Delay(Blocked);
        Assert.False(activation.IsCompleted, "The activation's locking read must wait for the uncommitted change.");

        await writer.CommitAsync();
        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => activation.WaitAsync(Finish));

        Assert.Equal(("owner_not_eligible", 409), (error.Code, error.Status));
        await ExecuteAsync(async check =>
        {
            Assert.False((await check.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == shopId)).IsActive);
            Assert.Equal((AdminAuditOutcome.Denied, reason), OutcomeOf(await SingleAuditAsync(check, correlation)));
        });
    }

    [Theory]
    [InlineData("account_deactivated")]
    [InlineData("role_row_deleted")]
    public async Task AnActivationInProgress_KeepsTheOwnersAccountAndRolesUnchanged_UntilItCommits(string change)
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var shopId = await SeedShopAsync(ShopOperatedBy.Partner, owner, active: false, name: $"Guarded owner {change}");
        var version = await VersionAsync(shopId);
        var staged = NewSignal();
        var release = NewSignal();

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var service = Service(scope, new PausingStore(new EfShopStore(db), staged, release));
        var activation = service.ActivateAsync(new AuditActor(admin, Guid.NewGuid(), $"mysql-act-guards-{change}"), shopId, version);
        await staged.Task.WaitAsync(Finish); // the owner has been checked; the activation has not committed

        // Even a change that does not take the role lock waits for the shared locks of the locking reads.
        var ownerChange = ExecuteAsync(other => ChangeOwnerAsync(other, owner, change));
        await Task.Delay(Blocked);
        Assert.False(ownerChange.IsCompleted, "The owner's account and roles must not change between the check and the commit.");

        release.SetResult();
        Assert.True((await activation.WaitAsync(Finish)).IsActive);
        await ownerChange.WaitAsync(Finish); // it goes through once the activation has committed
        await ExecuteAsync(async check =>
        {
            Assert.True((await check.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == shopId)).IsActive);
            var user = await check.IdentityUsers.AsNoTracking().SingleAsync(u => u.Id == owner);
            var roleRows = await check.IdentityUserRoles.AsNoTracking().CountAsync(ur => ur.UserId == owner);
            Assert.Equal(change == "account_deactivated" ? (false, 1) : (true, 0), (user.IsActive, roleRows));
        });
    }

    [Fact]
    public async Task SimultaneousActivationAndRoleRemoval_TheShopGoesLive_AndTheOwnerKeepsTheRole_EveryRound()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        for (var round = 0; round < 10; round++)
        {
            var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
            var shopId = await SeedShopAsync(ShopOperatedBy.Partner, owner, active: false, name: $"Activation race {round}");
            var version = await VersionAsync(shopId);
            var start = NewSignal();
            var activation = Task.Run(async () =>
            {
                await start.Task;
                return await AttemptAsync(admin, (s, a) => s.ActivateAsync(a, shopId, version));
            });
            var removal = Task.Run(async () => { await start.Task; return await RemovePoojaShopAsync(admin, owner); });
            start.SetResult();

            // Whichever takes the role lock first, the owner keeps POOJA_SHOP because they own a shop (active
            // or not), so the activation finds them eligible.
            Assert.Equal(("ok", "owns_shops"), (await activation.WaitAsync(Finish), await removal.WaitAsync(Finish)));
            await ExecuteAsync(async db => Assert.True((await db.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == shopId)).IsActive));
            await AssertNoShopOwnedWithoutRoleAsync(owner);
        }
    }

    [Fact]
    public async Task TwoSimultaneousActivationsOfOneShop_OneSucceeds_TheOtherIsRefusedWith412()
    {
        var admin = await SeedUserAsync(active: true, RoleCodes.Admin);
        var owner = await SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var shopId = await SeedShopAsync(ShopOperatedBy.Partner, owner, active: false, name: "Double activation");
        var version = await VersionAsync(shopId);
        var start = NewSignal();
        Task<string> Activate() => Task.Run(async () =>
        {
            await start.Task;
            return await AttemptAsync(admin, (s, a) => s.ActivateAsync(a, shopId, version));
        });
        var attempts = new[] { Activate(), Activate() };
        start.SetResult();

        Assert.Equal(["ok", "version_mismatch"], (await Task.WhenAll(attempts).WaitAsync(Finish)).Order(StringComparer.Ordinal));
        await ExecuteAsync(async db =>
        {
            var records = await db.AdminAuditEvents.AsNoTracking().Where(e => e.TargetId == shopId.ToString()).ToListAsync();
            Assert.Equal(2, records.Count);
            Assert.Single(records, r => (r.Outcome, r.Reason) == (AdminAuditOutcome.Succeeded, "admin_activated"));
            Assert.Single(records, r => (r.Outcome, r.Reason) == (AdminAuditOutcome.Denied, "version_mismatch"));
        });
    }

    // ---- helpers ----

    private static ShopAdministrationService Service(AsyncServiceScope scope, IShopStore store) =>
        new ShopAdministrationService(store, scope.ServiceProvider.GetRequiredService<IShopOwnerEligibilityCheck>(),
            scope.ServiceProvider.GetRequiredService<AuditedCatalogOperation>());

    /// <summary>The real service and owner check, with the check observed (<see cref="ObservedEligibility"/>).</summary>
    private static (ShopAdministrationService Service, ObservedEligibility Eligibility) ObservedService(AsyncServiceScope scope, TaskCompletionSource checking)
    {
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var eligibility = new ObservedEligibility(scope.ServiceProvider.GetRequiredService<IShopOwnerEligibilityCheck>(), db, checking);
        return (new ShopAdministrationService(new EfShopStore(db), eligibility, scope.ServiceProvider.GetRequiredService<AuditedCatalogOperation>()), eligibility);
    }

    /// <summary>Deactivates the owner's account, or deletes their role rows directly, bypassing the role service.</summary>
    private static Task<int> ChangeOwnerAsync(DharmaDbContext db, Guid owner, string change) => change == "account_deactivated"
        ? db.IdentityUsers.Where(u => u.Id == owner).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsActive, false))
        : db.IdentityUserRoles.Where(ur => ur.UserId == owner).ExecuteDeleteAsync();

    private static (AdminAuditOutcome, string?) OutcomeOf(AdminAuditEventRecord record) => (record.Outcome, record.Reason);

    private async Task<T> RunAsync<T>(Guid admin, string correlation, Func<IShopAdministrationService, AuditActor, Task<T>> command)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await command(scope.ServiceProvider.GetRequiredService<IShopAdministrationService>(), new AuditActor(admin, Guid.NewGuid(), correlation));
    }

    private async Task<string> AttemptAsync(Guid admin, Func<IShopAdministrationService, AuditActor, Task<AdminShopDetailDto>> command)
    {
        try
        {
            await RunAsync(admin, $"mysql-attempt-{Guid.NewGuid():N}", command);
            return "ok";
        }
        catch (CatalogAdminException exception)
        {
            return exception.Code;
        }
    }

    private async Task<string> RemovePoojaShopAsync(Guid adminId, Guid ownerId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        try
        {
            await scope.ServiceProvider.GetRequiredService<IRoleManagementService>().RemoveRoleAsync(
                new AuditActor(adminId, Guid.NewGuid(), $"mysql-remove-{Guid.NewGuid():N}"), ownerId, RoleCodes.PoojaShop, RoleManagementService.VersionOf([RoleCodes.PoojaShop]));
            return "ok";
        }
        catch (RoleManagementException exception)
        {
            return exception.Code;
        }
    }

    private async Task<string> AssignPoojaShopAsync(Guid adminId, Guid customerId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        try
        {
            await scope.ServiceProvider.GetRequiredService<IRoleManagementService>().AssignRoleAsync(
                new AuditActor(adminId, Guid.NewGuid(), $"mysql-assign-{Guid.NewGuid():N}"), customerId, RoleCodes.PoojaShop, RoleManagementService.VersionOf([RoleCodes.Customer]));
            return "ok";
        }
        catch (RoleManagementException exception)
        {
            return exception.Code;
        }
    }

    private async Task AssertNoShopOwnedWithoutRoleAsync(Guid ownerId) => await ExecuteAsync(async db =>
    {
        var owns = await db.PoojaShops.AsNoTracking().AnyAsync(s => s.OwnerUserId == ownerId);
        var hasRole = await db.IdentityUserRoles.AsNoTracking()
            .Join(db.IdentityRoles.AsNoTracking(), ur => ur.RoleId, r => r.Id, (ur, r) => new { ur.UserId, r.Code })
            .AnyAsync(x => x.UserId == ownerId && x.Code == RoleCodes.PoojaShop);
        Assert.False(owns && !hasRole, "A shop is owned by a user without POOJA_SHOP.");
        Assert.True(owns == hasRole, "Exactly one of the racing operations should have won.");
    });

    private async Task<string> VersionAsync(Guid shopId)
    {
        string version = "";
        await ExecuteAsync(async db => version = EntityVersion.Of((await db.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == shopId)).UpdatedAtUtc));
        return $"\"{version}\"";
    }

    private static async Task<AdminAuditEventRecord> SingleAuditAsync(DharmaDbContext db, string correlation) =>
        Assert.Single(await db.AdminAuditEvents.AsNoTracking().Where(e => e.CorrelationId == correlation).ToListAsync());

    private static void AssertNoContactDetails(string? changes)
    {
        Assert.NotNull(changes);
        Assert.DoesNotContain("+91", changes, StringComparison.Ordinal);
        Assert.DoesNotContain("@", changes, StringComparison.Ordinal);
        Assert.DoesNotContain("Since 1990", changes, StringComparison.Ordinal);
    }

    private async Task<Guid> SeedShopAsync(ShopOperatedBy operatedBy, Guid? owner, bool active, string name = "Seeded shop")
    {
        var id = Guid.NewGuid();
        await ExecuteAsync(async db =>
        {
            var now = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddMinutes(-1));
            db.PoojaShops.Add(new PoojaShopRecord { Id = id, OperatedBy = operatedBy, OwnerUserId = owner, Name = name, IsActive = active, CreatedAtUtc = now, UpdatedAtUtc = now });
            await db.SaveChangesAsync();
        });
        return id;
    }

    private async Task<(Guid ProductId, Guid CartId, Guid OrderId)> SeedTradeAsync(Guid shopId, Guid customer)
    {
        var (categoryId, productId, cartId, orderId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExecuteAsync(async db =>
        {
            var now = EntityVersion.Truncate(DateTimeOffset.UtcNow);
            db.ProductCategories.Add(new ProductCategoryRecord { Id = categoryId, Name = $"Cat {categoryId:N}", IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now });
            db.Products.Add(new ProductRecord { Id = productId, PoojaShopId = shopId, CategoryId = categoryId, Name = "Diya", Sku = "DIYA-1", Price = 10m, IsActive = true, IsAvailable = true, CreatedAtUtc = now, UpdatedAtUtc = now });
            db.Carts.Add(new CartRecord { Id = cartId, CustomerId = customer, ShopId = shopId, CreatedAtUtc = now, UpdatedAtUtc = now });
            db.Orders.Add(new OrderRecord { Id = orderId, OrderNumber = $"DRM-{orderId:N}"[..32], CustomerId = customer, ShopId = shopId, Status = OrderStatus.Pending, Currency = "INR", CreatedAtUtc = now, UpdatedAtUtc = now });
            await db.SaveChangesAsync();
        });
        return (productId, cartId, orderId);
    }

    private async Task<string> TradeFingerprintAsync(Guid shopId)
    {
        var fingerprint = "";
        await ExecuteAsync(async db =>
        {
            var products = await db.Products.AsNoTracking().Where(p => p.PoojaShopId == shopId).OrderBy(p => p.Id)
                .Select(p => $"{p.Id}|{p.Name}|{p.Sku}|{p.Price}|{p.IsActive}|{p.ApprovalStatus}|{p.UpdatedAtUtc.UtcTicks}").ToListAsync();
            var carts = await db.Carts.AsNoTracking().Where(c => c.ShopId == shopId).OrderBy(c => c.Id).Select(c => $"{c.Id}|{c.CustomerId}|{c.Status}|{c.UpdatedAtUtc.UtcTicks}").ToListAsync();
            var orders = await db.Orders.AsNoTracking().Where(o => o.ShopId == shopId).OrderBy(o => o.Id).Select(o => $"{o.Id}|{o.CustomerId}|{o.Status}|{o.UpdatedAtUtc.UtcTicks}").ToListAsync();
            fingerprint = string.Join(";", products.Concat(carts).Concat(orders));
        });
        Assert.NotEmpty(fingerprint);
        return fingerprint;
    }

    private async Task<Guid> SeedUserAsync(bool active, params string[] roleCodes)
    {
        var id = Guid.NewGuid();
        var phone = $"+91972{Interlocked.Increment(ref phoneSequence):D7}";
        await ExecuteAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            db.IdentityUsers.Add(new IdentityUserRecord { Id = id, PhoneNormalized = phone, PhoneLookupHash = phone, DisplayName = "Shop test", IsActive = active, CreatedAt = now, UpdatedAt = now });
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
        });
        return id;
    }

    private async Task ExecuteAsync(Func<DharmaDbContext, Task> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<DharmaDbContext>());
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private abstract class DelegatingShopStore(IShopStore inner) : IShopStore
    {
        protected IShopStore Inner => inner;
        public Task<ShopSnapshot?> GetShopAsync(Guid shopId, CancellationToken cancellationToken = default) => inner.GetShopAsync(shopId, cancellationToken);
        public Task<PagedResult<ShopOverview>> ListShopsAsync(ShopListQuery query, CancellationToken cancellationToken = default) => inner.ListShopsAsync(query, cancellationToken);
        public Task<ShopOverview?> GetShopOverviewAsync(Guid shopId, CancellationToken cancellationToken = default) => inner.GetShopOverviewAsync(shopId, cancellationToken);
        public Task<IReadOnlyList<ShopSnapshot>> ListShopsOwnedByAsync(Guid ownerUserId, CancellationToken cancellationToken = default) => inner.ListShopsOwnedByAsync(ownerUserId, cancellationToken);
        public Task StageShopCreateAsync(ShopSnapshot shop, CancellationToken cancellationToken = default) => inner.StageShopCreateAsync(shop, cancellationToken);
        public virtual Task StageShopUpdateAsync(ShopSnapshot original, ShopSnapshot updated, CancellationToken cancellationToken = default) => inner.StageShopUpdateAsync(original, updated, cancellationToken);
    }

    /// <summary>Another request renames the shop (and bumps its version) between this request's read and save.</summary>
    private sealed class ConcurrentWriterStore(IShopStore inner, AdminMySqlFactory host) : DelegatingShopStore(inner)
    {
        public override async Task StageShopUpdateAsync(ShopSnapshot original, ShopSnapshot updated, CancellationToken cancellationToken = default)
        {
            await using (var other = host.Services.CreateAsyncScope())
            {
                var next = EntityVersion.Next(original.UpdatedAtUtc, DateTimeOffset.UtcNow);
                await other.ServiceProvider.GetRequiredService<DharmaDbContext>().PoojaShops.Where(s => s.Id == original.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, "Theirs").SetProperty(x => x.UpdatedAtUtc, next), cancellationToken);
            }
            await Inner.StageShopUpdateAsync(original, updated, cancellationToken);
        }
    }

    /// <summary>Stages the real change, then a shop that violates the ownership check constraint.</summary>
    private sealed class FailingCommitStore(IShopStore inner, DharmaDbContext db) : DelegatingShopStore(inner)
    {
        public override async Task StageShopUpdateAsync(ShopSnapshot original, ShopSnapshot updated, CancellationToken cancellationToken = default)
        {
            await Inner.StageShopUpdateAsync(original, updated, cancellationToken);
            var now = DateTimeOffset.UtcNow;
            db.PoojaShops.Add(new PoojaShopRecord { Id = Guid.NewGuid(), OperatedBy = ShopOperatedBy.Partner, OwnerUserId = null, Name = "Invalid", CreatedAtUtc = now, UpdatedAtUtc = now });
        }
    }

    /// <summary>Pauses after the change is staged (owner checked, role lock taken) and before the commit.</summary>
    private sealed class PausingStore(IShopStore inner, TaskCompletionSource staged, TaskCompletionSource release) : DelegatingShopStore(inner)
    {
        public override async Task StageShopUpdateAsync(ShopSnapshot original, ShopSnapshot updated, CancellationToken cancellationToken = default)
        {
            await Inner.StageShopUpdateAsync(original, updated, cancellationToken);
            staged.SetResult();
            await release.Task;
        }
    }

    /// <summary>
    /// The real owner check, observed: signals when the check starts (the command has read the shop by
    /// then), and after the check counts the owner's role rows with a plain snapshot read in the same
    /// transaction, to compare with what the locking read found.
    /// </summary>
    private sealed class ObservedEligibility(IShopOwnerEligibilityCheck inner, DharmaDbContext db, TaskCompletionSource checking) : IShopOwnerEligibilityCheck
    {
        public int? RoleRowsInSnapshot { get; private set; }

        public async Task<ShopOwnerCheck> LockAndCheckAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            checking.TrySetResult();
            var check = await inner.LockAndCheckAsync(userId, cancellationToken);
            RoleRowsInSnapshot = await db.IdentityUserRoles.AsNoTracking().CountAsync(ur => ur.UserId == userId, cancellationToken);
            return check;
        }
    }
}
