using System.Net;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Auditing;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>Somebody with an account and a session of the admin API.</summary>
internal sealed record FoodUser(User Account, Session Session, string Token)
{
    public Guid Id => Account.Id;
}

/// <summary>
/// The food endpoints over HTTP on the database-free admin host. Partners get an issued token, because the sign-in of the admin API does not admit
/// them yet; every request still passes the real authentication, policies, services and rules.
/// </summary>
internal sealed class FoodApiKit(AdminApiFactory factory)
{
    public const string AdminRoot = "/api/v1/admin/food";
    public const string PartnerRoot = "/api/v1/partner/food";
    private static int phones;
    private readonly HttpClient client = factory.CreateClient();

    public FoodUser Admin { get; private set; } = null!;

    public static async Task<FoodApiKit> CreateAsync(AdminApiFactory factory)
    {
        var kit = new FoodApiKit(factory);
        kit.Admin = await kit.UserAsync(RoleCodes.Admin);
        return kit;
    }

    /// <param name="roles">What the account really holds. The token always claims to be an administrator: the server must not believe it.</param>
    public async Task<FoodUser> UserAsync(params string[] roles)
    {
        var account = await factory.SeedUserAsync($"+9197{Interlocked.Increment(ref phones):00000000}", roles);
        var session = await factory.SeedSessionAsync(account);
        return new FoodUser(account, session, AdminApiFactory.MintAccessToken(account, session, AuthPolicyOptions.AdminAudience, RoleCodes.Admin, RoleCodes.PoojaShop));
    }

    public Task<ApiReply> SendAsync(HttpMethod method, string url, FoodUser? user, object? body = null, string? ifMatch = null, string? correlationId = null) =>
        ShopApiDriver.SendAsync(client, method, url, user?.Token, body, ifMatch, correlationId);

    public async Task<JsonElement> OkAsync(HttpMethod method, string url, FoodUser user, object? body = null, string? ifMatch = null)
    {
        var reply = await SendAsync(method, url, user, body, ifMatch);
        Assert.True(reply.Status is HttpStatusCode.OK or HttpStatusCode.Created, $"{method} {url}: {reply}");
        return reply.Body;
    }

    public Task<JsonElement> GetAsync(string url, FoodUser user) => OkAsync(HttpMethod.Get, url, user);

    public async Task<ApiReply> RefusedAsync(HttpStatusCode status, string code, HttpMethod method, string url, FoodUser user, object? body = null, string? ifMatch = null)
    {
        var reply = await SendAsync(method, url, user, body, ifMatch);
        ShopApiDriver.AssertProblem(reply, status, code);
        return reply;
    }

    public static object Application(Guid? previousBusinessId = null) =>
        new { legalName = "Annapurna Foods LLP", displayName = "Annapurna", contactPhone = "+912012345678", contactEmail = "kitchen@example.com", gstin = "27ABCDE1234F1Z5", previousBusinessId };

    public static object Outlet(string kind = "restaurant", string name = "Annapurna Kothrud") => new
    {
        kind, name, description = "Pure vegetarian", contactPhone = "+912012345679", addressLine1 = "1 Temple Road", city = "Pune", state = "MH", postalCode = "411038", country = "IN",
        timeZoneId = "Asia/Kolkata"
    };

    public static object AllWeek { get; } = new
    {
        periods = new[] { "monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday" }.Select(day => new { day, opensAt = "00:00", closesAt = "00:00" }).ToArray()
    };

    /// <summary>The first application of a new owner, as an administrator enters it.</summary>
    public async Task<(string Id, FoodUser Owner)> ApplyAsync()
    {
        var owner = await UserAsync();
        return (Id(await OkAsync(HttpMethod.Post, $"{AdminRoot}/businesses", Admin, new
        {
            legalName = "Annapurna Foods LLP", displayName = "Annapurna", contactPhone = "+912012345678", contactEmail = "kitchen@example.com", gstin = "27ABCDE1234F1Z5", ownerUserId = owner.Id
        })), owner);
    }

