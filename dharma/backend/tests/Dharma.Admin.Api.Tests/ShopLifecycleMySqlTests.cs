using System.Net;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;
using static Dharma.Admin.Api.Tests.ShopApiDriver;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Phase 1.5 Step 6: the whole shop lifecycle through the real admin API on the isolated MySQL server,
/// checking the database row, the ETag and the audit trail after every step, and that nothing else
/// in the database changed.
/// </summary>
public sealed class ShopLifecycleMySqlTests(AdminMySqlFactory factory, ITestOutputHelper output) : IClassFixture<AdminMySqlFactory>
{
    private static readonly string[] ChangedByTheLifecycle = ["admin_audit_events", "pooja_shops", "user_roles"];
    private static readonly string[] ChangedByFailedCommits = ["admin_audit_events"];
    private readonly ShopApiDriver api = new(factory, "+91976");

    [Fact]
    public async Task TheWholeLifecycle_ThroughTheApi_LeavesTheExpectedRowAndAuditTrailAfterEveryStep_AndNothingElseChanges()
    {
        var (adminId, admin) = await api.SignInAsync(RoleCodes.Admin);
        var (candidate, candidatePhone) = await api.SeedUserAsync(active: true); // no role yet
        var (owner2, owner2Phone) = await api.SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var (customer, _) = await api.SeedUserAsync(active: true, RoleCodes.Customer);
        var (inactive, _) = await api.SeedUserAsync(active: false, RoleCodes.PoojaShop);
        var (buyer1, _) = await api.SeedUserAsync(active: true, RoleCodes.Customer);
        var (buyer2, _) = await api.SeedUserAsync(active: true, RoleCodes.Customer);
        // Bystanders: another owner's live shop with a product, a cart and an order.
        var (bystanderOwner, _) = await api.SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var bystanderShop = await api.SeedShopAsync(ShopOperatedBy.Partner, bystanderOwner, active: true, "Bystander shop");
        var (bystanderBuyer, _) = await api.SeedUserAsync(active: true, RoleCodes.Customer);
        await api.SeedTradeAsync(bystanderShop, bystanderBuyer);

        // 1. A Dharma-operated shop: no owner, inactive until activated.
        var created = await api.SendAsync(HttpMethod.Post, Shops, admin, new
        {
            name = "Dharma Pune Store", operatedBy = "dharma", city = "Pune", description = "Run by Dharma since 2026",
            contactPhone = "+91 20 2555 0101", contactEmail = "pune@dharma.example"
        });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var dharmaId = created.Body.GetProperty("id").GetGuid();
        var dharmaCreatedAt = (await api.ShopAsync(dharmaId)).CreatedAtUtc;
        var dharmaRow = await ExpectRowAsync(dharmaId, ShopOperatedBy.Dharma, null, active: false, dharmaCreatedAt, created.ETag, previous: null);
        Assert.Equal(("Dharma Pune Store", "Pune", "+91 20 2555 0101", "pune@dharma.example"), (dharmaRow.Name, dharmaRow.City, dharmaRow.ContactPhone, dharmaRow.ContactEmail));
        await ExpectAuditAsync(created, ShopAdministrationService.CreateAction, AdminAuditOutcome.Succeeded, null, dharmaId, adminId);

        // 2. A partner shop for someone without POOJA_SHOP is refused, and only the denial is recorded.
        var partnerBody = new
        {
            name = "Ganesh Pooja Mart", operatedBy = "partner", ownerUserId = candidate, city = "Thane", description = "Family run",
            contactPhone = "+91 98111 22233", contactEmail = "ganesh@shop.example"
        };
        var refusedCreate = await api.SendAsync(HttpMethod.Post, Shops, admin, partnerBody);
        AssertProblem(refusedCreate, HttpStatusCode.Conflict, "owner_not_eligible");
        Assert.False(await api.QueryAsync(db => db.PoojaShops.AnyAsync(s => s.Name == "Ganesh Pooja Mart")));
        await ExpectAuditAsync(refusedCreate, ShopAdministrationService.CreateAction, AdminAuditOutcome.Denied, "owner_missing_role", null, adminId);

        // 3. The administrator grants POOJA_SHOP (If-Match: the user's role version) ...
        var grant = await api.SendAsync(HttpMethod.Put, $"{Users}/{candidate}/roles/{RoleCodes.PoojaShop}", admin, null, await api.UserVersionAsync(candidate));
        Assert.Equal(HttpStatusCode.OK, grant.Status);
        Assert.Equal([RoleCodes.PoojaShop], await api.RolesAsync(candidate));
        await ExpectAuditAsync(grant, RoleManagementService.AssignAction, AdminAuditOutcome.Succeeded, null, candidate, adminId);

        // 4. ... and the partner shop is created for the now eligible owner.
        var partnerCreated = await api.SendAsync(HttpMethod.Post, Shops, admin, partnerBody);
        Assert.Equal(HttpStatusCode.Created, partnerCreated.Status);
        var partnerId = partnerCreated.Body.GetProperty("id").GetGuid();
        var partnerCreatedAt = (await api.ShopAsync(partnerId)).CreatedAtUtc;
        var partnerRow = await ExpectRowAsync(partnerId, ShopOperatedBy.Partner, candidate, active: false, partnerCreatedAt, partnerCreated.ETag, previous: null);
        await ExpectAuditAsync(partnerCreated, ShopAdministrationService.CreateAction, AdminAuditOutcome.Succeeded, null, partnerId, adminId);

        // Products, carts and orders on both shops; from here on nothing but these two shops, the
        // audit trail and one role assignment may change.
        var dharmaTrade = await api.SeedTradeAsync(dharmaId, buyer1);
        var partnerTrade = await api.SeedTradeAsync(partnerId, buyer2);
        var before = await api.CaptureAsync();
        var otherShopsBefore = await api.RowsAsync($"SELECT * FROM `pooja_shops` WHERE `Id` NOT IN ('{dharmaId}', '{partnerId}') ORDER BY `Id`");
        var userRolesBefore = await api.RowsAsync("SELECT * FROM `user_roles` ORDER BY `UserId`, `RoleId`");

        // 5. Invalid ownership combinations: 400 (not audited) or 409 (denial audited); the shop is untouched.
        foreach (var (body, status, code, reason) in new (object Body, HttpStatusCode Status, string Code, string? Reason)[]
        {
            (new { operatedBy = "dharma", ownerUserId = owner2 }, HttpStatusCode.BadRequest, "shop_invalid", null),
            (new { operatedBy = "partner" }, HttpStatusCode.BadRequest, "shop_invalid", null),
            (new { operatedBy = "partner", ownerUserId = Guid.Empty }, HttpStatusCode.BadRequest, "shop_invalid", null),
            (new { operatedBy = "marketplace", ownerUserId = owner2 }, HttpStatusCode.BadRequest, "shop_invalid", null),
            (new { operatedBy = "partner", ownerUserId = customer }, HttpStatusCode.Conflict, "owner_not_eligible", "owner_missing_role"),
            (new { operatedBy = "partner", ownerUserId = inactive }, HttpStatusCode.Conflict, "owner_not_eligible", "owner_inactive"),
            (new { operatedBy = "partner", ownerUserId = Guid.NewGuid() }, HttpStatusCode.Conflict, "owner_not_eligible", "owner_not_found")
        })
        {
            var reply = await api.SendAsync(HttpMethod.Put, $"{Shops}/{partnerId}/ownership", admin, body, partnerCreated.ETag);
            AssertProblem(reply, status, code);
            if (reason is null) Assert.Empty(await api.AuditAsync(reply.CorrelationId));
            else await ExpectAuditAsync(reply, ShopAdministrationService.OwnershipAction, AdminAuditOutcome.Denied, reason, partnerId, adminId);
        }
        partnerRow = await ExpectRowAsync(partnerId, ShopOperatedBy.Partner, candidate, active: false, partnerCreatedAt, partnerCreated.ETag, partnerRow);

        // The owner cannot lose POOJA_SHOP while they own the shop.
        var removalWhileOwner = await api.SendAsync(HttpMethod.Delete, $"{Users}/{candidate}/roles/{RoleCodes.PoojaShop}", admin, null, await api.UserVersionAsync(candidate));
        AssertProblem(removalWhileOwner, HttpStatusCode.Conflict, "owns_shops");
        await ExpectAuditAsync(removalWhileOwner, RoleManagementService.RemoveAction, AdminAuditOutcome.Denied, "owns_shops", candidate, adminId);

        // 6. Transfer to another eligible owner. Same shop: id, creation time, status, products, carts and orders.
        var transfer = await api.SendAsync(HttpMethod.Put, $"{Shops}/{partnerId}/ownership", admin, new { operatedBy = "partner", ownerUserId = owner2 }, partnerCreated.ETag);
        Assert.Equal(HttpStatusCode.OK, transfer.Status);
        partnerRow = await ExpectRowAsync(partnerId, ShopOperatedBy.Partner, owner2, active: false, partnerCreatedAt, transfer.ETag, partnerRow);
        await ExpectOwnershipAuditAsync(transfer, partnerId, adminId, "partner_transfer", candidate, owner2);

        // The former owner owns nothing now, so the role can be removed.
        var removal = await api.SendAsync(HttpMethod.Delete, $"{Users}/{candidate}/roles/{RoleCodes.PoojaShop}", admin, null, await api.UserVersionAsync(candidate));
        Assert.Equal(HttpStatusCode.OK, removal.Status);
        Assert.Empty(await api.RolesAsync(candidate));
        await ExpectAuditAsync(removal, RoleManagementService.RemoveAction, AdminAuditOutcome.Succeeded, null, candidate, adminId);

        // 7. Dharma -> partner.
        var toPartner = await api.SendAsync(HttpMethod.Put, $"{Shops}/{dharmaId}/ownership", admin, new { operatedBy = "partner", ownerUserId = owner2 }, created.ETag);
        Assert.Equal(HttpStatusCode.OK, toPartner.Status);
        dharmaRow = await ExpectRowAsync(dharmaId, ShopOperatedBy.Partner, owner2, active: false, dharmaCreatedAt, toPartner.ETag, dharmaRow);
        await ExpectOwnershipAuditAsync(toPartner, dharmaId, adminId, "dharma_to_partner", null, owner2);

        // 8. Partner -> Dharma.
        var toDharma = await api.SendAsync(HttpMethod.Put, $"{Shops}/{partnerId}/ownership", admin, new { operatedBy = "dharma" }, transfer.ETag);
        Assert.Equal(HttpStatusCode.OK, toDharma.Status);
        partnerRow = await ExpectRowAsync(partnerId, ShopOperatedBy.Dharma, null, active: false, partnerCreatedAt, toDharma.ETag, partnerRow);
        await ExpectOwnershipAuditAsync(toDharma, partnerId, adminId, "partner_to_dharma", owner2, null);

        // The same ownership again, and the same profile again: no write, no audit record.
        var sameOwnership = await api.SendAsync(HttpMethod.Put, $"{Shops}/{partnerId}/ownership", admin, new { operatedBy = "dharma" }, toDharma.ETag);
        var sameProfile = await api.SendAsync(HttpMethod.Put, $"{Shops}/{partnerId}", admin, new
        {
            name = "Ganesh Pooja Mart", city = "Thane", description = "Family run", contactPhone = "+91 98111 22233", contactEmail = "ganesh@shop.example"
        }, toDharma.ETag);
        foreach (var noOp in new[] { sameOwnership, sameProfile })
        {
            Assert.Equal((HttpStatusCode.OK, toDharma.ETag), (noOp.Status, noOp.ETag));
            Assert.Empty(await api.AuditAsync(noOp.CorrelationId));
        }
        partnerRow = await ExpectRowAsync(partnerId, ShopOperatedBy.Dharma, null, active: false, partnerCreatedAt, toDharma.ETag, partnerRow);

        // 9. Activate (the shop is now a partner shop: its owner is checked); activating again is a no-op.
        var activated = await api.SendAsync(HttpMethod.Post, $"{Shops}/{dharmaId}/activate", admin, null, toPartner.ETag);
        Assert.Equal(HttpStatusCode.OK, activated.Status);
        dharmaRow = await ExpectRowAsync(dharmaId, ShopOperatedBy.Partner, owner2, active: true, dharmaCreatedAt, activated.ETag, dharmaRow);
        await ExpectAuditAsync(activated, ShopAdministrationService.ActivateAction, AdminAuditOutcome.Succeeded, ShopRules.AdminActivatedReason, dharmaId, adminId);
        var activatedAgain = await api.SendAsync(HttpMethod.Post, $"{Shops}/{dharmaId}/activate", admin, null, activated.ETag);
        Assert.Equal((HttpStatusCode.OK, activated.ETag), (activatedAgain.Status, activatedAgain.ETag));
        Assert.Empty(await api.AuditAsync(activatedAgain.CorrelationId));

        // 10. Deactivate with a reason and an explanation (kept in the audit record); again is a no-op.
        const string explanation = "Closed for renovation from 2026-12-20 to 2027-01-15.";
        var deactivated = await api.SendAsync(HttpMethod.Post, $"{Shops}/{dharmaId}/deactivate", admin, new { reason = "temporarily_closed", explanation }, activated.ETag);
        Assert.Equal(HttpStatusCode.OK, deactivated.Status);
        dharmaRow = await ExpectRowAsync(dharmaId, ShopOperatedBy.Partner, owner2, active: false, dharmaCreatedAt, deactivated.ETag, dharmaRow);
        var deactivation = await ExpectAuditAsync(deactivated, ShopAdministrationService.DeactivateAction, AdminAuditOutcome.Succeeded, "temporarily_closed", dharmaId, adminId);
        using (var changes = JsonDocument.Parse(deactivation.Changes!))
            Assert.Equal(explanation, changes.RootElement.GetProperty("after").GetProperty("explanation").GetString());
        var deactivatedAgain = await api.SendAsync(HttpMethod.Post, $"{Shops}/{dharmaId}/deactivate", admin, new { reason = "other" }, deactivated.ETag);
        Assert.Equal((HttpStatusCode.OK, deactivated.ETag), (deactivatedAgain.Status, deactivatedAgain.ETag));
        Assert.Empty(await api.AuditAsync(deactivatedAgain.CorrelationId));

        // 11. Reactivate.
        var reactivated = await api.SendAsync(HttpMethod.Post, $"{Shops}/{dharmaId}/activate", admin, null, deactivated.ETag);
        Assert.Equal(HttpStatusCode.OK, reactivated.Status);
        dharmaRow = await ExpectRowAsync(dharmaId, ShopOperatedBy.Partner, owner2, active: true, dharmaCreatedAt, reactivated.ETag, dharmaRow);
        await ExpectAuditAsync(reactivated, ShopAdministrationService.ActivateAction, AdminAuditOutcome.Succeeded, ShopRules.AdminActivatedReason, dharmaId, adminId);

        // 12. The other shop, now Dharma-operated, goes live and is suspended without any owner check.
        var dharmaLive = await api.SendAsync(HttpMethod.Post, $"{Shops}/{partnerId}/activate", admin, null, toDharma.ETag);
        Assert.Equal(HttpStatusCode.OK, dharmaLive.Status);
        partnerRow = await ExpectRowAsync(partnerId, ShopOperatedBy.Dharma, null, active: true, partnerCreatedAt, dharmaLive.ETag, partnerRow);
        var suspended = await api.SendAsync(HttpMethod.Post, $"{Shops}/{partnerId}/deactivate", admin, new { reason = "policy_violation" }, dharmaLive.ETag);
        Assert.Equal(HttpStatusCode.OK, suspended.Status);
        await ExpectRowAsync(partnerId, ShopOperatedBy.Dharma, null, active: false, partnerCreatedAt, suspended.ETag, partnerRow);
        await ExpectAuditAsync(suspended, ShopAdministrationService.DeactivateAction, AdminAuditOutcome.Succeeded, "policy_violation", partnerId, adminId);

        // Each shop's audit trail, in order, all under its one unchanged id.
        Assert.Equal(
        [
            "catalog.shop.create Succeeded -",
            "catalog.shop.ownership_change Succeeded dharma_to_partner",
            "catalog.shop.activate Succeeded admin_activated",
            "catalog.shop.deactivate Succeeded temporarily_closed",
            "catalog.shop.activate Succeeded admin_activated"
        ], Trail(await api.AuditOfTargetAsync(dharmaId)));
        Assert.Equal(
        [
            "catalog.shop.create Succeeded -",
            "catalog.shop.ownership_change Denied owner_missing_role",
            "catalog.shop.ownership_change Denied owner_inactive",
            "catalog.shop.ownership_change Denied owner_not_found",
            "catalog.shop.ownership_change Succeeded partner_transfer",
            "catalog.shop.ownership_change Succeeded partner_to_dharma",
            "catalog.shop.activate Succeeded admin_activated",
            "catalog.shop.deactivate Succeeded policy_violation"
        ], Trail(await api.AuditOfTargetAsync(partnerId)));

        // No personal phone numbers, contact details or descriptions anywhere in the audit trail. (Whole
        // numbers only: a short run of digits could occur by chance inside the ids the records hold.)
        var everything = await api.QueryAsync(db => db.AdminAuditEvents.AsNoTracking().ToListAsync());
        Assert.NotEmpty(everything);
        var secrets = new[]
        {
            "+91", candidatePhone[1..], owner2Phone[1..], "2555 0101", "2025550101", "98111 22233", "919811122233",
            "@", "dharma.example", "shop.example", "Run by Dharma", "Family run"
        };
        foreach (var record in everything)
        {
            var text = $"{record.Reason} {record.Changes}";
            foreach (var secret in secrets)
                Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }

        // The products, carts and orders stayed on their shops ...
        await api.ExecuteAsync(async db =>
        {
            Assert.Equal(dharmaId, (await db.Products.AsNoTracking().SingleAsync(p => p.Id == dharmaTrade.ProductId)).PoojaShopId);
            Assert.Equal(partnerId, (await db.Products.AsNoTracking().SingleAsync(p => p.Id == partnerTrade.ProductId)).PoojaShopId);
            Assert.Equal(dharmaId, (await db.Carts.AsNoTracking().SingleAsync(c => c.Id == dharmaTrade.CartId)).ShopId);
            Assert.Equal(partnerId, (await db.Carts.AsNoTracking().SingleAsync(c => c.Id == partnerTrade.CartId)).ShopId);
            Assert.Equal(dharmaId, (await db.Orders.AsNoTracking().SingleAsync(o => o.Id == dharmaTrade.OrderId)).ShopId);
            Assert.Equal(partnerId, (await db.Orders.AsNoTracking().SingleAsync(o => o.Id == partnerTrade.OrderId)).ShopId);
        });

        // ... and nothing else changed: every other table, row for row, the other shops, and the other role assignments.
        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after the lifecycle", ChangedByTheLifecycle);
        Assert.Equal(otherShopsBefore, await api.RowsAsync($"SELECT * FROM `pooja_shops` WHERE `Id` NOT IN ('{dharmaId}', '{partnerId}') ORDER BY `Id`"));
        Assert.Equal(userRolesBefore.Where(row => row[0] != candidate.ToString()).ToList(), await api.RowsAsync("SELECT * FROM `user_roles` ORDER BY `UserId`, `RoleId`"));
        Assert.Equal(0, await api.ShopsOwnedWithoutPoojaShopAsync());
    }

