using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Dharma.Identity.Domain;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;
using static Dharma.Admin.Api.Tests.ShopApiDriver;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Phase 1.5 Step 6: concurrency and security of shop management through the real admin API on the
/// isolated MySQL server. Races are real concurrent HTTP requests; every refusal is checked to leave
/// the database unchanged.
/// </summary>
public sealed class ShopSecurityMySqlTests(AdminMySqlFactory factory, ITestOutputHelper output) : IClassFixture<AdminMySqlFactory>
{
    private const int Rounds = 12;
    private static readonly TimeSpan Finish = TimeSpan.FromSeconds(60);
    private static readonly string[] AdminClaim = [RoleCodes.Admin];
    private static readonly string[] PoojaShopClaim = [RoleCodes.PoojaShop];
    private static readonly string[] CustomerClaim = [RoleCodes.Customer];
    private static readonly string[] EveryRoleClaim = [RoleCodes.Admin, RoleCodes.PoojaShop, RoleCodes.Customer];
    private static readonly string[] AuditOnly = ["admin_audit_events"];
    private readonly ShopApiDriver api = new(factory, "+91977");

    [Fact]
    public async Task OwnershipTransfer_RacingTheNewOwnersRoleRemoval_NeverLeavesAShopOwnedWithoutPoojaShop()
    {
        var (_, admin) = await api.SignInAsync(RoleCodes.Admin);
        var tally = new SortedDictionary<string, int>(StringComparer.Ordinal);
        for (var round = 0; round < Rounds; round++)
        {
            var (from, _) = await api.SeedUserAsync(true, RoleCodes.PoojaShop);
            var (to, _) = await api.SeedUserAsync(true, RoleCodes.PoojaShop);
            var shopId = await api.SeedShopAsync(ShopOperatedBy.Partner, from, active: true, $"Transfer race {round}");
            var (shopVersion, userVersion) = (await api.ShopVersionAsync(shopId), await api.UserVersionAsync(to));

            var (transferRun, removalRun) = await RaceAsync(
                () => api.SendAsync(HttpMethod.Put, $"{Shops}/{shopId}/ownership", admin, new { operatedBy = "partner", ownerUserId = to }, shopVersion),
                () => api.SendAsync(HttpMethod.Delete, $"{Users}/{to}/roles/{RoleCodes.PoojaShop}", admin, null, userVersion),
                Stagger(round));
            var (transfer, removal) = (transferRun.Reply, removalRun.Reply);

            var shop = await api.ShopAsync(shopId);
            string outcome;
            if (transfer.Status == HttpStatusCode.OK)
            {
                AssertProblem(removal, HttpStatusCode.Conflict, "owns_shops");
                Assert.Equal(to, shop.OwnerUserId);
                Assert.Equal(PoojaShopClaim, await api.RolesAsync(to));
                outcome = "transfer committed first; role removal refused (owns_shops)";
            }
            else
            {
                AssertProblem(transfer, HttpStatusCode.Conflict, "owner_not_eligible");
                Assert.Equal(HttpStatusCode.OK, removal.Status);
                Assert.Equal(from, shop.OwnerUserId);
                Assert.Empty(await api.RolesAsync(to));
                outcome = "role removal committed first; transfer refused (owner_missing_role)";
            }
            var records = (await api.AuditAsync(transfer.CorrelationId)).Concat(await api.AuditAsync(removal.CorrelationId)).ToList();
            Assert.Equal(2, records.Count);
            Assert.Single(records, r => r.Outcome == AdminAuditOutcome.Succeeded);
            Assert.Single(records, r => r.Outcome == AdminAuditOutcome.Denied && r.Reason is "owns_shops" or "owner_missing_role");
            Assert.Equal(0, await api.ShopsOwnedWithoutPoojaShopAsync());
            var key = $"{outcome}; requests {Overlap(transferRun, removalRun)}";
            tally[key] = tally.GetValueOrDefault(key) + 1;
        }
        foreach (var (outcome, count) in tally) output.WriteLine($"{count} x {outcome}");
    }

