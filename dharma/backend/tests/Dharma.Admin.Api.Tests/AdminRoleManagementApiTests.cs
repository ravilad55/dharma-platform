using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Auditing;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Role-management API on the database-free admin host: authorization, validation, the
/// last-administrator and self-change rules, If-Match concurrency, immediate enforcement and the
/// audit records each operation leaves.
/// </summary>
public sealed class AdminRoleManagementApiTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient client = factory.CreateClient();
    private InMemoryAdminAuditTrail Audit => factory.Services.GetRequiredService<InMemoryAdminAuditTrail>();

    [Fact]
    public async Task Admin_ListsUsersWithRoles_MaskedPhones_AndFilters()
    {
        var admin = await SignInAsync("+919410000001", RoleCodes.Admin);
        await factory.SeedUserAsync("+919410000002", RoleCodes.PoojaShop);

        using var all = await SendAsync(HttpMethod.Get, "/api/v1/admin/users?pageSize=100", admin.Token);
        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        var body = await all.Content.ReadAsStringAsync();
        Assert.DoesNotContain("+919410000002", body, StringComparison.Ordinal);
        Assert.Contains("+91******0002", body, StringComparison.Ordinal);

        var shops = await ReadPageAsync(await SendAsync(HttpMethod.Get, "/api/v1/admin/users?role=POOJA_SHOP&pageSize=100", admin.Token));
        Assert.All(shops.Items, user => Assert.Contains(RoleCodes.PoojaShop, user.Roles));

        var exact = await ReadPageAsync(await SendAsync(HttpMethod.Get, "/api/v1/admin/users?search=%2B919410000002", admin.Token));
        Assert.Single(exact.Items);

        using var roles = await SendAsync(HttpMethod.Get, "/api/v1/admin/roles", admin.Token);
        var codes = (await roles.Content.ReadFromJsonAsync<ManagedRoleDto[]>(JsonOptions))!.Select(role => role.Code);
        Assert.Equal([RoleCodes.Admin, RoleCodes.BookingContact, RoleCodes.ContentApprover, RoleCodes.PoojaShop], codes.Order(StringComparer.Ordinal));

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Get, "/api/v1/admin/users?pageSize=500", admin.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Get, "/api/v1/admin/users?role=ROOT", admin.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Get, "/api/v1/admin/users?sort=phone", admin.Token)).StatusCode);
    }

    [Fact]
    public async Task AssignAndRemove_TakeEffectOnTheNextRequest_AndAreAudited()
    {
        var admin = await SignInAsync("+919410000011", RoleCodes.Admin);
        var target = await SignInAsync("+919410000012", RoleCodes.Customer);
        var shopId = Guid.NewGuid();
        factory.Shops.Add(shopId, target.User.Id, "Target shop");

        // Without POOJA_SHOP the user's still-valid token gets nothing on the admin host.
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, $"/api/v1/partner/shops/{shopId}", target.Token)).StatusCode);

        var version = await VersionOfAsync(target.User.Id, admin.Token);
        using var assigned = await SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{target.User.Id}/roles/POOJA_SHOP", admin.Token, version, correlationId: "corr-assign-1");
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        var afterAssign = (await assigned.Content.ReadFromJsonAsync<AdminUserDto>(JsonOptions))!;
        Assert.Equal([RoleCodes.Customer, RoleCodes.PoojaShop], afterAssign.Roles);
        Assert.Equal($"\"{afterAssign.Version}\"", assigned.Headers.ETag!.Tag);
        Assert.NotEqual(version, afterAssign.Version);

        // Same token, next request: the new role applies at once.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/v1/partner/shops/{shopId}", target.Token)).StatusCode);

        var record = Assert.Single(Audit.Entries, entry => entry.Actor.CorrelationId == "corr-assign-1");
        Assert.Equal(RoleManagementService.AssignAction, record.Action);
        Assert.Equal(AdminAuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(admin.User.Id, record.Actor.UserId);
        Assert.Equal(admin.Session.Id, record.Actor.SessionId);
        Assert.Equal("user", record.TargetType);
        Assert.Equal(target.User.Id.ToString(), record.TargetId);
        Assert.Equal("CUSTOMER", record.Before!["roles"]);
        Assert.Equal("CUSTOMER,POOJA_SHOP", record.After!["roles"]);
        Assert.Equal(TimeSpan.Zero, record.OccurredAtUtc.Offset);

        // Approved Phase 0 decision 4: an owner keeps POOJA_SHOP until the shop is transferred.
        using var refused = await SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{target.User.Id}/roles/POOJA_SHOP", admin.Token, afterAssign.Version, correlationId: "corr-remove-0");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("owns_shops", await CodeAsync(refused));
        var denied = Assert.Single(Audit.Entries, entry => entry.Actor.CorrelationId == "corr-remove-0");
        Assert.Equal((AdminAuditOutcome.Denied, "owns_shops"), (denied.Outcome, denied.Reason));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/v1/partner/shops/{shopId}", target.Token)).StatusCode);

        factory.Shops.Add(shopId, admin.User.Id, "Target shop"); // ownership transferred
        using var removed = await SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{target.User.Id}/roles/POOJA_SHOP", admin.Token, afterAssign.Version, correlationId: "corr-remove-1");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, $"/api/v1/partner/shops/{shopId}", target.Token)).StatusCode);
        Assert.Equal(RoleManagementService.RemoveAction, Assert.Single(Audit.Entries, entry => entry.Actor.CorrelationId == "corr-remove-1").Action);
    }

    [Fact]
    public async Task GrantedAdmin_CanManageRolesImmediately_AndLosesItImmediately()
    {
        var admin = await SignInAsync("+919410000021", RoleCodes.Admin);
        var colleague = await SignInAsync("+919410000022", RoleCodes.Customer);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/v1/admin/users", colleague.Token)).StatusCode);

        var granted = await ChangeAsync(HttpMethod.Put, colleague.User.Id, RoleCodes.Admin, admin.Token);
        Assert.Equal(HttpStatusCode.OK, granted.Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/v1/admin/users", colleague.Token)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(HttpMethod.Delete, colleague.User.Id, RoleCodes.Admin, admin.Token)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/v1/admin/users", colleague.Token)).StatusCode);
    }

    [Fact]
    public async Task ShopOwnersCustomersAndAnonymousCallers_CannotUseRoleManagement()
    {
        var owner = await SignInAsync("+919410000031", RoleCodes.PoojaShop);
        var customer = await SignInAsync("+919410000032", RoleCodes.Customer);
        // A token that claims ADMIN for a user who only has POOJA_SHOP in the database grants nothing.
        var forged = AdminApiFactory.MintAccessToken(owner.User, owner.Session, AuthPolicyOptions.AdminAudience, RoleCodes.Admin);

        foreach (var token in new[] { owner.Token, customer.Token, forged })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/v1/admin/users", token)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{owner.User.Id}/roles/ADMIN", token, "r1-any")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{owner.User.Id}/roles/POOJA_SHOP", token, "r1-any")).StatusCode);
        }
        using var anonymous = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/users");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(anonymous)).StatusCode);

        Assert.DoesNotContain(await factory.Identity.GetUserRolesAsync(owner.User.Id, default), role => role.Code == RoleCodes.Admin);
    }

    [Fact]
    public async Task Admin_CannotGrantThemselvesRoles_AndTheAttemptIsAudited()
    {
        var admin = await SignInAsync("+919410000041", RoleCodes.Admin);
        var version = await VersionOfAsync(admin.User.Id, admin.Token);

        using var grantSelf = await SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{admin.User.Id}/roles/POOJA_SHOP", admin.Token, version, correlationId: "corr-self-1");
        Assert.Equal(HttpStatusCode.Forbidden, grantSelf.StatusCode);
        Assert.Equal("self_grant_forbidden", await CodeAsync(grantSelf));

        Assert.Equal([RoleCodes.Admin], (await factory.Identity.GetUserRolesAsync(admin.User.Id, default)).Select(role => role.Code));
        var denied = Assert.Single(Audit.Entries, entry => entry.Actor.CorrelationId == "corr-self-1");
        Assert.Equal(AdminAuditOutcome.Denied, denied.Outcome);
        Assert.Equal("self_grant_forbidden", denied.Reason);
        Assert.Equal(RoleManagementService.AssignAction, denied.Action);
    }

    [Fact]
    public async Task LastActiveAdmin_CannotStepDown_ButCanOnceAnotherActiveAdminExists()
    {
        // A dedicated host, so administrators seeded by other tests do not count.
        await using var isolated = new AdminApiFactory();
        var http = isolated.CreateClient();
        var trail = isolated.Services.GetRequiredService<InMemoryAdminAuditTrail>();
        var first = await SignInAsync(isolated, "+919410000051", RoleCodes.Admin);
        var second = await SignInAsync(isolated, "+919410000052", RoleCodes.Admin);

        // An inactive administrator does not count towards the remaining administrators.
        second.User.IsActive = false;
        await isolated.Identity.SaveUserAsync(second.User, default);

        using var refused = await SendAsync(http, HttpMethod.Delete, $"/api/v1/admin/users/{first.User.Id}/roles/ADMIN", first.Token,
            await VersionOfAsync(http, first.User.Id, first.Token), correlationId: "corr-last-1");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("last_admin", await CodeAsync(refused));
        Assert.Contains(await isolated.Identity.GetUserRolesAsync(first.User.Id, default), role => role.Code == RoleCodes.Admin);
        var denied = Assert.Single(trail.Entries, entry => entry.Actor.CorrelationId == "corr-last-1");
        Assert.Equal((AdminAuditOutcome.Denied, "last_admin"), (denied.Outcome, denied.Reason));

        // Granting ADMIN to a deactivated account is refused too.
        using var inactiveGrant = await SendAsync(http, HttpMethod.Put, $"/api/v1/admin/users/{second.User.Id}/roles/POOJA_SHOP", first.Token,
            await VersionOfAsync(http, second.User.Id, first.Token));
        Assert.Equal(HttpStatusCode.Conflict, inactiveGrant.StatusCode);
        Assert.Equal("user_inactive", await CodeAsync(inactiveGrant));

        // With a second active administrator, stepping down is allowed, and takes effect at once.
        second.User.IsActive = true;
        await isolated.Identity.SaveUserAsync(second.User, default);
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(http, HttpMethod.Delete, first.User.Id, RoleCodes.Admin, first.Token)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Get, "/api/v1/admin/users", first.Token)).StatusCode);

        // Now `second` is the last active administrator.
        using var lastAgain = await SendAsync(http, HttpMethod.Delete, $"/api/v1/admin/users/{second.User.Id}/roles/ADMIN", second.Token,
            await VersionOfAsync(http, second.User.Id, second.Token));
        Assert.Equal(HttpStatusCode.Conflict, lastAgain.StatusCode);
    }

    [Fact]
    public async Task DemotedOrDeactivatedAdmin_CannotChangeRoles_EvenWithAnEarlierValidRequest()
    {
        await using var isolated = new AdminApiFactory();
        var first = await SignInAsync(isolated, "+919410000061", RoleCodes.Admin);
        var second = await SignInAsync(isolated, "+919410000062", RoleCodes.Admin);
        var target = await SignInAsync(isolated, "+919410000063", RoleCodes.Customer);
        var service = isolated.Services.CreateScope().ServiceProvider.GetRequiredService<IRoleManagementService>();
        var version = RoleManagementService.VersionOf([RoleCodes.Customer]);

        // `second` passed the API policy a moment ago, but is demoted before its change runs: the
        // re-check inside the role lock refuses it.
        await service.RemoveRoleAsync(new AuditActor(first.User.Id, first.Session.Id, "corr-demote"), second.User.Id, RoleCodes.Admin,
            RoleManagementService.VersionOf([RoleCodes.Admin]));
        var exception = await Assert.ThrowsAsync<RoleManagementException>(() =>
            service.AssignRoleAsync(new AuditActor(second.User.Id, second.Session.Id, "corr-late"), target.User.Id, RoleCodes.PoojaShop, version));
        Assert.Equal(("actor_not_admin", 403), (exception.Code, exception.Status));
        Assert.DoesNotContain(await isolated.Identity.GetUserRolesAsync(target.User.Id, default), role => role.Code == RoleCodes.PoojaShop);
    }

    [Fact]
    public async Task Changes_RequireTheCurrentVersion_AndValidRoles()
    {
        var admin = await SignInAsync("+919410000071", RoleCodes.Admin);
        var target = await SignInAsync("+919410000072", RoleCodes.Customer);
        var version = await VersionOfAsync(target.User.Id, admin.Token);

        using var missing = await SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{target.User.Id}/roles/POOJA_SHOP", admin.Token);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{target.User.Id}/roles/POOJA_SHOP", admin.Token, version)).StatusCode);
        // The old version is now stale: a second screen that loaded before the change cannot overwrite it.
        using var stale = await SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{target.User.Id}/roles/POOJA_SHOP", admin.Token, version, correlationId: "corr-stale-1");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("version_mismatch", await CodeAsync(stale));
        Assert.Equal(AdminAuditOutcome.Denied, Assert.Single(Audit.Entries, entry => entry.Actor.CorrelationId == "corr-stale-1").Outcome);
        Assert.Contains(await factory.Identity.GetUserRolesAsync(target.User.Id, default), role => role.Code == RoleCodes.PoojaShop);

        var current = await VersionOfAsync(target.User.Id, admin.Token);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{target.User.Id}/roles/CUSTOMER", admin.Token, current)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{target.User.Id}/roles/SUPERUSER", admin.Token, current)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{Guid.NewGuid()}/roles/POOJA_SHOP", admin.Token, current)).StatusCode);

        // Repeating a change that is already in place is a no-op: 200, same version, no new audit record.
        var before = Audit.Entries.Count;
        using var repeat = await SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{target.User.Id}/roles/POOJA_SHOP", admin.Token, current);
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        Assert.Equal(current, (await repeat.Content.ReadFromJsonAsync<AdminUserDto>(JsonOptions))!.Version);
        Assert.Equal(before, Audit.Entries.Count);
    }

    [Fact]
    public async Task AuditRecords_NeverContainPhonesOrTokens()
    {
        var admin = await SignInAsync("+919410000081", RoleCodes.Admin);
        var target = await SignInAsync("+919410000082", RoleCodes.Customer);
        await ChangeAsync(HttpMethod.Put, target.User.Id, RoleCodes.PoojaShop, admin.Token);

        var serialized = JsonSerializer.Serialize(Audit.Entries);
        foreach (var secret in new[] { admin.Token, target.Token, "+919410000081", "+919410000082", AdminApiFactory.SigningKey })
            Assert.DoesNotContain(secret, serialized, StringComparison.Ordinal);
    }

    private sealed record Signed(User User, Session Session, string Token);
    private sealed record UserPage(AdminUserDto[] Items, int TotalCount);

    private Task<Signed> SignInAsync(string phone, string role) => SignInAsync(factory, phone, role);

    private static async Task<Signed> SignInAsync(AdminApiFactory host, string phone, string role)
    {
        var user = await host.SeedUserAsync(phone, role);
        var session = await host.SeedSessionAsync(user);
        return new Signed(user, session, AdminApiFactory.MintAccessToken(user, session, AuthPolicyOptions.AdminAudience, role));
    }

    private Task<string> VersionOfAsync(Guid userId, string token) => VersionOfAsync(client, userId, token);

    private static async Task<string> VersionOfAsync(HttpClient http, Guid userId, string token)
    {
        using var response = await SendAsync(http, HttpMethod.Get, $"/api/v1/admin/users/{userId}", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var user = (await response.Content.ReadFromJsonAsync<AdminUserDto>(JsonOptions))!;
        Assert.Equal($"\"{user.Version}\"", response.Headers.ETag!.Tag);
        return user.Version;
    }

    private Task<(HttpStatusCode Status, AdminUserDto? User)> ChangeAsync(HttpMethod method, Guid userId, string role, string token) =>
        ChangeAsync(client, method, userId, role, token);

    private static async Task<(HttpStatusCode Status, AdminUserDto? User)> ChangeAsync(HttpClient http, HttpMethod method, Guid userId, string role, string token)
    {
        var version = await VersionOfAsync(http, userId, token);
        using var response = await SendAsync(http, method, $"/api/v1/admin/users/{userId}/roles/{role}", token, version);
        return (response.StatusCode, response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<AdminUserDto>(JsonOptions) : null);
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string token, string? ifMatch = null, string? correlationId = null) =>
        SendAsync(client, method, url, token, ifMatch, correlationId);

    private static Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string url, string token, string? ifMatch = null, string? correlationId = null)
    {
        var message = new HttpRequestMessage(method, url);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (ifMatch is not null) message.Headers.TryAddWithoutValidation("If-Match", $"\"{ifMatch}\"");
        if (correlationId is not null) message.Headers.Add("X-Correlation-ID", correlationId);
        return http.SendAsync(message);
    }

    private static async Task<UserPage> ReadPageAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<UserPage>(JsonOptions))!;
        }
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();
}
