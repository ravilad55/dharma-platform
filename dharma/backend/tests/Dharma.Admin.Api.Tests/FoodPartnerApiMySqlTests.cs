using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Infrastructure.Persistence;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>What Phase 1C added, on MySQL: the partner's application, lists and commands, also at the same time as changes by an administrator.</summary>
public sealed class FoodPartnerApiMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    private static readonly FoodOwnApplication Application = new("Annapurna Foods LLP", "Annapurna", FoodHost.Contact);

    [Fact]
    public async Task AnOwner_AppliesForAnotherBusiness_IsRejected_AppliesAgain_AndSeesAllInTheOwnList()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (user, stranger) = (await host.AddUserAsync(), await host.AddUserAsync());
        Assert.Empty(await host.Partner(service => service.ListBusinessesAsync(user)));
        // Without a membership, and as a manager, nobody applies: the administrator enters the first application.
        await FoodHost.RefusedAsync("permission_denied", 403, () => host.Partner(service => service.ApplyAsync(FoodHost.ActorOf(user), Application)));
        var entered = (await host.ApplyAsync(user)).Business.Business.Id;
        var manager = await host.AddMemberAsync(entered, FoodMemberRole.Manager);
        await FoodHost.RefusedAsync("permission_denied", 403, () => host.Partner(service => service.ApplyAsync(FoodHost.ActorOf(manager.UserId), Application)));
        var first = await host.Partner(service => service.ApplyAsync(FoodHost.ActorOf(user), Application));
        var id = first.Details.Business.Id;
        Assert.Equal((FoodMemberRole.Owner, BusinessStatus.PendingApproval), (first.Role, first.Details.Business.Status));
        Assert.Equal(first, await host.Partner(service => service.GetBusinessAsync(user, id)));
        Assert.Null(await host.Partner(service => service.GetBusinessAsync(stranger, id)));
        Assert.Null(await host.Partner(service => service.ListOutletsAsync(stranger, id)));

        var again = Application with { PreviousBusinessId = id };
        await FoodHost.RefusedAsync("previous_application_not_rejected", 409, () => host.Partner(service => service.ApplyAsync(FoodHost.ActorOf(user), again)));
        await host.Business(service => service.RejectAsync(host.Admin, id, RejectionReason.NotEligible, null, first.Details.ETag));
        await FoodHost.RefusedAsync("business_not_found", 404, () => host.Partner(service => service.ApplyAsync(FoodHost.ActorOf(stranger), again)));
        var second = await host.Partner(service => service.ApplyAsync(FoodHost.ActorOf(user), again));
        Assert.Equal(new[] { entered, id, second.Details.Business.Id }.Order(), (await host.Partner(service => service.ListBusinessesAsync(user))).Select(own => own.Details.Business.Id).Order());
        Assert.Equal(["food.business.apply Succeeded"], await host.AuditAsync(second.Details.Business.Id));

        await host.DeactivateAsync(user);
        Assert.Empty(await host.Partner(service => service.ListBusinessesAsync(user)));
        Assert.NotEqual("ok", await FoodHost.OutcomeAsync(() => host.Partner(service => service.ApplyAsync(FoodHost.ActorOf(user), Application))));
    }

    [Fact]
    public async Task Outlets_AreListedByNameAndReach_AndPartnerChangesAreStored()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, owner) = await host.ApplyAsync();
        var id = business.Business.Id;
        Task<FoodOutletDetails> AddAsync(Guid user, string name) =>
            host.Outlets(service => service.CreateAsync(FoodHost.CallerOf(user), id, OutletKind.CloudKitchen, FoodHost.Address with { Name = name }, "Asia/Kolkata"));
        var (b, a) = (await AddAsync(owner.UserId, "B"), await AddAsync(owner.UserId, "A"));
        var manager = await host.AddMemberAsync(id, FoodMemberRole.Manager, b.Id);
        await FoodHost.RefusedAsync("permission_denied", 403, () => AddAsync(manager.UserId, "C"));
        async Task<Guid[]> ListAsync(Guid user) => [.. (await host.Partner(service => service.ListOutletsAsync(user, id)))!.Select(outlet => outlet.Id)];
        Assert.Equal([a.Id, b.Id], await ListAsync(owner.UserId));
        Assert.Equal([b.Id], await ListAsync(manager.UserId));

        var caller = FoodHost.CallerOf(manager.UserId);
        var changed = await host.Outlets(service => service.UpdateContactAsync(caller, b.Id, "+912077777777", "मिठाई", b.ETag));
        changed = await host.Outlets(service => service.SetServicesAsync(caller, b.Id, false, true, false, changed.ETag));
        var stored = (await host.Outlets(service => service.GetAsync(caller, b.Id)))!;
        Assert.Equal(("B", "+912077777777", "मिठाई", 3L), (stored.Profile.Name, stored.Profile.ContactPhone, stored.Profile.Description, stored.Version));
        await FoodHost.RefusedAsync("outlet_not_found", 404, () => host.Outlets(service => service.UpdateContactAsync(caller, a.Id, "+912077777777", null, a.ETag)));

        await host.Outlets(service => service.ArchiveAsync(host.Admin, a.Id, ArchiveReason.Other, "Entered twice", a.ETag));
        Assert.Equal([b.Id], await ListAsync(owner.UserId));
        Assert.Equal(2, (await host.Business(service => service.ListOutletsAsync(id)))!.Count);
    }

    [Fact]
    public async Task TheListOfBusinesses_PagesOverMySql_WithoutGapsOrRepetition()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var ids = new HashSet<Guid>();
        for (var i = 0; i < 5; i++) ids.Add((await host.ApplyAsync()).Business.Business.Id);
        var seen = new List<FoodBusinessListItem>();
        for (var page = 1; ; page++)
        {
            var result = await host.Business(service => service.ListAsync(FoodBusinessQuery.Create("pending_approval", false, page, 2)));
            seen.AddRange(result.Items);
            if (seen.Count >= result.TotalCount || result.Items.Count == 0) break;
        }
        // Other tests of this class share the database: only the own ones are counted.
        Assert.Equal(seen.Count, seen.Select(item => item.Organization.Id).Distinct().Count());
        Assert.Equal(5, seen.Count(item => ids.Contains(item.Organization.Id)));
        Assert.Equal(seen.OrderBy(item => item.CreatedAtUtc).Select(item => item.CreatedAtUtc), seen.Select(item => item.CreatedAtUtc));
    }

    [Fact]
    public async Task ANewOutletAndARevocationAtTheSameTime_NeverBlockEachOtherForGood_AndTheRevocationHolds()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        for (var round = 0; round < 5; round++)
        {
            var (business, _) = await host.ApplyAsync();
            var id = business.Business.Id;
            var second = await host.AddMemberAsync(id, FoodMemberRole.Owner);
            Task<FoodOutletDetails> CreateAsync() => host.Outlets(service => service.CreateAsync(FoodHost.CallerOf(second.UserId), id, OutletKind.Restaurant, FoodHost.Address, "Asia/Kolkata"));
            var outcomes = await host.RaceAsync($"SELECT `Id` FROM `partner_memberships` WHERE `Id` = '{second.Id}'",
                CreateAsync, () => host.Members(service => service.RevokeAsync(host.Admin, id, second.Id, second.ETag)));
            Assert.Equal("ok", outcomes[1]);
            Assert.True(outcomes[0] is "ok" or "business_not_found", outcomes[0]);
            Assert.Equal(outcomes[0] == "ok" ? 1 : 0, (await host.Business(service => service.ListOutletsAsync(id)))!.Count);
            await FoodHost.RefusedAsync("business_not_found", 404, CreateAsync);
        }
    }

    [Fact]
    public async Task ANewApplicationAndTheArchivingOfTheRejectedOne_AtTheSameTime_BothKeepTheirRules()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, owner) = await host.ApplyAsync();
        var id = business.Business.Id;
        var rejected = await host.Business(service => service.RejectAsync(host.Admin, id, RejectionReason.NotEligible, null, business.ETag));
        var outcomes = await host.RaceAsync($"SELECT `OrganizationId` FROM `food_businesses` WHERE `OrganizationId` = '{id}'",
            () => host.Partner(service => service.ApplyAsync(FoodHost.ActorOf(owner.UserId), Application with { PreviousBusinessId = id })),
            () => host.Business(service => service.ArchiveAsync(host.Admin, id, ArchiveReason.Rejected, null, rejected.ETag)));
        Assert.Equal("ok", outcomes[1]);
        Assert.True(outcomes[0] is "ok" or "business_not_found", outcomes[0]);
        Assert.Equal(outcomes[0] == "ok" ? 1 : 0, (await host.Partner(service => service.ListBusinessesAsync(owner.UserId))).Count);
    }

    [Fact]
    public async Task AnApplicationForAnotherBusinessAndTheRevocationOfTheOwner_AtTheSameTime_HaveOneOrder()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        for (var round = 0; round < 5; round++)
        {
            var id = (await host.ApplyAsync()).Business.Business.Id;
            var second = await host.AddMemberAsync(id, FoodMemberRole.Owner);
            var outcomes = await host.RaceAsync($"SELECT `Id` FROM `partner_memberships` WHERE `Id` = '{second.Id}'",
                () => host.Partner(service => service.ApplyAsync(FoodHost.ActorOf(second.UserId), Application)),
                () => host.Members(service => service.RevokeAsync(host.Admin, id, second.Id, second.ETag)));
            Assert.Equal("ok", outcomes[1]);
            Assert.True(outcomes[0] is "ok" or "permission_denied", outcomes[0]);
            Assert.Equal(outcomes[0] == "ok" ? 1 : 0, (await host.Partner(service => service.ListBusinessesAsync(second.UserId))).Count);
        }
    }
}

