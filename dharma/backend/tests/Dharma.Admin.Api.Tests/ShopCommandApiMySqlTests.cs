using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The shop commands over HTTP, through the real admin host and the isolated MySQL test server:
/// <c>POST api/v1/admin/shops</c>, <c>PUT …/{id}</c>, <c>POST …/{id}/activate</c>,
/// <c>POST …/{id}/deactivate</c> and <c>PUT …/{id}/ownership</c>. Real sign-in and AdminOnly policy;
/// request and response bodies; ProblemDetails for 400, 404, 409, 412 and 428; ETag and If-Match;
/// and the audit records each request leaves, matched by the request's correlation id.
/// </summary>
public sealed class ShopCommandApiMySqlTests(AdminMySqlFactory factory) : IClassFixture<AdminMySqlFactory>
{
    private const string Device = "shop-command-device";
    private const string Shops = "/api/v1/admin/shops";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly string[] CommandResultFields =
        ["city", "contactEmail", "contactPhone", "createdAtUtc", "description", "id", "isActive", "name", "operatedBy", "ownerUserId", "updatedAtUtc", "version"];
    private static readonly string[] NameAndOperatedBy = ["name", "operatedBy"];
    private static readonly string[] OwnerField = ["ownerUserId"];
    private static readonly string[] OperatedByField = ["operatedBy"];
    private static readonly string[] NameEmailPhone = ["contactEmail", "contactPhone", "name"];
    private static readonly string[] NameField = ["name"];
    private static readonly string[] ReasonField = ["reason"];
    private static readonly string[] ExplanationField = ["explanation"];
    private static int phoneSequence;
    private readonly HttpClient client = factory.CreateClient();