    public async Task<(string Id, FoodUser Owner)> ApprovedAsync()
    {
        var (business, owner) = await ApplyAsync();
        await DecideAsync(business, "approve");
        return (business, owner);
    }

    public async Task<JsonElement> DecideAsync(string business, string action, object? body = null) =>
        await OkAsync(HttpMethod.Post, $"{AdminRoot}/businesses/{business}/{action}", Admin, body, Version(await GetAsync($"{AdminRoot}/businesses/{business}", Admin)));

    public async Task<string> AddOutletAsync(string business, FoodUser owner, string kind = "restaurant", string name = "Annapurna Kothrud") =>
        Id(await OkAsync(HttpMethod.Post, $"{PartnerRoot}/businesses/{business}/outlets", owner, Outlet(kind, name)));

    /// <summary>A change of an outlet by an administrator, with its present version.</summary>
    public async Task<JsonElement> OutletAsync(string outlet, HttpMethod method, string action, object? body = null) =>
        await OkAsync(method, $"{AdminRoot}/outlets/{outlet}/{action}", Admin, body, await OutletVersionAsync(outlet));

    public async Task<JsonElement> OutletPutAsync(string outlet, object profile) => await OkAsync(HttpMethod.Put, $"{AdminRoot}/outlets/{outlet}", Admin, profile, await OutletVersionAsync(outlet));

    public async Task<string> OutletVersionAsync(string outlet) => Version(await GetAsync($"{AdminRoot}/outlets/{outlet}", Admin));
    public async Task<string> PauseVersionAsync(string outlet) => Version((await GetAsync($"{AdminRoot}/outlets/{outlet}", Admin)).GetProperty("outlet").GetProperty("pause"));

    /// <summary>Everything that an activation needs, and the activation.</summary>
    public async Task OpenAsync(string outlet)
    {
        await OutletAsync(outlet, HttpMethod.Put, "services", new { dineIn = false, takeaway = true, delivery = true });
        await OutletAsync(outlet, HttpMethod.Put, "hours", AllWeek);
        await OutletAsync(outlet, HttpMethod.Post, "licence/submit", new { number = "10012345678901", expiresOn = "2090-12-31" });
        await OutletAsync(outlet, HttpMethod.Post, "licence/accept");
        await OutletAsync(outlet, HttpMethod.Post, "activate");
    }

    public async Task<(FoodUser User, string Membership)> MemberAsync(string business, string role, params string[] outlets)
    {
        var user = await UserAsync();
        return (user, Id(await OkAsync(HttpMethod.Post, $"{AdminRoot}/businesses/{business}/members", Admin, new { userId = user.Id, role, outletIds = outlets })));
    }

    public async Task<JsonElement> FindMemberAsync(string business, string membership) =>
        (await GetAsync($"{AdminRoot}/businesses/{business}/members", Admin)).EnumerateArray().Single(member => Id(member) == membership);

    public async Task<ApiReply> ChangeMemberAsync(string business, string membership, HttpMethod method, string action, object? body = null) =>
        await SendAsync(method, $"{AdminRoot}/businesses/{business}/members/{membership}/{action}", Admin, body, Version(await FindMemberAsync(business, membership)));

    public async Task<string> OwnerMembershipAsync(string business, FoodUser owner) =>
        Id((await GetAsync($"{AdminRoot}/businesses/{business}/members", Admin)).EnumerateArray().Single(member => member.GetProperty("userId").GetGuid() == owner.Id));

    public AdminAuditEntry[] Audit(string target) => [.. factory.Services.GetRequiredService<InMemoryAdminAuditTrail>().Entries.Where(entry => entry.TargetId == target)];

    public static string Id(JsonElement body) => body.GetProperty("id").GetString()!;
    public static string Version(JsonElement body) => $"\"{body.GetProperty("version").GetString()}\"";
}