    [Fact]
    public async Task Activation_RacingTheOwnersRoleRemoval_TheShopGoesLive_AndTheOwnerKeepsTheRole_EveryRound()
    {
        var (_, admin) = await api.SignInAsync(RoleCodes.Admin);
        var tally = new SortedDictionary<string, int>(StringComparer.Ordinal);
        for (var round = 0; round < Rounds; round++)
        {
            var (owner, _) = await api.SeedUserAsync(true, RoleCodes.PoojaShop);
            var shopId = await api.SeedShopAsync(ShopOperatedBy.Partner, owner, active: false, $"Activation race {round}");
            var (shopVersion, userVersion) = (await api.ShopVersionAsync(shopId), await api.UserVersionAsync(owner));

            var (activationRun, removalRun) = await RaceAsync(
                () => api.SendAsync(HttpMethod.Post, $"{Shops}/{shopId}/activate", admin, null, shopVersion),
                () => api.SendAsync(HttpMethod.Delete, $"{Users}/{owner}/roles/{RoleCodes.PoojaShop}", admin, null, userVersion),
                Stagger(round));
            var (activation, removal) = (activationRun.Reply, removalRun.Reply);
            var key = $"{(activationRun.Answered < removalRun.Answered ? "activation" : "role removal")} answered first; requests {Overlap(activationRun, removalRun)}";
            tally[key] = tally.GetValueOrDefault(key) + 1;

            // Whichever takes the role lock first, the owner owns a shop and keeps POOJA_SHOP.
            Assert.Equal(HttpStatusCode.OK, activation.Status);
            AssertProblem(removal, HttpStatusCode.Conflict, "owns_shops");
            Assert.True((await api.ShopAsync(shopId)).IsActive);
            Assert.Equal(PoojaShopClaim, await api.RolesAsync(owner));
            var activated = Assert.Single(await api.AuditAsync(activation.CorrelationId));
            Assert.Equal((AdminAuditOutcome.Succeeded, ShopRules.AdminActivatedReason), (activated.Outcome, activated.Reason));
            var refused = Assert.Single(await api.AuditAsync(removal.CorrelationId));
            Assert.Equal((AdminAuditOutcome.Denied, "owns_shops"), (refused.Outcome, refused.Reason));
        }
        Assert.Equal(0, await api.ShopsOwnedWithoutPoojaShopAsync());
        foreach (var (outcome, count) in tally) output.WriteLine($"{count} x {outcome}; always 200 + 409 owns_shops");
    }

    [Fact]
    public async Task TwoCommandsWithTheSameETag_ExactlyOneWins_TheOtherIs412_AndLeavesOnlyADenial()
    {
        var (_, admin) = await api.SignInAsync(RoleCodes.Admin);
        var (owner, _) = await api.SeedUserAsync(true, RoleCodes.PoojaShop);
        Task<ApiReply> Update(Guid id, string version, string name) => api.SendAsync(HttpMethod.Put, $"{Shops}/{id}", admin, new { name }, version);
        Task<ApiReply> Activate(Guid id, string version) => api.SendAsync(HttpMethod.Post, $"{Shops}/{id}/activate", admin, null, version);
        Task<ApiReply> GiveToOwner(Guid id, string version) => api.SendAsync(HttpMethod.Put, $"{Shops}/{id}/ownership", admin, new { operatedBy = "partner", ownerUserId = owner }, version);

        var pairs = new (string Name, Func<Guid, string, Task<ApiReply>> First, Func<Guid, string, Task<ApiReply>> Second)[]
        {
            ("update / update", (id, v) => Update(id, v, "Edit A"), (id, v) => Update(id, v, "Edit B")),
            ("update / ownership", (id, v) => Update(id, v, "Edit A"), GiveToOwner),
            ("activate / ownership", Activate, GiveToOwner),
            ("activate / activate", Activate, Activate)
        };
        foreach (var (name, first, second) in pairs)
        {
            var (firstWins, together) = (0, 0);
            for (var round = 0; round < Rounds; round++)
            {
                var shopId = await api.SeedShopAsync(ShopOperatedBy.Dharma, null, active: false, $"{name} {round}");
                var version = await api.ShopVersionAsync(shopId);

                var (runA, runB) = await RaceAsync(() => first(shopId, version), () => second(shopId, version), Stagger(round));
                var (a, b) = (runA.Reply, runB.Reply);
                if (Overlap(runA, runB) == "in flight together") together++;

                var (winner, loser) = a.Status == HttpStatusCode.OK ? (a, b) : (b, a);
                Assert.True(winner.Status == HttpStatusCode.OK, $"{name}: {a} / {b}");
                AssertProblem(loser, HttpStatusCode.PreconditionFailed, "version_mismatch");
                Assert.Equal(winner.ETag, await api.ShopVersionAsync(shopId));
                Assert.Equal(AdminAuditOutcome.Succeeded, Assert.Single(await api.AuditAsync(winner.CorrelationId)).Outcome);
                var denial = Assert.Single(await api.AuditAsync(loser.CorrelationId));
                Assert.Equal((AdminAuditOutcome.Denied, "version_mismatch"), (denial.Outcome, denial.Reason));
                if (ReferenceEquals(winner, a)) firstWins++;
            }
            output.WriteLine($"{name}: {Rounds} races ({together} in flight together), one 200 and one 412 every time; first request won {firstWins}, second {Rounds - firstWins}");
        }
    }