    [Fact]
    public async Task WhenTheCommitFails_TheApiAnswers500_NothingChanges_AndOnlyAFailedRecordIsWritten()
    {
        var (adminId, admin) = await api.SignInAsync(RoleCodes.Admin);
        var (owner, _) = await api.SeedUserAsync(active: true, RoleCodes.PoojaShop);
        var shopId = await api.SeedShopAsync(ShopOperatedBy.Dharma, null, active: false, "Failing commit shop");
        var version = await api.ShopVersionAsync(shopId);
        var before = await api.CaptureAsync();

        // The same host and signing key, except that every shop update also stages a row that breaks the
        // ownership check, so the commit fails after the real change and its success record were staged.
        var signingKey = factory.Services.GetRequiredService<IOptions<AuthPolicyOptions>>().Value.SigningKey;
        using var failing = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Authentication:SigningKey", signingKey);
            builder.ConfigureTestServices(services => services.AddScoped<IShopStore>(provider =>
            {
                var db = provider.GetRequiredService<DharmaDbContext>();
                return new FailingCommitShopStore(new EfShopStore(db), db);
            }));
        });
        using var client = failing.CreateClient();

        foreach (var (method, url, body) in new (HttpMethod Method, string Url, object? Body)[]
        {
            (HttpMethod.Put, $"{Shops}/{shopId}/ownership", new { operatedBy = "partner", ownerUserId = owner }),
            (HttpMethod.Post, $"{Shops}/{shopId}/activate", null),
            (HttpMethod.Put, $"{Shops}/{shopId}", new { name = "Renamed" })
        })
        {
            // The request names its correlation id. The exception handler clears the response headers, so a
            // 500 answer has no X-Correlation-ID header; its ProblemDetails body carries the id instead.
            var correlationId = $"s6-failed-commit-{Guid.NewGuid():N}";
            var reply = await ShopApiDriver.SendAsync(client, method, url, admin, body, version, correlationId);
            output.WriteLine($"{method} {url}: {(int)reply.Status}, X-Correlation-ID header: '{reply.CorrelationId}', body: {reply.Body}");
            Assert.Equal(HttpStatusCode.InternalServerError, reply.Status);
            Assert.Equal(correlationId, reply.Body.GetProperty("correlationId").GetString());
            Assert.DoesNotContain("CK_pooja_shops", reply.Body.ToString(), StringComparison.Ordinal); // no internal detail
            var record = Assert.Single(await api.AuditAsync(correlationId));
            Assert.Equal((AdminAuditOutcome.Failed, "unexpected_error", shopId.ToString(), adminId), (record.Outcome, record.Reason, record.TargetId, record.ActorUserId));
        }

        // No partial change anywhere: only the three Failed records were added.
        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after the failed commits", ChangedByFailedCommits);
        Assert.Equal(version, await api.ShopVersionAsync(shopId));
        Assert.Equal([RoleCodes.PoojaShop], await api.RolesAsync(owner));

        // The role lock was released with each rolled-back transaction: the real host now succeeds.
        var retried = await api.SendAsync(HttpMethod.Put, $"{Shops}/{shopId}/ownership", admin, new { operatedBy = "partner", ownerUserId = owner }, version);
        Assert.Equal(HttpStatusCode.OK, retried.Status);
        Assert.Equal(owner, (await api.ShopAsync(shopId)).OwnerUserId);
    }

    // ---- helpers ----

    /// <summary>The row as expected, with the response's ETag as its version; the version moves only when something changed.</summary>
    private async Task<PoojaShopRecord> ExpectRowAsync(Guid id, ShopOperatedBy operatedBy, Guid? owner, bool active, DateTimeOffset createdAt, string? etag, PoojaShopRecord? previous)
    {
        var row = await api.ShopAsync(id);
        Assert.Equal((id, operatedBy, owner, active, createdAt), (row.Id, row.OperatedBy, row.OwnerUserId, row.IsActive, row.CreatedAtUtc));
        Assert.Equal($"\"{EntityVersion.Of(row.UpdatedAtUtc)}\"", etag);
        if (previous is not null)
        {
            var changed = previous.OperatedBy != row.OperatedBy || previous.OwnerUserId != row.OwnerUserId || previous.IsActive != row.IsActive;
            Assert.True(changed ? row.UpdatedAtUtc > previous.UpdatedAtUtc : row.UpdatedAtUtc == previous.UpdatedAtUtc,
                $"version moved: {previous.UpdatedAtUtc:O} -> {row.UpdatedAtUtc:O}, changed: {changed}");
        }
        return row;
    }

    /// <summary>Exactly one audit record for the request, as expected, with the acting administrator and session.</summary>
    private async Task<AdminAuditEventRecord> ExpectAuditAsync(ApiReply reply, string action, AdminAuditOutcome outcome, string? reason, Guid? target, Guid actor)
    {
        var record = Assert.Single(await api.AuditAsync(reply.CorrelationId));
        Assert.Equal((action, outcome, reason, actor), (record.Action, record.Outcome, record.Reason, record.ActorUserId));
        Assert.NotNull(record.ActorSessionId);
        if (target is not null) Assert.Equal(target.ToString(), record.TargetId);
        return record;
    }

    private async Task ExpectOwnershipAuditAsync(ApiReply reply, Guid shopId, Guid actor, string change, Guid? fromOwner, Guid? toOwner)
    {
        var record = await ExpectAuditAsync(reply, ShopAdministrationService.OwnershipAction, AdminAuditOutcome.Succeeded, null, shopId, actor);
        using var changes = JsonDocument.Parse(record.Changes!);
        var (before, after) = (changes.RootElement.GetProperty("before"), changes.RootElement.GetProperty("after"));
        Assert.Equal(change, after.GetProperty("change").GetString());
        Assert.Equal(fromOwner?.ToString(), before.GetProperty("ownerUserId").GetString());
        Assert.Equal(toOwner?.ToString(), after.GetProperty("ownerUserId").GetString());
    }

    /// <summary>Action, outcome, and the reason (or the kind of ownership change) of each record.</summary>
    private static List<string> Trail(List<AdminAuditEventRecord> records) => records.Select(record =>
    {
        var detail = record.Reason;
        if (detail is null && record.Changes is not null)
        {
            using var changes = JsonDocument.Parse(record.Changes);
            detail = changes.RootElement.TryGetProperty("after", out var after) && after.TryGetProperty("change", out var change) ? change.GetString() : null;
        }
        return $"{record.Action} {record.Outcome} {detail ?? "-"}";
    }).ToList();

    /// <summary>Stages the real change, then a partner shop without an owner, which the check constraint rejects at commit.</summary>
    private sealed class FailingCommitShopStore(IShopStore inner, DharmaDbContext db) : IShopStore
    {
        public Task<ShopSnapshot?> GetShopAsync(Guid shopId, CancellationToken cancellationToken = default) => inner.GetShopAsync(shopId, cancellationToken);
        public Task<PagedResult<ShopOverview>> ListShopsAsync(ShopListQuery query, CancellationToken cancellationToken = default) => inner.ListShopsAsync(query, cancellationToken);
        public Task<ShopOverview?> GetShopOverviewAsync(Guid shopId, CancellationToken cancellationToken = default) => inner.GetShopOverviewAsync(shopId, cancellationToken);
        public Task<IReadOnlyList<ShopSnapshot>> ListShopsOwnedByAsync(Guid ownerUserId, CancellationToken cancellationToken = default) => inner.ListShopsOwnedByAsync(ownerUserId, cancellationToken);
        public Task StageShopCreateAsync(ShopSnapshot shop, CancellationToken cancellationToken = default) => inner.StageShopCreateAsync(shop, cancellationToken);

        public async Task StageShopUpdateAsync(ShopSnapshot original, ShopSnapshot updated, CancellationToken cancellationToken = default)
        {
            await inner.StageShopUpdateAsync(original, updated, cancellationToken);
            var now = DateTimeOffset.UtcNow;
            db.PoojaShops.Add(new PoojaShopRecord { Id = Guid.NewGuid(), OperatedBy = ShopOperatedBy.Partner, OwnerUserId = null, Name = "Invalid", CreatedAtUtc = now, UpdatedAtUtc = now });
        }
    }
}
