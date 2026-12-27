using System.Net;
using Dharma.Identity.Domain;
using static Dharma.Admin.Api.Tests.FoodApiKit;

namespace Dharma.Admin.Api.Tests;

/// <summary>Members over HTTP: adding, roles, outlets, ownership and revocation, and what the member can do with the next request.</summary>
public sealed class FoodMemberApiTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    [Fact]
    public async Task AMember_IsAddedOnce_WithAKnownRole_AndOnlyWithOutletsOfTheBusiness()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        var (foreignBusiness, foreignOwner) = await kit.ApplyAsync();
        var foreign = await kit.AddOutletAsync(foreignBusiness, foreignOwner);
        var user = await kit.UserAsync();
        var inactive = await kit.UserAsync();
        inactive.Account.IsActive = false;
        await factory.Identity.SaveUserAsync(inactive.Account, default);
        var url = $"{AdminRoot}/businesses/{business}/members";
        foreach (var (status, code, body) in new (int, string, object?)[]
        {
            (400, "food_request_invalid", null), (400, "food_request_invalid", new { userId = user.Id, role = "Owner" }), (400, "food_request_invalid", new { userId = user.Id, role = "admin" }),
            (400, "food_request_invalid", new { role = "manager" }), (400, "food_request_invalid", new { userId = user.Id, role = "manager", outletIds = new[] { Guid.Empty } }),
            (400, "owner_outlets_not_allowed", new { userId = user.Id, role = "owner", outletIds = new[] { outlet } }), (404, "user_not_found", new { userId = Guid.NewGuid(), role = "manager" }),
            (409, "user_inactive", new { userId = inactive.Id, role = "manager" }), (404, "outlet_not_found", new { userId = user.Id, role = "manager", outletIds = new[] { outlet, foreign } }),
            (404, "outlet_not_found", new { userId = user.Id, role = "manager", outletIds = new[] { Guid.NewGuid() } }), (409, "member_exists", new { userId = owner.Id, role = "manager" })
        })
            await kit.RefusedAsync((HttpStatusCode)status, code, HttpMethod.Post, url, kit.Admin, body);
        await kit.RefusedAsync(HttpStatusCode.NotFound, "business_not_found", HttpMethod.Post, $"{AdminRoot}/businesses/{Guid.NewGuid()}/members", kit.Admin, new { userId = user.Id, role = "manager" });
        await kit.RefusedAsync(HttpStatusCode.NotFound, "business_not_found", HttpMethod.Get, $"{AdminRoot}/businesses/{Guid.NewGuid()}/members", kit.Admin);

        var added = await kit.SendAsync(HttpMethod.Post, url, kit.Admin, new { userId = user.Id, role = "manager", outletIds = new[] { outlet, outlet } });
        Assert.Equal((HttpStatusCode.Created, "\"m1-1\"", outlet), (added.Status, added.ETag, Assert.Single(added.Body.GetProperty("outletIds").EnumerateArray()).GetString()));
        await kit.GetAsync($"{PartnerRoot}/outlets/{outlet}", user);
        await kit.RefusedAsync(HttpStatusCode.NotFound, "outlet_not_found", HttpMethod.Put, $"{url}/{Id(added.Body)}/outlets", kit.Admin, new { outletIds = new[] { foreign } }, added.ETag);
        await kit.RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", HttpMethod.Put, $"{url}/{Id(added.Body)}/outlets", kit.Admin, new { }, added.ETag);
        // A member is found only in its own business.
        await kit.RefusedAsync(HttpStatusCode.NotFound, "member_not_found", HttpMethod.Post, $"{AdminRoot}/businesses/{foreignBusiness}/members/{Id(added.Body)}/revoke", kit.Admin, null, added.ETag);
        Assert.Equal(2, (await kit.GetAsync(url, kit.Admin)).GetArrayLength());
    }

    [Fact]
    public async Task ChangesOfRoleOutletsAndMembership_ApplyWithTheNextRequest()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var (first, second) = (await kit.AddOutletAsync(business, owner), await kit.AddOutletAsync(business, owner));
        var (user, member) = await kit.MemberAsync(business, "kitchen_staff", first);
        async Task<int> HoursAsync(string outlet) => (int)(await kit.SendAsync(HttpMethod.Put, $"{PartnerRoot}/outlets/{outlet}/hours", user, AllWeek, await kit.OutletVersionAsync(outlet))).Status;
        async Task ChangeAsync(HttpMethod method, string action, object? body = null) => Assert.Equal(HttpStatusCode.OK, (await kit.ChangeMemberAsync(business, member, method, action, body)).Status);

        Assert.Equal((403, 404), (await HoursAsync(first), await HoursAsync(second)));
        await ChangeAsync(HttpMethod.Put, "role", new { role = "manager" });
        Assert.Equal((200, 404), (await HoursAsync(first), await HoursAsync(second)));
        await ChangeAsync(HttpMethod.Put, "outlets", new { outletIds = new[] { second } });
        Assert.Equal((404, 200), (await HoursAsync(first), await HoursAsync(second)));
        await ChangeAsync(HttpMethod.Put, "role", new { role = "owner" });
        Assert.Equal((200, 200), (await HoursAsync(first), await HoursAsync(second)));
        await ChangeAsync(HttpMethod.Post, "revoke");
        Assert.Equal((404, 404), (await HoursAsync(first), await HoursAsync(second)));
        await kit.RefusedAsync(HttpStatusCode.NotFound, "business_not_found", HttpMethod.Get, $"{PartnerRoot}/businesses/{business}", user);
        Assert.Equal(0, (await kit.GetAsync($"{PartnerRoot}/businesses", user)).GetArrayLength());
        ShopApiDriver.AssertProblem(await kit.ChangeMemberAsync(business, member, HttpMethod.Put, "role", new { role = "manager" }), HttpStatusCode.Conflict, "member_revoked");
        await ChangeAsync(HttpMethod.Post, "restore");
        Assert.Equal((200, 200), (await HoursAsync(first), await HoursAsync(second)));
    }

    [Fact]
    public async Task TheLastOwnerWhoCanSignIn_IsNeverRemoved()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var first = await kit.OwnerMembershipAsync(business, owner);
        ShopApiDriver.AssertProblem(await kit.ChangeMemberAsync(business, first, HttpMethod.Post, "revoke"), HttpStatusCode.Conflict, "last_owner");
        ShopApiDriver.AssertProblem(await kit.ChangeMemberAsync(business, first, HttpMethod.Put, "role", new { role = "manager" }), HttpStatusCode.Conflict, "last_owner");

        // Several owners are possible. One whose account is inactive does not count.
        var (second, secondMembership) = await kit.MemberAsync(business, "owner");
        second.Account.IsActive = false;
        await factory.Identity.SaveUserAsync(second.Account, default);
        ShopApiDriver.AssertProblem(await kit.ChangeMemberAsync(business, first, HttpMethod.Post, "revoke"), HttpStatusCode.Conflict, "last_owner");
        second.Account.IsActive = true;
        await factory.Identity.SaveUserAsync(second.Account, default);
        Assert.Equal(HttpStatusCode.OK, (await kit.ChangeMemberAsync(business, first, HttpMethod.Post, "revoke")).Status);
        ShopApiDriver.AssertProblem(await kit.ChangeMemberAsync(business, secondMembership, HttpMethod.Post, "revoke"), HttpStatusCode.Conflict, "last_owner");
        Assert.Equal(3, kit.Audit(first).Count(entry => entry.Reason == "last_owner"));
    }

    [Fact]
    public async Task ATransfer_IsOneChange_AndAlwaysSaysWhatBecomesOfThePreviousOwner()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var from = await kit.OwnerMembershipAsync(business, owner);
        var (user, to) = await kit.MemberAsync(business, "manager");
        foreach (var body in new object?[] { null, new { toMembershipId = to }, new { previousOwner = "manager" }, new { toMembershipId = to, previousOwner = "owner" }, new { toMembershipId = from, previousOwner = "manager" } })
            ShopApiDriver.AssertProblem(await kit.ChangeMemberAsync(business, from, HttpMethod.Post, "transfer-ownership", body), HttpStatusCode.BadRequest, "food_request_invalid");
        var receiver = await kit.ChangeMemberAsync(business, from, HttpMethod.Post, "transfer-ownership", new { toMembershipId = to, previousOwner = "kitchen_staff" });
        Assert.Equal((HttpStatusCode.OK, to, "owner"), (receiver.Status, Id(receiver.Body), receiver.Text("role")));
        Assert.Equal("kitchen_staff", (await kit.FindMemberAsync(business, from)).GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.OK, (await kit.ChangeMemberAsync(business, to, HttpMethod.Post, "transfer-ownership", new { toMembershipId = from, previousOwner = "revoke" })).Status);
        await kit.RefusedAsync(HttpStatusCode.NotFound, "business_not_found", HttpMethod.Get, $"{PartnerRoot}/businesses/{business}", user);
    }

    [Fact]
    public async Task TwoOwnersRevokedAtTheSameTime_LeaveOne()
    {
        var kit = await CreateAsync(factory);
        for (var round = 0; round < 20; round++)
        {
            var (business, owner) = await kit.ApplyAsync();
            var first = await kit.OwnerMembershipAsync(business, owner);
            var (_, second) = await kit.MemberAsync(business, "owner");
            var replies = await Task.WhenAll(new[] { first, second }.Select(member => Task.Run(() => kit.SendAsync(HttpMethod.Post, $"{AdminRoot}/businesses/{business}/members/{member}/revoke", kit.Admin, null, "\"m1-1\""))));
            Assert.Equal([null, "last_owner"], replies.Select(reply => reply.Code).Order());
        }
    }

    [Fact]
    public async Task AMembership_IsNoSignInRole()
    {
        var kit = await CreateAsync(factory);
        var (_, owner) = await kit.ApprovedAsync();
        Assert.Empty(await factory.Identity.GetUserRolesAsync(owner.Id, default));
        // Neither the administration nor the area of the Pooja shops opens, although the token claims both roles.
        foreach (var url in new[] { "/api/v1/admin/shops", "/api/v1/admin/users", "/api/v1/partner/shops", "/api/v1/auth/me" }) Assert.Equal(HttpStatusCode.Forbidden, (await kit.SendAsync(HttpMethod.Get, url, owner)).Status);
        // And a Pooja shop owner is no food partner.
        var shopOwner = await kit.UserAsync(RoleCodes.PoojaShop);
        Assert.Equal(0, (await kit.GetAsync($"{PartnerRoot}/businesses", shopOwner)).GetArrayLength());
    }
}