    [Fact]
    public async Task AMissingOrStaleIfMatch_OnEveryShopAndRoleCommand_Is428Or412_AndChangesNothing()
    {
        var (_, admin) = await api.SignInAsync(RoleCodes.Admin);
        var (owner, _) = await api.SeedUserAsync(true, RoleCodes.PoojaShop);
        var (grantee, _) = await api.SeedUserAsync(true, RoleCodes.Customer);
        var shopId = await api.SeedShopAsync(ShopOperatedBy.Partner, owner, active: true, "Precondition shop");
        var before = await api.CaptureAsync();

        var commands = new (HttpMethod Method, string Url, object? Body)[]
        {
            (HttpMethod.Put, $"{Shops}/{shopId}", new { name = "Changed" }),
            (HttpMethod.Post, $"{Shops}/{shopId}/activate", null),
            (HttpMethod.Post, $"{Shops}/{shopId}/deactivate", new { reason = "other" }),
            (HttpMethod.Put, $"{Shops}/{shopId}/ownership", new { operatedBy = "dharma" }),
            (HttpMethod.Put, $"{Users}/{grantee}/roles/{RoleCodes.PoojaShop}", null),
            (HttpMethod.Delete, $"{Users}/{owner}/roles/{RoleCodes.PoojaShop}", null)
        };
        string?[] missing = [null, "", "   "];
        string[] stale = ["\"v1-1\"", "W/\"v1-1\"", "*", "\"r1-0000000000000000\"", "\"\""];
        foreach (var (method, url, body) in commands)
        {
            foreach (var ifMatch in missing)
            {
                var reply = await api.SendAsync(method, url, admin, body, ifMatch);
                AssertProblem(reply, (HttpStatusCode)428, "precondition_required");
                Assert.Empty(await api.AuditAsync(reply.CorrelationId));
            }
            foreach (var ifMatch in stale)
            {
                var reply = await api.SendAsync(method, url, admin, body, ifMatch);
                AssertProblem(reply, HttpStatusCode.PreconditionFailed, "version_mismatch");
                var record = Assert.Single(await api.AuditAsync(reply.CorrelationId));
                Assert.Equal((AdminAuditOutcome.Denied, "version_mismatch"), (record.Outcome, record.Reason));
            }
        }

        // A wildcard is not "any version": it is refused like any other stale value. Nothing changed but the denials.
        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after the refused preconditions", AuditOnly);
    }