/// <summary>The sign-in of a member through the complete admin host on MySQL and Redis.</summary>
public sealed class FoodSignInMySqlTests(AdminMySqlFactory factory) : IClassFixture<AdminMySqlFactory>
{
    [Fact]
    public async Task ACustomerAccount_SignsInOnlyWhileItIsAMember()
    {
        const string phone = "+919611111111";
        const string device = "food-mysql";
        var client = factory.CreateClient();
        var (user, admin) = (Guid.NewGuid(), Guid.NewGuid());
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        foreach (var (id, number) in new[] { (user, phone), (admin, "+919611111112") })
            db.IdentityUsers.Add(new IdentityUserRecord { Id = id, PhoneNormalized = number, PhoneLookupHash = number, IsActive = true, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();

        async Task<HttpResponseMessage> SignInAsync()
        {
            var request = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = device });
            Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
            var challenge = (await request.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("challengeId").GetGuid();
            return await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = challenge, phoneNumber = phone, otp = factory.Otp.TryGetOtp(phone, out var code) ? code : "000000", deviceId = device });
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync()).StatusCode);
        Assert.False(factory.Otp.TryGetOtp(phone, out _));
        await db.IdentityOtpChallenges.ExecuteUpdateAsync(row => row.SetProperty(challenge => challenge.ResendAvailableAt, DateTimeOffset.UtcNow.AddMinutes(-1)));

        var businesses = scope.ServiceProvider.GetRequiredService<IFoodBusinessService>();
        var members = scope.ServiceProvider.GetRequiredService<IFoodMemberService>();
        var actor = new AuditActor(admin, Guid.NewGuid(), "food-test");
        var business = (await businesses.CreateAsync(actor, new FoodApplication("A", "A", FoodHost.Contact, admin))).Business.Id;
        var member = await members.AddAsync(actor, business, user, FoodMemberRole.Manager, []);

        var signedIn = await SignInAsync();
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        var session = await signedIn.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new("Bearer", session.GetProperty("accessToken").GetString());
        var own = await client.GetFromJsonAsync<JsonElement>("/api/v1/partner/food/businesses");
        Assert.Equal(business, Assert.Single(own.EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/admin/food/businesses")).StatusCode);

        await members.RevokeAsync(actor, business, member.Id, member.ETag);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/partner/food/businesses/{business}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = session.GetProperty("refreshToken").GetString(), deviceId = device })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/partner/food/businesses")).StatusCode);
    }
}
