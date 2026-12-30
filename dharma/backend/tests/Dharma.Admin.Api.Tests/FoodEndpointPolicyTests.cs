using System.Net;
using Dharma.Admin.Api.Authorization;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using static Dharma.Admin.Api.Tests.FoodApiKit;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Who may call which food endpoint, for every single one. The endpoints are read from the running host, so a new one fails here until it is added to
/// the list together with a valid body, and is then swept with every kind of caller.
/// </summary>
public sealed class FoodEndpointPolicyTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    private const string Business = "businesses/{businessId:guid}";
    private const string Member = Business + "/members/{membershipId:guid}";
    private const string Outlet = "outlets/{outletId:guid}";
    private const string Menu = Outlet + "/menu";
    private const string MenuCategory = Menu + "/categories/{categoryId:guid}";
    private const string MenuItem = Menu + "/items/{itemId:guid}";
    private const string Order = Outlet + "/orders/{orderId:guid}";
    private static readonly object Decision = new { reason = "other", note = "Test" };
    private static readonly object Services = new { dineIn = false, takeaway = true, delivery = true };
    private static readonly object Closure = new { startsAt = "2090-01-01T00:00:00Z", endsAt = "2090-01-02T00:00:00Z" };
    private static readonly object Profile = new { contactPhone = "+912012345678" };

    /// <summary>Method, route after the root, a valid body, and the kind of version it needs (null for none).</summary>
    private static readonly (string Method, string Route, object? Body, char? Version)[] AdminEndpoints =
    [
        ("GET", "businesses", null, null), ("GET", "businesses/without-owner", null, null), ("GET", Business, null, null),
        ("POST", "businesses", new { legalName = "A", displayName = "A", contactPhone = "+912012345678", ownerUserId = Guid.NewGuid() }, null),
        ("PUT", Business + "/profile", Profile, 'b'), ("PUT", Business + "/names", new { legalName = "Taken", displayName = "Over" }, 'g'),
        ("POST", Business + "/approve", null, 'b'), ("POST", Business + "/reject", Decision, 'b'), ("POST", Business + "/suspend", null, 'b'),
        ("POST", Business + "/reinstate", null, 'b'), ("POST", Business + "/archive", Decision, 'b'),
        ("GET", Business + "/outlets", null, null), ("POST", Business + "/outlets", FoodApiKit.Outlet(), null),
        ("GET", Business + "/members", null, null), ("POST", Business + "/members", new { userId = Guid.NewGuid(), role = "owner" }, null),
        ("PUT", Member + "/role", new { role = "owner" }, 'm'), ("PUT", Member + "/outlets", new { outletIds = Array.Empty<Guid>() }, 'm'),
        ("POST", Member + "/transfer-ownership", new { toMembershipId = Guid.NewGuid(), previousOwner = "revoke" }, 'm'),
        ("POST", Member + "/revoke", null, 'm'), ("POST", Member + "/restore", null, 'm'),
        ("GET", Outlet, null, null), ("PUT", Outlet, FoodApiKit.Outlet(), 'o'), ("PUT", Outlet + "/services", Services, 'o'), ("PUT", Outlet + "/hours", AllWeek, 'o'),
        ("POST", Outlet + "/closures", Closure, 'o'), ("POST", Outlet + "/closures/{closureId:guid}/cancel", null, 'o'), ("POST", Outlet + "/pause", null, 'p'), ("POST", Outlet + "/resume", null, 'p'),
        ("POST", Outlet + "/activate", null, 'o'), ("POST", Outlet + "/deactivate", null, 'o'), ("POST", Outlet + "/archive", Decision, 'o'),
        ("POST", Outlet + "/licence/submit", new { number = "10012345678901", expiresOn = "2090-12-31" }, 'o'), ("POST", Outlet + "/licence/accept", null, 'o'),
        ("POST", Outlet + "/licence/refuse", new { reason = "licence_expired" }, 'o'),
        ("GET", Menu, null, null), ("GET", MenuItem + "/image", null, null),
        ("GET", "orders", null, null), ("GET", "orders/{orderId:guid}", null, null)
    ];

    private static readonly (string Method, string Route, object? Body, char? Version)[] PartnerEndpoints =
    [
        ("GET", "businesses", null, null), ("POST", "businesses", Application(), null), ("GET", Business, null, null),
        ("GET", Business + "/outlets", null, null), ("POST", Business + "/outlets", FoodApiKit.Outlet(), null),
        ("GET", Outlet, null, null), ("PUT", Outlet + "/contact", Profile, 'o'), ("PUT", Outlet + "/services", Services, 'o'), ("PUT", Outlet + "/hours", AllWeek, 'o'),
        ("PUT", Outlet + "/delivery-area", new { postalCodes = new[] { "411038" } }, 'o'),
        ("PUT", Outlet + "/order-terms", new { minimumOrderMinor = 19900, deliveryFeeMinor = 3500, collectionInstructions = "Back door" }, 'o'),
        ("PUT", Outlet + "/cash-on-delivery", new { enabled = true, maximumMinor = 50000 }, 'o'),
        ("POST", Outlet + "/closures", Closure, 'o'), ("POST", Outlet + "/closures/{closureId:guid}/cancel", null, 'o'), ("POST", Outlet + "/pause", null, 'p'), ("POST", Outlet + "/resume", null, 'p'),
        ("GET", Menu, null, null), ("POST", Menu, null, null), ("POST", Menu + "/copy", Of(world => new { sourceOutletId = world.Source, vegetarianConfirmed = true }), null),
        ("POST", Menu + "/publish", null, 'n'), ("POST", Menu + "/unpublish", null, 'n'), ("PUT", Menu + "/category-order", Of(world => new { ids = new[] { world.EmptyCategory, world.Category } }), 'n'),
        ("POST", Menu + "/categories", FoodMenuApiKit.Category("Sweets"), null), ("PUT", MenuCategory, FoodMenuApiKit.Category("Drinks"), 'c'), ("DELETE", MenuCategory, null, 'c'),
        ("PUT", MenuCategory + "/item-order", new { ids = Array.Empty<Guid>() }, 'n'), ("POST", Menu + "/items", Of(world => FoodMenuApiKit.Dish(world.Category, "Samosa")), null),
        ("GET", MenuItem, null, null), ("PUT", MenuItem, Of(world => FoodMenuApiKit.Dish(world.Category)), 'i'), ("DELETE", MenuItem, null, 'i'),
        ("GET", MenuItem + "/image", null, null), ("PUT", MenuItem + "/image", Of(_ => FoodMenuApiKit.Upload()), 'i'), ("DELETE", MenuItem + "/image", null, 'i'),
        ("PUT", MenuItem + "/availability", Of(world => new { target = "item", id = world.Item, soldOut = true }), 's'),
        ("GET", Business + "/orders", null, null), ("GET", Outlet + "/kitchen", null, null), ("GET", Order, null, null),
        ("POST", Order + "/accept", null, 'r'), ("POST", Order + "/reject", new { reason = "too_busy" }, 'r'), ("POST", Order + "/start-preparing", null, 'r'), ("POST", Order + "/ready-for-pickup", null, 'r'),
        ("POST", Order + "/ready-for-dispatch", null, 'r'), ("POST", Order + "/dispatch", new { note = "Rider called" }, 'r'), ("POST", Order + "/complete", null, 'r'), ("POST", Order + "/cancel", new { reason = "cannot_fulfil" }, 'r')
    ];

    /// <summary>A body that names records of the business.</summary>
    private static Func<World, object> Of(Func<World, object> body) => body;

    [Fact]
    public void TheEndpoints_AreExactlyTheKnownOnes_EachWithItsOwnPolicyOnly()
    {
        _ = factory.CreateClient();
        var found = factory.Services.GetServices<EndpointDataSource>().SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.Contains("/food", StringComparison.Ordinal))
            .Select(endpoint => $"{endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single()} {endpoint.RoutePattern.RawText} " +
                $"{(endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null ? "" : "ANONYMOUS ")}{string.Join(',', endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(data => data.Policy + data.Roles))}");
        var expected = AdminEndpoints.Select(known => $"{known.Method} api/v1/admin/food/{known.Route} {AdminAuthorization.AdminOnly}")
            .Concat(PartnerEndpoints.Select(known => $"{known.Method} api/v1/partner/food/{known.Route} {AdminAuthorization.FoodPartner}"));
        Assert.Equal(expected.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
    }

    /// <summary>Real ids and current versions of a real business, so that nothing but the policy can be the reason for the refusal.</summary>
    [Fact]
    public async Task EveryAdministratorEndpoint_IsRefused_ToEverybodyWithoutTheRoleNow()
    {
        var kit = await CreateAsync(factory);
        var world = await WorldAsync(kit);
        var demoted = await kit.UserAsync(RoleCodes.PoojaShop); // the token still claims ADMIN
        var inactive = await kit.UserAsync(RoleCodes.Admin);
        inactive.Account.IsActive = false;
        await factory.Identity.SaveUserAsync(inactive.Account, default);
        var signedOut = await kit.UserAsync(RoleCodes.Admin);
        signedOut.Session.Revoke();
        await factory.Identity.SaveSessionAsync(signedOut.Session, default);
        var before = factory.Food.Stored;

        foreach (var endpoint in AdminEndpoints)
        {
            foreach (var (name, user, expected) in new (string, FoodUser?, HttpStatusCode)[]
            {
                ("customer", await kit.UserAsync(RoleCodes.Customer), HttpStatusCode.Forbidden), ("owner", world.Owner, HttpStatusCode.Forbidden), ("manager", world.Manager, HttpStatusCode.Forbidden),
                ("kitchen staff", world.Kitchen, HttpStatusCode.Forbidden), ("former administrator", demoted, HttpStatusCode.Forbidden), ("anonymous", null, HttpStatusCode.Unauthorized),
                ("inactive administrator", inactive, HttpStatusCode.Unauthorized), ("signed-out administrator", signedOut, HttpStatusCode.Unauthorized)
            })
            {
                var reply = await SendAsync(kit, AdminRoot, endpoint, world, user);
                Assert.True(reply.Status == expected, $"{endpoint.Method} {endpoint.Route} to {name}: {reply}");
            }
        }
        Assert.Same(before, factory.Food.Stored);
    }

    /// <summary>The same for an unknown record, a foreign one and one that is not assigned: nobody learns whether it exists.</summary>
    [Fact]
    public async Task EveryPartnerEndpoint_AnswersAsForAnUnknownRecord_ToEverybodyOutside()
    {
        var kit = await CreateAsync(factory);
        var world = await WorldAsync(kit);
        var other = await WorldAsync(kit);
        var (revoked, membership) = await kit.MemberAsync(world.Business, "owner");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(kit, PartnerRoot, ("GET", Outlet, null, null), world, revoked)).Status);
        Assert.Equal(HttpStatusCode.OK, (await kit.ChangeMemberAsync(world.Business, membership, HttpMethod.Post, "revoke")).Status);
        var unknown = world with { Business = Guid.NewGuid().ToString(), Outlet = Guid.NewGuid().ToString(), Spare = Guid.NewGuid().ToString() };
        var before = factory.Food.Stored;

        foreach (var endpoint in PartnerEndpoints.Where(endpoint => endpoint.Route != "businesses"))
        {
            var code = endpoint.Route.StartsWith("businesses", StringComparison.Ordinal) ? "business_not_found" : "outlet_not_found";
            var expected = await SendAsync(kit, PartnerRoot, endpoint, unknown, world.Owner);
            ShopApiDriver.AssertProblem(expected, HttpStatusCode.NotFound, code);
            foreach (var (name, user) in new[]
            {
                ("foreign owner", other.Owner), ("foreign manager", other.Manager), ("foreign kitchen staff", other.Kitchen), ("revoked owner", revoked), ("administrator", kit.Admin),
                ("customer", await kit.UserAsync(RoleCodes.Customer))
            })
            {
                var reply = await SendAsync(kit, PartnerRoot, endpoint, world, user);
                Assert.True((reply.Status, reply.Code, reply.Text("title"), reply.Text("detail"), reply.ETag) == (expected.Status, expected.Code, expected.Text("title"), expected.Text("detail"), null),
                    $"{endpoint.Method} {endpoint.Route} to {name}: {reply}");
            }
            // Members of this business who are not assigned to the outlet.
            if (endpoint.Route.StartsWith(Outlet, StringComparison.Ordinal))
                foreach (var role in new[] { "manager", "kitchen_staff" })
                    ShopApiDriver.AssertProblem(await SendAsync(kit, PartnerRoot, endpoint, world with { Outlet = world.Unassigned, Spare = world.Unassigned }, role == "manager" ? world.Manager : world.Kitchen), HttpStatusCode.NotFound, code);
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(kit, PartnerRoot, endpoint, world, null)).Status);
        }
        Assert.Same(before, factory.Food.Stored);
    }

    [Fact]
    public async Task ThePartnerEndpoints_NeedAnActiveAccountAndSession_ForThisApi()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var url = $"{PartnerRoot}/businesses/{business}";
        var customerApp = owner with { Token = AdminApiFactory.MintAccessToken(owner.Account, owner.Session, AuthPolicyOptions.CustomerAudience, RoleCodes.Customer) };
        foreach (var path in new[] { $"{PartnerRoot}/businesses", url }) Assert.Equal(HttpStatusCode.Unauthorized, (await kit.SendAsync(HttpMethod.Get, path, customerApp)).Status);
        await kit.GetAsync(url, owner);
        owner.Account.IsActive = false;
        await factory.Identity.SaveUserAsync(owner.Account, default);
        foreach (var path in new[] { $"{PartnerRoot}/businesses", url }) Assert.Equal(HttpStatusCode.Unauthorized, (await kit.SendAsync(HttpMethod.Get, path, owner)).Status);
    }

    /// <summary>Each role over the whole outlet: what it may do succeeds, everything else is 403 and changes nothing.</summary>
    [Theory]
    [InlineData("owner", true)]
    [InlineData("manager", true)]
    [InlineData("kitchen_staff", false)]
    public async Task ARole_AllowsExactlyItsPartOfTheMatrix(string role, bool maySettings)
    {
        var kit = await CreateAsync(factory);
        var world = await WorldAsync(kit);
        var user = role switch { "owner" => world.Owner, "manager" => world.Manager, _ => world.Kitchen };
        foreach (var endpoint in PartnerEndpoints.Where(endpoint => endpoint.Route.StartsWith(Outlet, StringComparison.Ordinal) && !endpoint.Route.StartsWith(Menu, StringComparison.Ordinal)
                     && !endpoint.Route.StartsWith(Order, StringComparison.Ordinal))) // the steps of an order: FoodPartnerOrderApiTests
        {
            var closure = Guid.NewGuid().ToString();
            if (endpoint.Route.Contains("closureId", StringComparison.Ordinal))
                closure = (await kit.OutletAsync(world.Outlet, HttpMethod.Post, "closures", Closure)).GetProperty("outlet").GetProperty("closures")[0].GetProperty("id").GetString()!;
            var version = await kit.OutletVersionAsync(world.Outlet);
            var reply = await SendAsync(kit, PartnerRoot, endpoint, world with { Closure = closure }, user);
            if (endpoint.Version == 'o' && !maySettings)
            {
                ShopApiDriver.AssertProblem(reply, HttpStatusCode.Forbidden, "permission_denied");
                Assert.Equal(version, await kit.OutletVersionAsync(world.Outlet));
            }
            else Assert.True(reply.Status == HttpStatusCode.OK, $"{endpoint.Method} {endpoint.Route} as {role}: {reply}");
        }
        var created = await kit.SendAsync(HttpMethod.Post, $"{PartnerRoot}/businesses/{world.Business}/outlets", user, FoodApiKit.Outlet());
        Assert.Equal(role == "owner" ? HttpStatusCode.Created : HttpStatusCode.Forbidden, created.Status);
    }

    /// <summary>The same for the menu, each endpoint on a business of its own because many of them can succeed only once.</summary>
    [Theory]
    [InlineData("owner", true)]
    [InlineData("manager", true)]
    [InlineData("kitchen_staff", false)]
    public async Task ARole_AllowsExactlyItsPartOfTheMenu(string role, bool mayManage)
    {
        var kit = await CreateAsync(factory);
        foreach (var endpoint in PartnerEndpoints.Where(endpoint => endpoint.Route.StartsWith(Menu, StringComparison.Ordinal)))
        {
            var world = await WorldAsync(kit);
            if (endpoint.Route.EndsWith("/unpublish", StringComparison.Ordinal)) await kit.PublishAsync(world.Outlet, world.Owner);
            var before = factory.Food.Stored;
            var reply = await SendAsync(kit, PartnerRoot, endpoint, world, role switch { "owner" => world.Owner, "manager" => world.Manager, _ => world.Kitchen });
            if (mayManage || endpoint.Method == "GET" || endpoint.Version == 's')
                Assert.True(reply.Status is HttpStatusCode.OK or HttpStatusCode.Created, $"{endpoint.Method} {endpoint.Route} as {role}: {reply}");
            else
            {
                ShopApiDriver.AssertProblem(reply, HttpStatusCode.Forbidden, "permission_denied");
                Assert.Same(before, factory.Food.Stored);
            }
        }
    }

    [Fact]
    public async Task ARole_IsValidOnlyInItsOwnBusiness()
    {
        var kit = await CreateAsync(factory);
        var (first, second) = (await WorldAsync(kit), await WorldAsync(kit));
        // The owner of the first business cooks in the second.
        await kit.OkAsync(HttpMethod.Post, $"{AdminRoot}/businesses/{second.Business}/members", kit.Admin, new { userId = first.Owner.Id, role = "kitchen_staff", outletIds = new[] { second.Outlet } });
        var roles = (await kit.GetAsync($"{PartnerRoot}/businesses", first.Owner)).EnumerateArray().ToDictionary(Id, business => business.GetProperty("role").GetString());
        Assert.Equal(new Dictionary<string, string?> { [first.Business] = "owner", [second.Business] = "kitchen_staff" }, roles);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(kit, PartnerRoot, ("PUT", Outlet + "/hours", AllWeek, 'o'), first, first.Owner)).Status);
        ShopApiDriver.AssertProblem(await SendAsync(kit, PartnerRoot, ("PUT", Outlet + "/hours", AllWeek, 'o'), second, first.Owner), HttpStatusCode.Forbidden, "permission_denied");
        ShopApiDriver.AssertProblem(await SendAsync(kit, PartnerRoot, ("GET", Outlet, null, null), second with { Outlet = second.Unassigned }, first.Owner), HttpStatusCode.NotFound, "outlet_not_found");
    }

    [Fact]
    public async Task EveryChange_NeedsTheVersionOfTheRightKind()
    {
        var kit = await CreateAsync(factory);
        var world = await WorldAsync(kit);
        var ownerMembership = await kit.OwnerMembershipAsync(world.Business, world.Owner);
        foreach (var (root, endpoint, user) in AdminEndpoints.Select(endpoint => (AdminRoot, endpoint, kit.Admin)).Concat(PartnerEndpoints.Select(endpoint => (PartnerRoot, endpoint, world.Owner))))
        {
            if (endpoint.Version is not { } kind) continue;
            var url = Url(root, endpoint.Route, world);
            // The receiver of the ownership has to exist: an unknown one is 404 before any version is compared.
            object? NewBody() => endpoint.Route.EndsWith("transfer-ownership", StringComparison.Ordinal) ? new { toMembershipId = ownerMembership, previousOwner = "revoke" } : BodyOf(endpoint.Body, world);
            foreach (var (ifMatch, status, code) in new[]
            {
                (null, 428, "precondition_required"), (kind == 'o' ? "\"p1-1\"" : "\"o1-1\"", 400, "if_match_invalid"), ("*", 400, "if_match_invalid"), ($"\"{kind}1-999\"", 412, "version_mismatch")
            })
                await kit.RefusedAsync((HttpStatusCode)status, code, new HttpMethod(endpoint.Method), url, user, NewBody(), ifMatch);
        }
    }

    [Fact]
    public void TheDescriptionOfTheApi_ContainsEveryFoodEndpoint()
    {
        var document = factory.Services.GetRequiredService<Swashbuckle.AspNetCore.Swagger.ISwaggerProvider>().GetSwagger("v1");
        var described = document.Paths.Where(path => path.Key.Contains("/food/", StringComparison.Ordinal)).Sum(path => path.Value.Operations.Count);
        Assert.Equal(AdminEndpoints.Length + PartnerEndpoints.Length, described);
        Assert.DoesNotContain(document.Components.Schemas.Keys, name => name.EndsWith("Record", StringComparison.Ordinal));
    }

    private sealed record World(string Business, string Outlet, string Unassigned, string Membership, FoodUser Owner, FoodUser Manager, FoodUser Kitchen, string Closure,
        string Spare, string Source, string Category, string EmptyCategory, string Item, string Order);

    /// <summary>
    /// An approved business. Manager and kitchen staff are assigned to the first outlet, which has a menu, and to the spare one, which has none, but not to
    /// the one called unassigned.
    /// </summary>
    private async Task<World> WorldAsync(FoodApiKit kit)
    {
        var (business, owner) = await kit.ApprovedAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        var unassigned = await kit.AddOutletAsync(business, owner, "cloud_kitchen", "Second outlet");
        var spare = await kit.AddOutletAsync(business, owner, name: "Third outlet");
        var (manager, membership) = await kit.MemberAsync(business, "manager", outlet, spare);
        var (kitchen, _) = await kit.MemberAsync(business, "kitchen_staff", outlet, spare);
        await kit.CreateMenuAsync(outlet, owner);
        var category = await kit.AddCategoryAsync(outlet, owner);
        var empty = await kit.AddCategoryAsync(outlet, owner, "Empty");
        var item = Id(await kit.AddItemAsync(outlet, owner, FoodMenuApiKit.Dish(category)));
        await kit.SetImageAsync(outlet, owner, item);
        return new World(business, outlet, unassigned, membership, owner, manager, kitchen, Guid.NewGuid().ToString(), spare, outlet, category, empty, item, factory.Food.PlantOrder(Guid.Parse(business), Guid.Parse(outlet)).Id.ToString());
    }

    private static string Url(string root, string route, World world) => $"{root}/{route}".Replace("{businessId:guid}", world.Business, StringComparison.Ordinal)
        .Replace("{membershipId:guid}", world.Membership, StringComparison.Ordinal)
        .Replace("{outletId:guid}", root == PartnerRoot && route is Menu + "/copy" ? world.Spare : world.Outlet, StringComparison.Ordinal)
        .Replace("{categoryId:guid}", world.EmptyCategory, StringComparison.Ordinal).Replace("{itemId:guid}", world.Item, StringComparison.Ordinal).Replace("{closureId:guid}", world.Closure, StringComparison.Ordinal)
        .Replace("{orderId:guid}", world.Order, StringComparison.Ordinal);

    private static object? BodyOf(object? body, World world) => body is Func<World, object> create ? create(world) : body;

    private static async Task<ApiReply> SendAsync(FoodApiKit kit, string root, (string Method, string Route, object? Body, char? Version) endpoint, World world, FoodUser? user)
    {
        var version = "\"x\"";
        if (endpoint.Version is { } kind)
        {
            try
            {
                version = kind switch
                {
                    'o' => await kit.OutletVersionAsync(world.Outlet),
                    'p' => await kit.PauseVersionAsync(world.Outlet),
                    'n' => await kit.MenuVersionAsync(world.Outlet),
                    'c' => Version((await kit.MenuAsync(world.Outlet)).GetProperty("categories").EnumerateArray().Single(category => Id(category) == world.EmptyCategory)),
                    'i' => Version(await kit.ItemAsync(world.Outlet, world.Item)),
                    's' => FoodMenuApiKit.Availability(await kit.ItemAsync(world.Outlet, world.Item)),
                    'r' => "\"r1-1\"",
                    'm' => Version(await kit.FindMemberAsync(world.Business, world.Membership)),
                    'g' => Version((await kit.GetAsync($"{AdminRoot}/businesses/{world.Business}", kit.Admin)).GetProperty("names")),
                    _ => Version(await kit.GetAsync($"{AdminRoot}/businesses/{world.Business}", kit.Admin))
                };
            }
            catch (Xunit.Sdk.TrueException) { version = $"\"{kind}1-1\""; } // an unknown record has no version
        }
        var url = Url(root, endpoint.Route, world);
        if (root == PartnerRoot && endpoint is { Method: "POST", Route: Menu }) url = url.Replace(world.Outlet, world.Spare, StringComparison.Ordinal);
        return await kit.SendAsync(new HttpMethod(endpoint.Method), url, user, BodyOf(endpoint.Body, world), version);
    }
}
