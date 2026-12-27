using System.Net;
using System.Text.Json;
using Dharma.Identity.Domain;
using Dharma.SharedKernel.Abstractions;
using static Dharma.Admin.Api.Tests.FoodApiKit;

namespace Dharma.Admin.Api.Tests;

/// <summary>Applications and businesses over HTTP: what each side sends, sees and is refused, and what is recorded.</summary>
public sealed class FoodBusinessApiTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    private static readonly string[] PartnerFields = ["contact", "displayName", "id", "legalName", "previousBusinessId", "rejection", "role", "status"];

    [Fact]
    public async Task AnOwner_AppliesForAnotherBusiness_AndBecomesItsOwner()
    {
        var kit = await CreateAsync(factory);
        var ((first, applicant), stranger) = (await kit.ApplyAsync(), await kit.UserAsync());
        // Whatever else the body claims has no effect.
        var body = new
        {
            legalName = " Annapurna Foods LLP ", displayName = "Annapurna", contactPhone = "+91 20-1234 5678", ownerUserId = stranger.Id, status = "approved", role = "manager", id = Guid.NewGuid()
        };
        var reply = await kit.SendAsync(HttpMethod.Post, $"{PartnerRoot}/businesses", applicant, body, correlationId: "food-apply-1");
        Assert.Equal(HttpStatusCode.Created, reply.Status);
        Assert.Equal(PartnerFields, Names(reply.Body));
        Assert.Equal(("Annapurna Foods LLP", "pending_approval", "owner"), (reply.Text("legalName"), reply.Text("status"), reply.Text("role")));
        Assert.Equal("+912012345678", reply.Body.GetProperty("contact").GetProperty("contactPhone").GetString());

        var id = Id(reply.Body);
        Assert.Equal(reply.Body.ToString(), (await kit.GetAsync($"{PartnerRoot}/businesses/{id}", applicant)).ToString());
        Assert.Equal(new[] { first, id }.Order(), (await kit.GetAsync($"{PartnerRoot}/businesses", applicant)).EnumerateArray().Select(Id).Order());
        var member = Assert.Single((await kit.GetAsync($"{AdminRoot}/businesses/{id}/members", kit.Admin)).EnumerateArray());
        Assert.Equal((applicant.Id, "owner", true), (member.GetProperty("userId").GetGuid(), member.GetProperty("role").GetString(), member.GetProperty("isActive").GetBoolean()));
        var record = Assert.Single(kit.Audit(id));
        Assert.Equal(("food.business.apply", AdminAuditOutcome.Succeeded, applicant.Id, "food-apply-1"), (record.Action, record.Outcome, record.Actor.UserId, record.Actor.CorrelationId));
    }

    /// <summary>The accepted rule: the first application is entered by an administrator, and only owners apply for another business.</summary>
    [Fact]
    public async Task NobodyButAnActiveOwner_AppliesForAnotherBusiness()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApprovedAsync();
        var (demoted, demotedMembership) = await kit.MemberAsync(business, "owner");
        await kit.ChangeMemberAsync(business, demotedMembership, HttpMethod.Put, "role", new { role = "manager" });
        var (revoked, revokedMembership) = await kit.MemberAsync(business, "owner");
        await kit.ChangeMemberAsync(business, revokedMembership, HttpMethod.Post, "revoke");
        var (archived, archivedOwner) = await kit.ApplyAsync();
        await kit.DecideAsync(archived, "archive", new { reason = "withdrawn" });
        foreach (var user in new[]
        {
            (await kit.MemberAsync(business, "manager")).User, (await kit.MemberAsync(business, "kitchen_staff")).User, demoted, revoked, archivedOwner,
            await kit.UserAsync(), await kit.UserAsync(RoleCodes.Customer), await kit.UserAsync(RoleCodes.PoojaShop), kit.Admin
        })
        {
            var before = factory.Food.Stored;
            await kit.RefusedAsync(HttpStatusCode.Forbidden, "permission_denied", HttpMethod.Post, $"{PartnerRoot}/businesses", user, Application());
            Assert.Same(before, factory.Food.Stored);
        }
        await kit.OkAsync(HttpMethod.Post, $"{PartnerRoot}/businesses", owner, Application());
    }

    /// <summary>The state of the owned business makes no difference, as long as it is not archived.</summary>
    [Theory]
    [InlineData("pending")]
    [InlineData("suspended")]
    [InlineData("rejected")]
    public async Task AnOwner_AppliesForAnotherBusiness_InEveryStateOfTheFirst(string state)
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        if (state == "suspended") await kit.DecideAsync(business, "approve");
        if (state != "pending") await kit.DecideAsync(business, state == "suspended" ? "suspend" : "reject", state == "rejected" ? new { reason = "not_eligible" } : null);
        await kit.OkAsync(HttpMethod.Post, $"{PartnerRoot}/businesses", owner, Application());
    }

    [Fact]
    public async Task InvalidApplications_NameTheField_AndCreateNothing()
    {
        var kit = await CreateAsync(factory);
        var (_, user) = await kit.ApplyAsync();
        foreach (var (body, field) in new (object?, string)[]
        {
            (null, "legalName"), (new { displayName = "A", contactPhone = "+912012345678" }, "legalName"), (new { legalName = "A", displayName = "A" }, "contactPhone"),
            (new { legalName = "A", displayName = "A", contactPhone = "12345" }, "contactPhone"), (new { legalName = "A", displayName = "A", contactPhone = "+912012345678", contactEmail = "nobody" }, "contactEmail"),
            (new { legalName = "A", displayName = "A", contactPhone = "+912012345678", gstin = "short" }, "gstin"), (new { legalName = 5 }, "$.legalName"), (new { legalName = "A", previousBusinessId = "x" }, "$.previousBusinessId")
        })
        {
            var reply = await kit.RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", HttpMethod.Post, $"{PartnerRoot}/businesses", user, body);
            Assert.Contains(field, Names(reply.Body.GetProperty("errors")));
        }
        Assert.Equal(1, (await kit.GetAsync($"{PartnerRoot}/businesses", user)).GetArrayLength());
    }

    [Fact]
    public async Task AnAdministrator_Approves_Suspends_Reinstates_AndEveryStepIsRecorded()
    {
        var kit = await CreateAsync(factory);
        var (id, owner) = await kit.ApplyAsync();
        var url = $"{AdminRoot}/businesses/{id}";
        var loaded = await kit.SendAsync(HttpMethod.Get, url, kit.Admin);
        Assert.Equal("\"b1-1\"", loaded.ETag);
        await kit.RefusedAsync(HttpStatusCode.Conflict, "business_status_conflict", HttpMethod.Post, url + "/suspend", kit.Admin, null, loaded.ETag);
        foreach (var (action, status) in new[] { ("approve", "approved"), ("suspend", "suspended"), ("reinstate", "approved") })
        {
            Assert.Equal(status, (await kit.DecideAsync(id, action)).GetProperty("status").GetString());
            Assert.Equal(status, (await kit.GetAsync($"{PartnerRoot}/businesses/{id}", owner)).GetProperty("status").GetString());
        }
        await kit.RefusedAsync(HttpStatusCode.PreconditionFailed, "version_mismatch", HttpMethod.Post, url + "/suspend", kit.Admin, null, loaded.ETag);
        Assert.Equal(["food.business.create Succeeded ", "food.business.suspend Denied business_status_conflict", "food.business.approve Succeeded ", "food.business.suspend Succeeded ",
            "food.business.reinstate Succeeded ", "food.business.suspend Denied version_mismatch"], kit.Audit(id).Select(entry => $"{entry.Action} {entry.Outcome} {entry.Reason}"));
        Assert.All(kit.Audit(id), entry => Assert.Equal(kit.Admin.Id, entry.Actor.UserId));
    }

    [Fact]
    public async Task ARejection_NeedsAKnownReason_IsFinal_AndTheApplicantNeverSeesTheNote()
    {
        var kit = await CreateAsync(factory);
        var (id, owner) = await kit.ApplyAsync();
        var url = $"{AdminRoot}/businesses/{id}/reject";
        const string version = "\"b1-1\"";
        foreach (var (body, code) in new (object?, string)[]
        {
            (null, "food_request_invalid"), (new { reason = "Other", note = "x" }, "food_request_invalid"), (new { reason = "because" }, "food_request_invalid"), (new { reason = "other" }, "internal_note_required"),
            (new { reason = "other", note = "  " }, "internal_note_required"), (new { reason = "not_eligible", note = new string('x', 501) }, "internal_note_too_long")
        })
            await kit.RefusedAsync(HttpStatusCode.BadRequest, code, HttpMethod.Post, url, kit.Admin, body, version);

        const string note = "The register names another company";
        var rejected = await kit.OkAsync(HttpMethod.Post, url, kit.Admin, new { reason = "other", note }, version);
        Assert.Equal(("other", note, kit.Admin.Id), (rejected.GetProperty("rejection").GetProperty("reason").GetString(), rejected.GetProperty("rejection").GetProperty("note").GetString(),
            rejected.GetProperty("rejection").GetProperty("rejectedByUserId").GetGuid()));

        foreach (var path in new[] { $"{PartnerRoot}/businesses", $"{PartnerRoot}/businesses/{id}" })
        {
            var seen = await kit.GetAsync(path, owner);
            var business = seen.ValueKind == JsonValueKind.Array ? seen[0] : seen;
            Assert.Equal("rejected", business.GetProperty("status").GetString());
            Assert.Equal(["reason", "rejectedAtUtc"], Names(business.GetProperty("rejection")));
            Assert.DoesNotContain(note, seen.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(kit.Admin.Id.ToString(), seen.ToString(), StringComparison.Ordinal);
        }
        foreach (var action in new[] { "approve", "suspend", "reinstate" })
            await kit.RefusedAsync(HttpStatusCode.Conflict, "business_status_conflict", HttpMethod.Post, $"{AdminRoot}/businesses/{id}/{action}", kit.Admin, null, "\"b1-2\"");
        await kit.RefusedAsync(HttpStatusCode.Conflict, "business_status_conflict", HttpMethod.Post, $"{PartnerRoot}/businesses/{id}/outlets", owner, Outlet());
        Assert.DoesNotContain(kit.Audit(id), entry => entry.After?.Values.Contains(note) == true);
    }

    [Fact]
    public async Task ANewApplication_FollowsOnlyTheOwnRejectedOne()
    {
        var kit = await CreateAsync(factory);
        var (first, owner) = await kit.ApplyAsync();
        var (manager, _) = await kit.MemberAsync(first, "manager");
        var stranger = await kit.UserAsync();
        const string url = $"{PartnerRoot}/businesses";
        await kit.RefusedAsync(HttpStatusCode.Conflict, "previous_application_not_rejected", HttpMethod.Post, url, owner, Application(Guid.Parse(first)));
        await kit.DecideAsync(first, "reject", new { reason = "documents_incomplete" });

        var unknown = await kit.RefusedAsync(HttpStatusCode.NotFound, "business_not_found", HttpMethod.Post, url, owner, Application(Guid.NewGuid()));
        var foreign = await kit.RefusedAsync(HttpStatusCode.NotFound, "business_not_found", HttpMethod.Post, url, stranger, Application(Guid.Parse(first)));
        Assert.Equal(unknown.Text("detail"), foreign.Text("detail"));
        await kit.RefusedAsync(HttpStatusCode.Forbidden, "permission_denied", HttpMethod.Post, url, manager, Application(Guid.Parse(first)));

        var second = await kit.OkAsync(HttpMethod.Post, url, owner, Application(Guid.Parse(first)));
        Assert.Equal((first, "pending_approval"), (second.GetProperty("previousBusinessId").GetString(), second.GetProperty("status").GetString()));
        Assert.NotEqual(first, Id(second));
        Assert.Equal("rejected", (await kit.GetAsync($"{url}/{first}", owner)).GetProperty("status").GetString());
        Assert.Equal("approved", (await kit.DecideAsync(Id(second), "approve")).GetProperty("status").GetString());
    }

    [Fact]
    public async Task ContactAndTaxData_AreOnlyForOwners()
    {
        var kit = await CreateAsync(factory);
        var (id, owner) = await kit.ApprovedAsync();
        Assert.Equal("27ABCDE1234F1Z5", (await kit.GetAsync($"{PartnerRoot}/businesses/{id}", owner)).GetProperty("contact").GetProperty("gstin").GetString());
        foreach (var role in new[] { "manager", "kitchen_staff" })
        {
            var (user, _) = await kit.MemberAsync(id, role);
            var seen = await kit.GetAsync($"{PartnerRoot}/businesses/{id}", user);
            Assert.Equal((role, JsonValueKind.Null), (seen.GetProperty("role").GetString(), seen.GetProperty("contact").ValueKind));
            Assert.DoesNotContain("27ABCDE1234F1Z5", (await kit.GetAsync($"{PartnerRoot}/businesses", user)).ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TheListForAdministrators_FiltersAndPages_OldestFirst()
    {
        await using var own = new AdminApiFactory(); // alone, so that the numbers are exact
        var kit = await CreateAsync(own);
        var ids = new List<string>();
        for (var i = 0; i < 5; i++) ids.Add((await kit.ApplyAsync()).Id);
        await kit.DecideAsync(ids[1], "approve");
        await kit.DecideAsync(ids[2], "reject", new { reason = "not_eligible" });
        await kit.DecideAsync(ids[4], "archive", new { reason = "withdrawn" });
        const string url = $"{AdminRoot}/businesses";
        foreach (var (query, expected, total) in new (string, int[], int)[]
        {
            ("", [0, 1, 2, 3], 4), ("?status=pending_approval", [0, 3], 2), ("?status=rejected", [2], 1), ("?status=suspended", [], 0), ("?archived=true", [4], 1),
            ("?page=1&pageSize=3", [0, 1, 2], 4), ("?page=2&pageSize=3", [3], 4), ("?page=3&pageSize=3", [], 4)
        })
        {
            var page = await kit.GetAsync(url + query, kit.Admin);
            Assert.Equal(expected.Select(index => ids[index]), page.GetProperty("items").EnumerateArray().Select(Id));
            Assert.Equal(total, page.GetProperty("totalCount").GetInt32());
        }
        var row = (await kit.GetAsync(url + "?status=rejected", kit.Admin)).GetProperty("items")[0];
        Assert.Equal(("Annapurna", "not_eligible", "b1-2"), (row.GetProperty("displayName").GetString(), row.GetProperty("rejectionReason").GetString(), row.GetProperty("version").GetString()));
        foreach (var (query, field) in new[] { ("status=Approved", "status"), ("page=0", "page"), ("page=x", "page"), ("pageSize=101", "pageSize"), ("archived=maybe", "archived"), ($"page={int.MaxValue}&pageSize=100", "page") })
            Assert.Equal([field], Names((await kit.RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", HttpMethod.Get, $"{url}?{query}", kit.Admin)).Body.GetProperty("errors")));
    }

    [Fact]
    public async Task Administrators_EnterApplications_CorrectThem_AndArchiveThem()
    {
        var kit = await CreateAsync(factory);
        var owner = await kit.UserAsync();
        const string root = $"{AdminRoot}/businesses";
        var application = new { legalName = "A", displayName = "A", contactPhone = "+912012345678", ownerUserId = (Guid?)owner.Id };
        await kit.RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", HttpMethod.Post, root, kit.Admin, application with { ownerUserId = null });
        await kit.RefusedAsync(HttpStatusCode.NotFound, "user_not_found", HttpMethod.Post, root, kit.Admin, application with { ownerUserId = Guid.NewGuid() });
        var created = await kit.SendAsync(HttpMethod.Post, root, kit.Admin, application);
        var id = Id(created.Body);
        Assert.Equal((HttpStatusCode.Created, "\"b1-1\""), (created.Status, created.ETag));
        await kit.GetAsync($"{PartnerRoot}/businesses/{id}", owner);

        var corrected = await kit.OkAsync(HttpMethod.Put, $"{root}/{id}/profile", kit.Admin, new { contactPhone = "+912099999999", gstin = "27abcde1234f1z5" }, created.ETag);
        Assert.Equal(("+912099999999", "27ABCDE1234F1Z5"), (corrected.GetProperty("contact").GetProperty("contactPhone").GetString(), corrected.GetProperty("contact").GetProperty("gstin").GetString()));
        var renamed = await kit.SendAsync(HttpMethod.Put, $"{root}/{id}/names", kit.Admin, new { legalName = "New LLP", displayName = "New" }, Version(corrected.GetProperty("names")));
        Assert.Equal((HttpStatusCode.OK, "\"g1-2\"", "New LLP"), (renamed.Status, renamed.ETag, renamed.Text("legalName")));

        // An outlet has to be archived before its business. Afterwards the partner sees neither.
        var outlet = await kit.AddOutletAsync(id, owner);
        var version = Version(await kit.GetAsync($"{root}/{id}", kit.Admin));
        await kit.RefusedAsync(HttpStatusCode.Conflict, "business_has_outlets", HttpMethod.Post, $"{root}/{id}/archive", kit.Admin, new { reason = "withdrawn" }, version);
        await kit.OutletAsync(outlet, HttpMethod.Post, "archive", new { reason = "other", note = "Entered twice" });
        await kit.RefusedAsync(HttpStatusCode.Conflict, "archive_reason_conflict", HttpMethod.Post, $"{root}/{id}/archive", kit.Admin, new { reason = "rejected" }, version);
        Assert.Equal(0, (await kit.GetAsync($"{PartnerRoot}/businesses/{id}/outlets", owner)).GetArrayLength());
        await kit.RefusedAsync(HttpStatusCode.NotFound, "outlet_not_found", HttpMethod.Get, $"{PartnerRoot}/outlets/{outlet}", owner);
        Assert.True((await kit.GetAsync($"{root}/{id}/outlets", kit.Admin))[0].GetProperty("isArchived").GetBoolean());
        Assert.Equal("withdrawn", (await kit.DecideAsync(id, "archive", new { reason = "withdrawn" })).GetProperty("archive").GetProperty("reason").GetString());
        await kit.RefusedAsync(HttpStatusCode.NotFound, "business_not_found", HttpMethod.Get, $"{PartnerRoot}/businesses/{id}", owner);
        Assert.Equal(0, (await kit.GetAsync($"{PartnerRoot}/businesses", owner)).GetArrayLength());
    }

    [Fact]
    public async Task ADeactivatedLastOwner_LeavesAnAlert_AndTheBusinessCannotBeApproved()
    {
        var kit = await CreateAsync(factory);
        var (id, owner) = await kit.ApplyAsync();
        async Task<bool> AlertedAsync() => (await kit.GetAsync($"{AdminRoot}/businesses/without-owner", kit.Admin)).EnumerateArray().Any(alert => alert.GetProperty("businessId").GetString() == id);
        Assert.False(await AlertedAsync());
        owner.Account.IsActive = false; // never blocked by the rule about the last owner
        await factory.Identity.SaveUserAsync(owner.Account, default);
        Assert.True(await AlertedAsync());
        await kit.RefusedAsync(HttpStatusCode.Conflict, "business_owner_required", HttpMethod.Post, $"{AdminRoot}/businesses/{id}/approve", kit.Admin, null, "\"b1-1\"");
        await kit.MemberAsync(id, "owner");
        Assert.False(await AlertedAsync());
        await kit.DecideAsync(id, "approve");
    }

    private static string[] Names(JsonElement body) => [.. body.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)];
}