    [Fact]
    public async Task ForgedOrBorrowedTokens_AreRefused_BecauseAccessIsReadFromTheDatabase_NotFromTheToken()
    {
        var (adminId, _) = await api.SignInAsync(RoleCodes.Admin);
        var (ownerA, _) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (ownerB, _) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (customer, _) = await api.SeedUserAsync(true, RoleCodes.Customer);
        var shopA = await api.SeedShopAsync(ShopOperatedBy.Partner, ownerA, active: true, "Forgery shop A");
        var shopB = await api.SeedShopAsync(ShopOperatedBy.Partner, ownerB, active: true, "Forgery shop B");
        var (shopBVersion, customerVersion) = (await api.ShopVersionAsync(shopB), await api.UserVersionAsync(customer));

        // Signed with this host's own key, claiming roles the database does not grant.
        var customerAsOwner = (await api.MintAsync(customer, PoojaShopClaim)).Token;
        var customerAsAdmin = (await api.MintAsync(customer, EveryRoleClaim)).Token;
        var ownerAsAdmin = (await api.MintAsync(ownerA, EveryRoleClaim)).Token;
        // Valid signatures, but another user's session, an account that does not exist, or a revoked session.
        var borrowedSession = (await api.MintAsync(ownerA, PoojaShopClaim, sessionOwnerId: ownerB)).Token;
        var ghost = (await api.MintAsync(Guid.NewGuid(), EveryRoleClaim, sessionOwnerId: ownerB)).Token;
        var (revoked, revokedSession) = await api.MintAsync(ownerA, PoojaShopClaim);
        await api.RevokeSessionAsync(revokedSession);
        // A real administrator's identity, signed with a key this host never trusted.
        var foreignKey = await api.MintWithForeignKeyAsync(adminId, AdminClaim);
        var before = await api.CaptureAsync();

        var partnerRequests = new (HttpMethod Method, string Url, object? Body)[]
        {
            (HttpMethod.Get, PartnerShops, null),
            (HttpMethod.Get, $"{PartnerShops}/{shopA}", null),
            (HttpMethod.Get, $"{PartnerShops}/{shopA}/products", null),
            (HttpMethod.Post, $"{PartnerShops}/{shopA}/products", new { categoryId = Guid.NewGuid(), name = "Forged", sku = "FORGED-1", price = 10m, isAvailable = true })
        };
        var adminRequests = new (HttpMethod Method, string Url, object? Body, string? IfMatch)[]
        {
            (HttpMethod.Get, Shops, null, null),
            (HttpMethod.Put, $"{Shops}/{shopB}/ownership", new { operatedBy = "partner", ownerUserId = ownerA }, shopBVersion),
            (HttpMethod.Post, $"{Shops}/{shopB}/deactivate", new { reason = "other" }, shopBVersion),
            (HttpMethod.Put, $"{Users}/{customer}/roles/{RoleCodes.Admin}", null, customerVersion)
        };
        var callers = new (string Name, string Token, HttpStatusCode? Partner, HttpStatusCode Admin)[]
        {
            ("customer claiming POOJA_SHOP", customerAsOwner, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden),
            ("customer claiming every role", customerAsAdmin, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden),
            ("shop owner claiming ADMIN", ownerAsAdmin, null, HttpStatusCode.Forbidden),
            ("owner A with owner B's session", borrowedSession, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized),
            ("an account that does not exist", ghost, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized),
            ("a revoked session", revoked, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized),
            ("an administrator, foreign signing key", foreignKey, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized)
        };
        foreach (var (name, token, partnerStatus, adminStatus) in callers)
        {
            if (partnerStatus is { } expectedPartner)
            {
                foreach (var (method, url, body) in partnerRequests)
                {
                    var reply = await api.SendAsync(method, url, token, body);
                    Assert.True(reply.Status == expectedPartner, $"{name}: {method} {url} answered {reply}");
                }
            }
            foreach (var (method, url, body, ifMatch) in adminRequests)
            {
                var reply = await api.SendAsync(method, url, token, body, ifMatch);
                Assert.True(reply.Status == adminStatus, $"{name}: {method} {url} answered {reply}");
            }
        }

        // Not a single row changed, not even an audit record.
        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after the forged tokens");
    }