    [Fact]
    public async Task Create_Answers201WithLocationAndETag_EveryNewShopStartsInactive_AndIsAudited()
    {
        var (adminId, token) = await SignInAdminAsync();
        var owner = await SeedUserAsync(true, RoleCodes.PoojaShop);

        // isActive in the body is not part of the contract and is ignored: new shops start inactive.
        var dharma = await SendAsync(HttpMethod.Post, Shops, token, new { name = "  Dharma Central ", operatedBy = "Dharma", city = "Pune", isActive = true });
        var partner = await SendAsync(HttpMethod.Post, Shops, token, new
        {
            name = "Ganesh Mart", operatedBy = "partner", ownerUserId = owner, description = "Since 1990",
            contactPhone = "+91 98111 22233", contactEmail = "ganesh@example.com", city = "Thane", isActive = true
        });

        foreach (var created in new[] { dharma, partner })
        {
            Assert.Equal(HttpStatusCode.Created, created.Status);
            var id = created.Body.GetProperty("id").GetGuid();
            Assert.Equal($"{Shops}/{id}", created.Location);
            Assert.Equal($"\"{created.Body.GetProperty("version").GetString()}\"", created.ETag);
            Assert.Equal(CommandResultFields, Names(created.Body));
            Assert.False(created.Body.GetProperty("isActive").GetBoolean());
            // The detail at Location is the same shop at the same version.
            var detail = await SendAsync(HttpMethod.Get, created.Location!, token);
            Assert.Equal((HttpStatusCode.OK, created.ETag), (detail.Status, detail.ETag));
            Assert.False(detail.Body.GetProperty("isActive").GetBoolean());
        }
        Assert.Equal(("Dharma Central", "dharma", JsonValueKind.Null), (Text(dharma, "name"), Text(dharma, "operatedBy"), dharma.Body.GetProperty("ownerUserId").ValueKind));
        Assert.Equal(("partner", owner, "+91 98111 22233", "ganesh@example.com"),
            (Text(partner, "operatedBy"), partner.Body.GetProperty("ownerUserId").GetGuid(), Text(partner, "contactPhone"), Text(partner, "contactEmail")));

        await ExecuteAsync(async db =>
        {
            foreach (var created in new[] { dharma, partner })
            {
                Assert.False((await db.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == created.Body.GetProperty("id").GetGuid())).IsActive);
                var record = Assert.Single(await AuditAsync(db, created.CorrelationId));
                Assert.Equal(("catalog.shop.create", AdminAuditOutcome.Succeeded, "pooja_shop", created.Body.GetProperty("id").GetString(), adminId),
                    (record.Action, record.Outcome, record.TargetType, record.TargetId, record.ActorUserId));
                Assert.NotNull(record.ActorSessionId);
                Assert.DoesNotContain("+91", record.Changes, StringComparison.Ordinal);
                Assert.DoesNotContain("@", record.Changes, StringComparison.Ordinal);
                Assert.DoesNotContain("Since 1990", record.Changes, StringComparison.Ordinal);
            }
        });
    }

    [Fact]
    public async Task InvalidRequests_Are400ShopInvalid_WithFieldErrors_AndLeaveNoAuditRecord()
    {
        var (_, token) = await SignInAdminAsync();
        var owner = await SeedUserAsync(true, RoleCodes.PoojaShop);

        var cases = new (Reply Reply, string[] Fields)[]
        {
            (await SendAsync(HttpMethod.Post, Shops, token), NameAndOperatedBy), // no body at all
            (await SendAsync(HttpMethod.Post, Shops, token, new { }), NameAndOperatedBy),
            (await SendAsync(HttpMethod.Post, Shops, token, new { name = "Shop", operatedBy = "partner" }), OwnerField),
            (await SendAsync(HttpMethod.Post, Shops, token, new { name = "Shop", operatedBy = "dharma", ownerUserId = owner }), OwnerField),
            (await SendAsync(HttpMethod.Post, Shops, token, new { name = "Shop", operatedBy = "marketplace" }), OperatedByField),
            (await SendAsync(HttpMethod.Post, Shops, token, new { name = new string('n', 201), operatedBy = "dharma", contactEmail = "not-an-email", contactPhone = "call me" }), NameEmailPhone)
        };

        foreach (var (reply, fields) in cases)
        {
            AssertProblem(reply, HttpStatusCode.BadRequest, "shop_invalid");
            Assert.Equal(fields, reply.Body.GetProperty("errors").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
            Assert.Equal("Some fields are invalid.", Text(reply, "detail"));
            await ExecuteAsync(async db => Assert.Empty(await AuditAsync(db, reply.CorrelationId)));
        }

        // A body that is not JSON (or a field of the wrong JSON type) never reaches the shop rules:
        // the framework's validation ProblemDetails, without a code.
        var malformed = await SendRawAsync(HttpMethod.Post, Shops, token, "{ \"name\": ", "application/json");
        Assert.Equal((HttpStatusCode.BadRequest, "application/problem+json"), (malformed.Status, malformed.ContentType));
        Assert.True(malformed.Body.TryGetProperty("errors", out _));
        Assert.False(malformed.Body.TryGetProperty("code", out _));
    }

    [Fact]
    public async Task Create_WithAnIneligibleOwner_Is409_AndOnlyTheDenialIsRecorded()
    {
        var (_, token) = await SignInAdminAsync();
        var inactive = await SeedUserAsync(false, RoleCodes.PoojaShop);
        var customer = await SeedUserAsync(true, RoleCodes.Customer);

        foreach (var (owner, reason, message) in new[]
        {
            (inactive, "owner_inactive", "This user's account is deactivated."),
            (customer, "owner_missing_role", "This user does not have the POOJA_SHOP role. Grant it first."),
            (Guid.NewGuid(), "owner_not_found", "This user does not exist.")
        })
        {
            var reply = await SendAsync(HttpMethod.Post, Shops, token, new { name = $"Refused {reason}", operatedBy = "partner", ownerUserId = owner });

            AssertProblem(reply, HttpStatusCode.Conflict, "owner_not_eligible");
            Assert.Equal(message, reply.Body.GetProperty("errors").GetProperty("ownerUserId")[0].GetString());
            await ExecuteAsync(async db =>
            {
                Assert.False(await db.PoojaShops.AnyAsync(s => s.Name == $"Refused {reason}"));
                var record = Assert.Single(await AuditAsync(db, reply.CorrelationId));
                Assert.Equal(("catalog.shop.create", AdminAuditOutcome.Denied, reason), (record.Action, record.Outcome, record.Reason));
            });
        }
    }

    [Fact]
    public async Task Update_ReplacesTheProfile_UnderIfMatch_AndAnswers428_400_404_412_InThatOrder()
    {
        var (_, token) = await SignInAdminAsync();
        var shopId = await SeedShopAsync(ShopOperatedBy.Dharma, null, active: false, "Profile shop", description: "Old description", city: "Pune");
        var url = $"{Shops}/{shopId}";
        var version = await VersionAsync(shopId);
        var valid = new { name = "Profile shop renamed", city = "Nashik" };

        var noIfMatch = await SendAsync(HttpMethod.Put, url, token, new { name = "" });
        var invalid = await SendAsync(HttpMethod.Put, $"{Shops}/{Guid.NewGuid()}", token, new { name = "" }, version);
        var unknown = await SendAsync(HttpMethod.Put, $"{Shops}/{Guid.NewGuid()}", token, valid, version);
        var stale = await SendAsync(HttpMethod.Put, url, token, valid, "\"v1-638000000000000000\"");

        AssertProblem(noIfMatch, (HttpStatusCode)428, "precondition_required");
        AssertProblem(invalid, HttpStatusCode.BadRequest, "shop_invalid");
        Assert.Equal(NameField, invalid.Body.GetProperty("errors").EnumerateObject().Select(p => p.Name));
        AssertProblem(unknown, HttpStatusCode.NotFound, "shop_not_found");
        AssertProblem(stale, HttpStatusCode.PreconditionFailed, "version_mismatch");

        var updated = await SendAsync(HttpMethod.Put, url, token, valid, version);
        Assert.Equal(HttpStatusCode.OK, updated.Status);
        Assert.Equal($"\"{Text(updated, "version")}\"", updated.ETag);
        Assert.NotEqual(version, updated.ETag);
        // PUT replaces the whole profile: the omitted description is cleared.
        Assert.Equal(("Profile shop renamed", "Nashik", JsonValueKind.Null), (Text(updated, "name"), Text(updated, "city"), updated.Body.GetProperty("description").ValueKind));

        var again = await SendAsync(HttpMethod.Put, url, token, valid, updated.ETag);
        var oldVersion = await SendAsync(HttpMethod.Put, url, token, new { name = "Late edit" }, version);
        Assert.Equal((HttpStatusCode.OK, updated.ETag), (again.Status, again.ETag)); // nothing changed, same version
        AssertProblem(oldVersion, HttpStatusCode.PreconditionFailed, "version_mismatch");

        await ExecuteAsync(async db =>
        {
            foreach (var reply in new[] { noIfMatch, invalid, unknown, again })
                Assert.Empty(await AuditAsync(db, reply.CorrelationId));
            foreach (var reply in new[] { stale, oldVersion })
                Assert.Equal((AdminAuditOutcome.Denied, "version_mismatch"), Pick(Assert.Single(await AuditAsync(db, reply.CorrelationId))));
            var success = Assert.Single(await AuditAsync(db, updated.CorrelationId));
            Assert.Equal(("catalog.shop.update", AdminAuditOutcome.Succeeded), (success.Action, success.Outcome));
            using var changes = JsonDocument.Parse(success.Changes!);
            Assert.Equal("name,description,city", changes.RootElement.GetProperty("after").GetProperty("changedFields").GetString());
            Assert.Equal("Profile shop renamed", (await db.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == shopId)).Name);
        });
    }

    [Fact]
    public async Task Activate_RecordsAdminActivated_RechecksThePartnerOwner_AndChangesNothingWhenAlreadyActive()
    {
        var (_, token) = await SignInAdminAsync();
        var dharmaId = await SeedShopAsync(ShopOperatedBy.Dharma, null, active: false, "Activate dharma");
        var eligible = await SeedUserAsync(true, RoleCodes.PoojaShop);
        var partnerId = await SeedShopAsync(ShopOperatedBy.Partner, eligible, active: false, "Activate partner");
        var lapsed = await SeedUserAsync(true, RoleCodes.PoojaShop);
        var lapsedShopId = await SeedShopAsync(ShopOperatedBy.Partner, lapsed, active: false, "Activate lapsed");
        await ExecuteAsync(db => db.IdentityUsers.Where(u => u.Id == lapsed).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsActive, false)));

        // A reason in the body is ignored: activation always records admin_activated.
        var dharma = await SendAsync(HttpMethod.Post, $"{Shops}/{dharmaId}/activate", token, new { reason = "verification_completed" }, await VersionAsync(dharmaId));
        var partner = await SendAsync(HttpMethod.Post, $"{Shops}/{partnerId}/activate", token, null, await VersionAsync(partnerId));
        var refused = await SendAsync(HttpMethod.Post, $"{Shops}/{lapsedShopId}/activate", token, null, await VersionAsync(lapsedShopId));
        var again = await SendAsync(HttpMethod.Post, $"{Shops}/{dharmaId}/activate", token, null, dharma.ETag);

        Assert.Equal((HttpStatusCode.OK, true), (dharma.Status, dharma.Body.GetProperty("isActive").GetBoolean()));
        Assert.Equal((HttpStatusCode.OK, true), (partner.Status, partner.Body.GetProperty("isActive").GetBoolean()));
        Assert.Equal((HttpStatusCode.OK, dharma.ETag), (again.Status, again.ETag));
        AssertProblem(refused, HttpStatusCode.Conflict, "owner_not_eligible");
        Assert.Equal("The owner's account is deactivated.", refused.Body.GetProperty("errors").GetProperty("ownerUserId")[0].GetString());

        AssertProblem(await SendAsync(HttpMethod.Post, $"{Shops}/{dharmaId}/activate", token), (HttpStatusCode)428, "precondition_required");
        AssertProblem(await SendAsync(HttpMethod.Post, $"{Shops}/{Guid.NewGuid()}/activate", token, null, dharma.ETag), HttpStatusCode.NotFound, "shop_not_found");
        AssertProblem(await SendAsync(HttpMethod.Post, $"{Shops}/{partnerId}/activate", token, null, "\"v1-1\""), HttpStatusCode.PreconditionFailed, "version_mismatch");

        await ExecuteAsync(async db =>
        {
            Assert.Equal((AdminAuditOutcome.Succeeded, "admin_activated"), Pick(Assert.Single(await AuditAsync(db, dharma.CorrelationId))));
            Assert.Equal((AdminAuditOutcome.Succeeded, "admin_activated"), Pick(Assert.Single(await AuditAsync(db, partner.CorrelationId))));
            Assert.Equal((AdminAuditOutcome.Denied, "owner_inactive"), Pick(Assert.Single(await AuditAsync(db, refused.CorrelationId))));
            Assert.Empty(await AuditAsync(db, again.CorrelationId));
            Assert.False((await db.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == lapsedShopId)).IsActive);
        });
    }

    [Fact]
    public async Task Deactivate_RequiresAReasonCode_TakesAnOptionalExplanation_AndNeverChecksTheOwner()
    {
        var (_, token) = await SignInAdminAsync();
        var lapsed = await SeedUserAsync(true, RoleCodes.PoojaShop);
        var shopId = await SeedShopAsync(ShopOperatedBy.Partner, lapsed, active: true, "Deactivate me");
        // The owner's account is deactivated: taking the shop offline must still work.
        await ExecuteAsync(db => db.IdentityUsers.Where(u => u.Id == lapsed).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsActive, false)));
        var url = $"{Shops}/{shopId}/deactivate";
        var version = await VersionAsync(shopId);

        var refusals = new (Reply Reply, string[] Fields)[]
        {
            (await SendAsync(HttpMethod.Post, url, token, null, version), ReasonField), // no body
            (await SendAsync(HttpMethod.Post, url, token, new { reason = "closed" }, version), ReasonField),
            (await SendAsync(HttpMethod.Post, url, token, new { reason = "admin_activated" }, version), ReasonField),
            (await SendAsync(HttpMethod.Post, url, token, new { reason = "other", explanation = "Owner says call +91 98765 43210" }, version), ExplanationField),
            (await SendAsync(HttpMethod.Post, url, token, new { reason = "other", explanation = "Mail owner@example.com" }, version), ExplanationField),
            // The audit trail would store this as [REDACTED]: refused rather than lost.
            (await SendAsync(HttpMethod.Post, url, token, new { reason = "other", explanation = "The bearer of the licence has left" }, version), ExplanationField),
            (await SendAsync(HttpMethod.Post, url, token, new { reason = "other", explanation = string.Concat(Enumerable.Repeat("pooja ", 84))[..501] }, version), ExplanationField)
        };
        foreach (var (reply, fields) in refusals)
        {
            AssertProblem(reply, HttpStatusCode.BadRequest, "shop_invalid");
            Assert.Equal(fields, reply.Body.GetProperty("errors").EnumerateObject().Select(p => p.Name));
        }
        AssertProblem(await SendAsync(HttpMethod.Post, url, token, new { reason = "other" }), (HttpStatusCode)428, "precondition_required");
        AssertProblem(await SendAsync(HttpMethod.Post, $"{Shops}/{Guid.NewGuid()}/deactivate", token, new { reason = "other" }, version), HttpStatusCode.NotFound, "shop_not_found");
        AssertProblem(await SendAsync(HttpMethod.Post, url, token, new { reason = "other" }, "\"v1-1\""), HttpStatusCode.PreconditionFailed, "version_mismatch");

        var withoutExplanation = await SendAsync(HttpMethod.Post, url, token, new { reason = " POLICY_VIOLATION " }, version);
        Assert.Equal((HttpStatusCode.OK, false), (withoutExplanation.Status, withoutExplanation.Body.GetProperty("isActive").GetBoolean()));
        var alreadyInactive = await SendAsync(HttpMethod.Post, url, token, new { reason = "other" }, withoutExplanation.ETag);
        Assert.Equal((HttpStatusCode.OK, withoutExplanation.ETag), (alreadyInactive.Status, alreadyInactive.ETag));

        var dharmaId = await SeedShopAsync(ShopOperatedBy.Dharma, null, active: true, "Deactivate with explanation");
        var withExplanation = await SendAsync(HttpMethod.Post, $"{Shops}/{dharmaId}/deactivate", token,
            new { reason = "temporarily_closed", explanation = "  Closed for renovation from 2026-12-20 to 2027-01-15.  " }, await VersionAsync(dharmaId));
        Assert.Equal(HttpStatusCode.OK, withExplanation.Status);
        Assert.False(withExplanation.Body.TryGetProperty("explanation", out _)); // kept in the audit record, not on the shop

        await ExecuteAsync(async db =>
        {
            foreach (var (reply, _) in refusals)
                Assert.Empty(await AuditAsync(db, reply.CorrelationId));
            Assert.Empty(await AuditAsync(db, alreadyInactive.CorrelationId));
            var plain = Assert.Single(await AuditAsync(db, withoutExplanation.CorrelationId));
            Assert.Equal(("catalog.shop.deactivate", AdminAuditOutcome.Succeeded, "policy_violation"), (plain.Action, plain.Outcome, plain.Reason));
            Assert.DoesNotContain("explanation", plain.Changes, StringComparison.Ordinal);
            var explained = Assert.Single(await AuditAsync(db, withExplanation.CorrelationId));
            Assert.Equal("temporarily_closed", explained.Reason);
            using var changes = JsonDocument.Parse(explained.Changes!);
            Assert.Equal("Closed for renovation from 2026-12-20 to 2027-01-15.", changes.RootElement.GetProperty("after").GetProperty("explanation").GetString());
        });
    }

    [Fact]
    public async Task Ownership_TransfersAndConverts_ChecksTheNewOwner_AndKeepsTheContract()
    {
        var (_, token) = await SignInAdminAsync();
        var ownerA = await SeedUserAsync(true, RoleCodes.PoojaShop);
        var ownerB = await SeedUserAsync(true, RoleCodes.PoojaShop);
        var customer = await SeedUserAsync(true, RoleCodes.Customer);
        var shopId = await SeedShopAsync(ShopOperatedBy.Partner, ownerA, active: true, "Ownership shop");
        var url = $"{Shops}/{shopId}/ownership";

        var transfer = await SendAsync(HttpMethod.Put, url, token, new { operatedBy = "partner", ownerUserId = ownerB }, await VersionAsync(shopId));
        Assert.Equal((HttpStatusCode.OK, ownerB, true), (transfer.Status, transfer.Body.GetProperty("ownerUserId").GetGuid(), transfer.Body.GetProperty("isActive").GetBoolean()));

        var ineligible = await SendAsync(HttpMethod.Put, url, token, new { operatedBy = "partner", ownerUserId = customer }, transfer.ETag);
        AssertProblem(ineligible, HttpStatusCode.Conflict, "owner_not_eligible");
        Assert.Equal("This user does not have the POOJA_SHOP role. Grant it first.", ineligible.Body.GetProperty("errors").GetProperty("ownerUserId")[0].GetString());
        foreach (var (body, fields) in new (object Body, string[] Fields)[]
        {
            (new { operatedBy = "dharma", ownerUserId = ownerA }, OwnerField),
            (new { operatedBy = "partner" }, OwnerField),
            (new { operatedBy = "marketplace" }, OperatedByField)
        })
        {
            var invalid = await SendAsync(HttpMethod.Put, url, token, body, transfer.ETag);
            AssertProblem(invalid, HttpStatusCode.BadRequest, "shop_invalid");
            Assert.Equal(fields, invalid.Body.GetProperty("errors").EnumerateObject().Select(p => p.Name));
        }
        AssertProblem(await SendAsync(HttpMethod.Put, url, token, new { operatedBy = "dharma" }), (HttpStatusCode)428, "precondition_required");
        AssertProblem(await SendAsync(HttpMethod.Put, $"{Shops}/{Guid.NewGuid()}/ownership", token, new { operatedBy = "dharma" }, transfer.ETag), HttpStatusCode.NotFound, "shop_not_found");
        AssertProblem(await SendAsync(HttpMethod.Put, url, token, new { operatedBy = "dharma" }, "\"v1-1\""), HttpStatusCode.PreconditionFailed, "version_mismatch");

        var toDharma = await SendAsync(HttpMethod.Put, url, token, new { operatedBy = "dharma" }, transfer.ETag);
        Assert.Equal((HttpStatusCode.OK, "dharma", JsonValueKind.Null), (toDharma.Status, Text(toDharma, "operatedBy"), toDharma.Body.GetProperty("ownerUserId").ValueKind));
        var toPartner = await SendAsync(HttpMethod.Put, url, token, new { operatedBy = "partner", ownerUserId = ownerA }, toDharma.ETag);
        Assert.Equal((HttpStatusCode.OK, ownerA), (toPartner.Status, toPartner.Body.GetProperty("ownerUserId").GetGuid()));
        var same = await SendAsync(HttpMethod.Put, url, token, new { operatedBy = "partner", ownerUserId = ownerA }, toPartner.ETag);
        Assert.Equal((HttpStatusCode.OK, toPartner.ETag), (same.Status, same.ETag));

        await ExecuteAsync(async db =>
        {
            var kinds = new List<string>();
            foreach (var reply in new[] { transfer, toDharma, toPartner })
            {
                var record = Assert.Single(await AuditAsync(db, reply.CorrelationId));
                Assert.Equal(("catalog.shop.ownership_change", AdminAuditOutcome.Succeeded), (record.Action, record.Outcome));
                using var changes = JsonDocument.Parse(record.Changes!);
                kinds.Add(changes.RootElement.GetProperty("after").GetProperty("change").GetString()!);
            }
            Assert.Equal(["partner_transfer", "partner_to_dharma", "dharma_to_partner"], kinds);
            Assert.Equal((AdminAuditOutcome.Denied, "owner_missing_role"), Pick(Assert.Single(await AuditAsync(db, ineligible.CorrelationId))));
            Assert.Empty(await AuditAsync(db, same.CorrelationId));
        });
    }

    [Fact]
    public async Task EveryShopCommand_IsRefusedToShopOwners_DeRoledAdmins_AndAnonymousCallers_WithoutAnyChange()
    {
        var (ownerId, ownerToken) = await SignInAsync(RoleCodes.PoojaShop);
        var (formerAdmin, formerAdminToken) = await SignInAdminAsync();
        var shopId = await SeedShopAsync(ShopOperatedBy.Partner, ownerId, active: false, "Guarded shop");
        var version = await VersionAsync(shopId);
        // ADMIN removed after sign-in: the token still claims it, but the policy re-reads the roles.
        await ExecuteAsync(db => db.IdentityUserRoles.Where(ur => ur.UserId == formerAdmin).ExecuteDeleteAsync());

        var commands = new (HttpMethod Method, string Url, object? Body)[]
        {
            (HttpMethod.Post, Shops, new { name = "Intruder", operatedBy = "dharma" }),
            (HttpMethod.Put, $"{Shops}/{shopId}", new { name = "Intruder" }),
            (HttpMethod.Post, $"{Shops}/{shopId}/activate", null),
            (HttpMethod.Post, $"{Shops}/{shopId}/deactivate", new { reason = "other" }),
            (HttpMethod.Put, $"{Shops}/{shopId}/ownership", new { operatedBy = "dharma" })
        };
        foreach (var (method, url, body) in commands)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(method, url, ownerToken, body, version)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(method, url, formerAdminToken, body, version)).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(method, url, null, body, version)).Status);
        }

        Assert.Equal(version, await VersionAsync(shopId));
        await ExecuteAsync(async db =>
        {
            Assert.False(await db.PoojaShops.AnyAsync(s => s.Name == "Intruder"));
            Assert.False(await db.AdminAuditEvents.AnyAsync(e => e.TargetId == shopId.ToString() || e.ActorUserId == ownerId || e.ActorUserId == formerAdmin));
        });
    }

    // ---- helpers ----

    private sealed record Reply(HttpStatusCode Status, JsonElement Body, string? ETag, string? Location, string CorrelationId, string? ContentType);

    private static (AdminAuditOutcome, string?) Pick(AdminAuditEventRecord record) => (record.Outcome, record.Reason);

    private static string? Text(Reply reply, string property) => reply.Body.GetProperty(property).GetString();

    private static string[] Names(JsonElement element) => element.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    /// <summary>A ProblemDetails with the API's code, the request's correlation id as traceId, and the shop route as instance.</summary>
    private static void AssertProblem(Reply reply, HttpStatusCode status, string code)
    {
        Assert.True(reply.Status == status, $"expected {(int)status} {code}, got {(int)reply.Status}: {reply.Body}");
        Assert.Equal("application/problem+json", reply.ContentType);
        Assert.Equal(code, reply.Body.GetProperty("code").GetString());
        Assert.Equal((int)status, reply.Body.GetProperty("status").GetInt32());
        Assert.Equal($"https://api.dharma.local/problems/{code}", reply.Body.GetProperty("type").GetString());
        Assert.Equal(reply.CorrelationId, reply.Body.GetProperty("traceId").GetString());
        Assert.StartsWith(Shops, reply.Body.GetProperty("instance").GetString(), StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(reply.Body.GetProperty("detail").GetString()));
    }

    private Task<Reply> SendAsync(HttpMethod method, string url, string? token, object? body = null, string? ifMatch = null) =>
        SendCoreAsync(method, url, token, body is null ? null : JsonContent.Create(body, options: JsonOptions), ifMatch);

    private Task<Reply> SendRawAsync(HttpMethod method, string url, string token, string content, string mediaType) =>
        SendCoreAsync(method, url, token, new StringContent(content, Encoding.UTF8, mediaType), null);

    private async Task<Reply> SendCoreAsync(HttpMethod method, string url, string? token, HttpContent? content, string? ifMatch)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var body = text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
        return new Reply(response.StatusCode, body, response.Headers.ETag?.ToString(), response.Headers.Location?.AbsolutePath,
            response.Headers.TryGetValues("X-Correlation-ID", out var ids) ? ids.Single() : string.Empty, response.Content.Headers.ContentType?.MediaType);
    }

    private async Task<(Guid Id, string Token)> SignInAdminAsync() => await SignInAsync(RoleCodes.Admin);

    private async Task<(Guid Id, string Token)> SignInAsync(string role)
    {
        var (id, phone) = await SeedUserWithPhoneAsync(true, role);
        var request = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = Device });
        var challenge = (await request.Content.ReadFromJsonAsync<Challenge>(JsonOptions))!;
        Assert.True(factory.Otp.TryGetOtp(phone, out var otp));
        var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = challenge.ChallengeId, phoneNumber = phone, otp, deviceId = Device });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        return (id, (await verify.Content.ReadFromJsonAsync<LoginSession>(JsonOptions))!.AccessToken);
    }

    private async Task<Guid> SeedUserAsync(bool active, string role) => (await SeedUserWithPhoneAsync(active, role)).Id;

    private async Task<(Guid Id, string Phone)> SeedUserWithPhoneAsync(bool active, params string[] roleCodes)
    {
        var id = Guid.NewGuid();
        var phone = $"+91975{Interlocked.Increment(ref phoneSequence):D7}";
        await ExecuteAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            db.IdentityUsers.Add(new IdentityUserRecord { Id = id, PhoneNormalized = phone, PhoneLookupHash = phone, DisplayName = "Command test", IsActive = active, CreatedAt = now, UpdatedAt = now });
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
        return (id, phone);
    }

    private async Task<Guid> SeedShopAsync(ShopOperatedBy operatedBy, Guid? owner, bool active, string name, string? description = null, string? city = null)
    {
        var id = Guid.NewGuid();
        await ExecuteAsync(async db =>
        {
            var now = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddMinutes(-1));
            db.PoojaShops.Add(new PoojaShopRecord
            {
                Id = id, OperatedBy = operatedBy, OwnerUserId = owner, Name = name, Description = description, City = city,
                IsActive = active, CreatedAtUtc = now, UpdatedAtUtc = now
            });
            await db.SaveChangesAsync();
        });
        return id;
    }

    private async Task<string> VersionAsync(Guid shopId)
    {
        var version = "";
        await ExecuteAsync(async db => version = EntityVersion.Of((await db.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == shopId)).UpdatedAtUtc));
        return $"\"{version}\"";
    }

    private static Task<List<AdminAuditEventRecord>> AuditAsync(DharmaDbContext db, string correlationId) =>
        db.AdminAuditEvents.AsNoTracking().Where(e => e.CorrelationId == correlationId).ToListAsync();

    private async Task ExecuteAsync(Func<DharmaDbContext, Task> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<DharmaDbContext>());
    }

    private sealed record Challenge(Guid ChallengeId);
    private sealed record LoginSession(string AccessToken);
}