    [Fact]
    public async Task APartner_ReachesOnlyTheirOwnPartnerShops_NeverAnotherOwnersOrADharmaShop_AndLosesAccessWhenTheShopIsConverted()
    {
        var (_, admin) = await api.SignInAsync(RoleCodes.Admin);
        var (ownerA, tokenA) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (ownerB, tokenB) = await api.SignInAsync(RoleCodes.PoojaShop);
        var shopA = await api.SeedShopAsync(ShopOperatedBy.Partner, ownerA, active: true, "Own shop A");
        var shopB = await api.SeedShopAsync(ShopOperatedBy.Partner, ownerB, active: true, "Other owner's shop B");
        var dharmaShop = await api.SeedShopAsync(ShopOperatedBy.Dharma, null, active: true, "Dharma central shop");
        var trades = new Dictionary<Guid, ShopTrade>();
        foreach (var shop in new[] { shopA, shopB, dharmaShop })
            trades[shop] = await api.SeedTradeAsync(shop, (await api.SeedUserAsync(true, RoleCodes.Customer)).Id);

        // Their own shop and its products are there.
        Assert.Equal([shopA], Ids(await api.SendAsync(HttpMethod.Get, PartnerShops, tokenA)));
        Assert.Equal(HttpStatusCode.OK, (await api.SendAsync(HttpMethod.Get, $"{PartnerShops}/{shopA}", tokenA)).Status);
        Assert.Equal([trades[shopA].ProductId], Ids(await api.SendAsync(HttpMethod.Get, $"{PartnerShops}/{shopA}/products", tokenA), "items"));

        // Another owner's shop and a Dharma-operated shop answer 404 like a missing one, for every route,
        // and their products cannot be reached through the caller's own shop either. The codes show the
        // refusal came from the ownership check (shop_not_found), not from a missing image or product.
        var before = await api.CaptureAsync();
        var writes = 0;
        foreach (var target in new[] { shopB, dharmaShop })
        {
            var (category, product) = (trades[target].CategoryId, trades[target].ProductId);
            var productVersion = $"\"{EntityVersion.Of(await api.QueryAsync(db => db.Products.AsNoTracking().Where(p => p.Id == product).Select(p => p.UpdatedAtUtc).SingleAsync()))}\"";
            var edit = new { categoryId = category, name = "Hijacked", sku = "HIJACK-1", price = 1m, isAvailable = true };
            foreach (var (method, url, body, ifMatch, code) in new (HttpMethod Method, string Url, object? Body, string? IfMatch, string? Code)[]
            {
                (HttpMethod.Get, $"{PartnerShops}/{target}", null, null, null),
                (HttpMethod.Get, $"{PartnerShops}/{target}/product-categories", null, null, "shop_not_found"),
                (HttpMethod.Get, $"{PartnerShops}/{target}/products", null, null, "shop_not_found"),
                (HttpMethod.Get, $"{PartnerShops}/{target}/products/{product}", null, null, "shop_not_found"),
                (HttpMethod.Get, $"{PartnerShops}/{target}/products/{product}/image", null, null, "shop_not_found"),
                (HttpMethod.Post, $"{PartnerShops}/{target}/products", new { categoryId = category, name = "Intruder", sku = "INTRUDER-1", price = 10m, isAvailable = true }, null, "shop_not_found"),
                (HttpMethod.Put, $"{PartnerShops}/{target}/products/{product}", edit, productVersion, "shop_not_found"),
                (HttpMethod.Post, $"{PartnerShops}/{target}/products/{product}/deactivate", null, productVersion, "shop_not_found"),
                (HttpMethod.Get, $"{PartnerShops}/{shopA}/products/{product}", null, null, "product_not_found"),
                (HttpMethod.Put, $"{PartnerShops}/{shopA}/products/{product}", edit, productVersion, "product_not_found"),
                (HttpMethod.Post, $"{PartnerShops}/{shopA}/products/{product}/deactivate", null, productVersion, "product_not_found")
            })
            {
                var reply = await api.SendAsync(method, url, tokenA, body, ifMatch);
                Assert.True(reply.Status == HttpStatusCode.NotFound && reply.Code == code, $"{method} {url} answered {reply}");
                if (method != HttpMethod.Get) writes++;
            }
        }
        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after the cross-shop attempts", AuditOnly);
        // Every refused write, and nothing else, is recorded as a denial.
        var recorded = await api.QueryAsync(db => db.AdminAuditEvents.AsNoTracking().Where(e => e.ActorUserId == ownerA).ToListAsync());
        Assert.Equal(writes, recorded.Count);
        Assert.All(recorded, e => Assert.Equal((AdminAuditOutcome.Denied, "shop_not_owned"), (e.Outcome, e.Reason)));
        output.WriteLine($"{writes} cross-shop writes refused and recorded: {string.Join(", ", recorded.Select(e => e.Action).Distinct())}");

        // Partner -> Dharma: the former owner loses the shop on the very next request.
        var toDharma = await api.SendAsync(HttpMethod.Put, $"{Shops}/{shopA}/ownership", admin, new { operatedBy = "dharma" }, await api.ShopVersionAsync(shopA));
        Assert.Equal(HttpStatusCode.OK, toDharma.Status);
        Assert.Empty(Ids(await api.SendAsync(HttpMethod.Get, PartnerShops, tokenA)));
        foreach (var url in new[] { $"{PartnerShops}/{shopA}", $"{PartnerShops}/{shopA}/products", $"{PartnerShops}/{shopA}/products/{trades[shopA].ProductId}" })
            Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, url, tokenA)).Status);

        // Dharma -> partner owned by B: B gets the shop with its products; A still does not.
        var toB = await api.SendAsync(HttpMethod.Put, $"{Shops}/{shopA}/ownership", admin, new { operatedBy = "partner", ownerUserId = ownerB }, toDharma.ETag);
        Assert.Equal(HttpStatusCode.OK, toB.Status);
        Assert.Equal(new[] { shopA, shopB }.Order(), Ids(await api.SendAsync(HttpMethod.Get, PartnerShops, tokenB)).Order());
        Assert.Equal([trades[shopA].ProductId], Ids(await api.SendAsync(HttpMethod.Get, $"{PartnerShops}/{shopA}/products", tokenB), "items"));
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, $"{PartnerShops}/{shopA}", tokenA)).Status);
    }

    [Fact]
    public async Task ADeactivatedOwner_LosesPartnerAccessAtOnce_CannotBeGivenAShop_AndTheirShopsCanStillBeSuspendedAndTransferred()
    {
        var (_, admin) = await api.SignInAsync(RoleCodes.Admin);
        var (owner, ownerToken) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (successor, _) = await api.SeedUserAsync(true, RoleCodes.PoojaShop);
        var liveShop = await api.SeedShopAsync(ShopOperatedBy.Partner, owner, active: true, "Lapsed owner live shop");
        var dormantShop = await api.SeedShopAsync(ShopOperatedBy.Partner, owner, active: false, "Lapsed owner dormant shop");
        var spareShop = await api.SeedShopAsync(ShopOperatedBy.Dharma, null, active: false, "Spare shop");
        Assert.Equal(HttpStatusCode.OK, (await api.SendAsync(HttpMethod.Get, $"{PartnerShops}/{liveShop}", ownerToken)).Status);

        await api.SetAccountActiveAsync(owner, false);

        // The very next partner request is refused (401: sign in again), whatever the route.
        foreach (var url in new[] { PartnerShops, $"{PartnerShops}/{liveShop}", $"{PartnerShops}/{liveShop}/products" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.SendAsync(HttpMethod.Get, url, ownerToken)).Status);

        // The account cannot be given a shop, and its dormant shop cannot go live.
        var refusals = new[]
        {
            await api.SendAsync(HttpMethod.Post, Shops, admin, new { name = "For a lapsed owner", operatedBy = "partner", ownerUserId = owner }),
            await api.SendAsync(HttpMethod.Put, $"{Shops}/{spareShop}/ownership", admin, new { operatedBy = "partner", ownerUserId = owner }, await api.ShopVersionAsync(spareShop)),
            await api.SendAsync(HttpMethod.Post, $"{Shops}/{dormantShop}/activate", admin, null, await api.ShopVersionAsync(dormantShop))
        };
        foreach (var reply in refusals)
        {
            AssertProblem(reply, HttpStatusCode.Conflict, "owner_not_eligible");
            var record = Assert.Single(await api.AuditAsync(reply.CorrelationId));
            Assert.Equal((AdminAuditOutcome.Denied, "owner_inactive"), (record.Outcome, record.Reason));
        }
        Assert.False((await api.ShopAsync(dormantShop)).IsActive);
        Assert.Null((await api.ShopAsync(spareShop)).OwnerUserId);

        // Deactivating the account alone leaves the live shop online (reported as a Step 6 risk) ...
        Assert.True((await api.ShopAsync(liveShop)).IsActive);
        // ... but an administrator can always suspend it, and move both shops to an eligible successor.
        var suspended = await api.SendAsync(HttpMethod.Post, $"{Shops}/{liveShop}/deactivate", admin, new { reason = "owner_request" }, await api.ShopVersionAsync(liveShop));
        Assert.Equal(HttpStatusCode.OK, suspended.Status);
        foreach (var (shopId, etag) in new[] { (liveShop, suspended.ETag), (dormantShop, await api.ShopVersionAsync(dormantShop)) })
        {
            var moved = await api.SendAsync(HttpMethod.Put, $"{Shops}/{shopId}/ownership", admin, new { operatedBy = "partner", ownerUserId = successor }, etag);
            Assert.Equal(HttpStatusCode.OK, moved.Status);
            var row = await api.ShopAsync(shopId);
            Assert.Equal((shopId, successor, false), (row.Id, row.OwnerUserId!.Value, row.IsActive));
        }
        var live = await api.SendAsync(HttpMethod.Post, $"{Shops}/{dormantShop}/activate", admin, null, await api.ShopVersionAsync(dormantShop));
        Assert.Equal(HttpStatusCode.OK, live.Status);
        Assert.Equal(0, await api.ShopsOwnedWithoutPoojaShopAsync());
    }

    [Fact]
    public async Task EveryAdminEndpoint_RefusesAnonymousForgedCustomerPartnerDeroledAndDeactivatedCallers_WithoutAnyChange()
    {
        var (adminId, _) = await api.SignInAsync(RoleCodes.Admin);
        var (partner, partnerToken) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (deroled, deroledToken) = await api.SignInAsync(RoleCodes.Admin);
        var (deactivated, deactivatedToken) = await api.SignInAsync(RoleCodes.Admin);
        var (customer, _) = await api.SeedUserAsync(true, RoleCodes.Customer);
        var customerToken = (await api.MintAsync(customer, CustomerClaim)).Token;
        var foreignKey = await api.MintWithForeignKeyAsync(adminId, AdminClaim);
        var shopId = await api.SeedShopAsync(ShopOperatedBy.Dharma, null, active: false, "Guarded shop");
        var version = await api.ShopVersionAsync(shopId);
        // An administrator whose ADMIN role was removed, and one whose account was deactivated, after signing in.
        await api.ExecuteAsync(db => db.IdentityUserRoles.Where(ur => ur.UserId == deroled).ExecuteDeleteAsync());
        await api.SetAccountActiveAsync(deactivated, false);
        var before = await api.CaptureAsync();

        var endpoints = new (HttpMethod Method, string Url, object? Body)[]
        {
            (HttpMethod.Get, Shops, null),
            (HttpMethod.Get, $"{Shops}/{shopId}", null),
            (HttpMethod.Post, Shops, new { name = "Intruder", operatedBy = "dharma" }),
            (HttpMethod.Put, $"{Shops}/{shopId}", new { name = "Intruder" }),
            (HttpMethod.Post, $"{Shops}/{shopId}/activate", null),
            (HttpMethod.Post, $"{Shops}/{shopId}/deactivate", new { reason = "other" }),
            (HttpMethod.Put, $"{Shops}/{shopId}/ownership", new { operatedBy = "partner", ownerUserId = partner }),
            (HttpMethod.Get, "/api/v1/admin/roles", null),
            (HttpMethod.Get, Users, null),
            (HttpMethod.Get, $"{Users}/{partner}", null),
            (HttpMethod.Put, $"{Users}/{customer}/roles/{RoleCodes.Admin}", null),
            (HttpMethod.Delete, $"{Users}/{partner}/roles/{RoleCodes.PoojaShop}", null)
        };
        var callers = new (string Name, string? Token, HttpStatusCode Expected)[]
        {
            ("anonymous", null, HttpStatusCode.Unauthorized),
            ("not a token", "not-a-jwt", HttpStatusCode.Unauthorized),
            ("foreign signing key", foreignKey, HttpStatusCode.Unauthorized),
            ("deactivated administrator", deactivatedToken, HttpStatusCode.Unauthorized),
            ("customer", customerToken, HttpStatusCode.Forbidden),
            ("shop owner", partnerToken, HttpStatusCode.Forbidden),
            ("administrator without ADMIN", deroledToken, HttpStatusCode.Forbidden)
        };
        foreach (var (name, token, expected) in callers)
        {
            foreach (var (method, url, body) in endpoints)
            {
                var reply = await api.SendAsync(method, url, token, body, version);
                Assert.True(reply.Status == expected, $"{name}: {method} {url} answered {reply}");
            }
        }

        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after the refused callers");
        output.WriteLine($"{callers.Length} kinds of caller x {endpoints.Length} admin endpoints refused; nothing written.");
    }

    // ---- helpers ----

    /// <summary>An answer, and when its request was sent and answered (time since the race started).</summary>
    private sealed record RaceRun(ApiReply Reply, TimeSpan Sent, TimeSpan Answered);

    /// <summary>
    /// Releases both requests at the same moment, each after its own delay, and waits for both answers.
    /// The delays are spun, not slept: a sleep on Windows lasts at least one 15.6 ms timer tick.
    /// </summary>
    private static async Task<(RaceRun First, RaceRun Second)> RaceAsync(Func<Task<ApiReply>> first, Func<Task<ApiReply>> second, (TimeSpan First, TimeSpan Second) delays)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = Stopwatch.StartNew();
        async Task<RaceRun> RunAsync(Func<Task<ApiReply>> request, TimeSpan delay)
        {
            await start.Task;
            var due = clock.Elapsed + delay;
            while (clock.Elapsed < due) Thread.SpinWait(50);
            var sent = clock.Elapsed;
            var reply = await request();
            return new RaceRun(reply, sent, clock.Elapsed);
        }
        var a = Task.Run(() => RunAsync(first, delays.First));
        var b = Task.Run(() => RunAsync(second, delays.Second));
        start.SetResult();
        var runs = await Task.WhenAll(a, b).WaitAsync(Finish);
        return (runs[0], runs[1]);
    }

    /// <summary>
    /// Even rounds hold the second request back, odd rounds the first, by a few more milliseconds each
    /// round, so that either request can be the one to reach the database first.
    /// </summary>
    private static (TimeSpan First, TimeSpan Second) Stagger(int round)
    {
        var delay = TimeSpan.FromMilliseconds(3 * round);
        return round % 2 == 0 ? (TimeSpan.Zero, delay) : (delay, TimeSpan.Zero);
    }

    /// <summary>Whether one request was sent before the other was answered: both were in flight together.</summary>
    private static string Overlap(RaceRun a, RaceRun b) =>
        a.Sent < b.Answered && b.Sent < a.Answered ? "in flight together" : "one after the other";

    /// <summary>The ids in a JSON array answer, or in its <paramref name="property"/> array.</summary>
    private static List<Guid> Ids(ApiReply reply, string? property = null)
    {
        Assert.True(reply.Status == HttpStatusCode.OK, reply.ToString());
        var array = property is null ? reply.Body : reply.Body.GetProperty(property);
        Assert.Equal(JsonValueKind.Array, array.ValueKind);
        return array.EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToList();
    }
}
