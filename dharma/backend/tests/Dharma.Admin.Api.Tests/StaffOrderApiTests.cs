using System.Net;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Order.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Dharma.Admin.Api.Tests.InMemoryOrders;
using static Dharma.Admin.Api.Tests.ShopApiDriver;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The staff order list, its summary and the order details (doc 28 §10.4) over HTTP on the database-free admin host: real authentication, policies,
/// controllers, services and read store. Covers who reaches which shop, filters, paging, exact answers, and where customer data may appear.
/// </summary>
public sealed class StaffOrderApiTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    private const string AdminOrders = "/api/v1/admin/orders";
    private static readonly DateTimeOffset Day = new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
    private static readonly string[] ListFields = ["confirmBeforeUtc", "createdAtUtc", "currency", "id", "itemCount", "orderNumber", "shopId", "shopName", "status", "total"];
    private static readonly string[] DetailFields =
    [
        "confirmBeforeUtc", "createdAtUtc", "currency", "delivery", "deliveryCharge", "discountAmount", "history", "id", "items", "orderNumber", "shopId", "shopName", "status",
        "subtotal", "taxAmount", "total", "updatedAtUtc", "version"
    ];
    private static readonly string[] DeliveryFields = ["addressLine1", "addressLine2", "city", "contactName", "contactPhone", "country", "postalCode", "state"];
    private static int phones;
    private readonly HttpClient client = factory.CreateClient();

    /// <summary>Two owners with one shop each and a Dharma shop. Numbers hold a tag, so that administrators can select the orders of one test.</summary>
    private sealed record World(string Tag, string Admin, Guid Owner, string OwnerToken, string OtherToken, Guid Shop, Guid OtherShop, Guid DharmaShop, Guid[] Own, Guid Other, Guid Dharma)
    {
        public string ShopUrl => PartnerOrders(Shop);
        public Guid[] OwnNewestFirst => Own.AsEnumerable().Reverse().ToArray();
    }

    private static string PartnerOrders(Guid shop) => $"{PartnerShops}/{shop}/orders";

    [Fact]
    public async Task Administrators_SeeEveryShop_NewestFirst_AndOwnersOnlyTheirOwn()
    {
        var world = await WorldAsync();
        var all = await GetAsync($"{AdminOrders}?search={world.Tag}", world.Admin);
        Assert.Equal([world.Dharma, world.Other, .. world.OwnNewestFirst], Ids(all));
        Assert.Equal(7, Total(all));

        var own = await GetAsync(world.ShopUrl, world.OwnerToken);
        Assert.Equal(world.OwnNewestFirst, Ids(own));
        Assert.All(Items(own), item => Assert.Equal((world.Shop, $"Shop {world.Tag}"), (item.GetProperty("shopId").GetGuid(), item.GetProperty("shopName").GetString())));
        Assert.Equal([world.Other], Ids(await GetAsync(PartnerOrders(world.OtherShop), world.OtherToken)));
        Assert.Equal([world.Dharma], Ids(await GetAsync($"{AdminOrders}?shopId={world.DharmaShop}", world.Admin)));
        Assert.Equal(0, Total(await GetAsync($"{AdminOrders}?shopId={Guid.NewGuid()}", world.Admin)));
    }

    [Fact]
    public async Task AListRow_HasExactlyTheAgreedFields()
    {
        var world = await WorldAsync();
        foreach (var (url, token) in new[] { ($"{AdminOrders}?search={world.Tag}-A1", world.Admin), ($"{world.ShopUrl}?search={world.Tag}-A1", world.OwnerToken) })
        {
            var row = Assert.Single(Items(await GetAsync(url, token)));
            Assert.Equal(ListFields, Names(row));
            Assert.Equal((world.Own[0], $"{world.Tag}-A1", (int)OrderStatus.Pending, 300m, "INR", 3), (row.GetProperty("id").GetGuid(), row.GetProperty("orderNumber").GetString(),
                row.GetProperty("status").GetInt32(), row.GetProperty("total").GetDecimal(), row.GetProperty("currency").GetString(), row.GetProperty("itemCount").GetInt32()));
            Assert.Equal((Day, Day.AddHours(24)), (row.GetProperty("createdAtUtc").GetDateTimeOffset(), row.GetProperty("confirmBeforeUtc").GetDateTimeOffset()));
        }
    }

    [Fact]
    public async Task Filters_SelectByNumberStatusAndTime_AloneAndTogether()
    {
        var world = await WorldAsync();
        foreach (var (query, expected) in new (string, int[])[]
        {
            ("status=1", [2, 1]), ("status=2,7", [5, 3]), ("status=2&status=7", [5, 3]), ("status=6", []),
            ($"search={world.Tag}-A3", [3]), ("search=-A", [5, 4, 3, 2, 1]), ("search=nothing", []),
            ("from=2026-12-12T00:00:00Z", [5, 4, 3]), ("to=2026-12-12T00:00:00Z", [2, 1]), // from is inclusive, to is not
            ("from=2026-12-11T00:00:00Z&to=2026-12-13T00:00:00Z", [3, 2]),
            ("from=2026-12-11T05:30:00%2B05:30&to=2026-12-11T05:30:01%2B05:30", [2]),
            ("status=1,2&from=2026-12-11T00:00:00Z", [3, 2]), ($"status=2&search={world.Tag}-A3&to=2027-01-01T00:00:00Z", [3])
        })
        {
            var wanted = expected.Select(number => world.Own[number - 1]).ToArray();
            foreach (var (url, token) in new[] { ($"{AdminOrders}?shopId={world.Shop}&{query}", world.Admin), ($"{world.ShopUrl}?{query}", world.OwnerToken) })
            {
                var reply = await GetAsync(url, token);
                Assert.True(wanted.SequenceEqual(Ids(reply)), $"{url}: {reply}");
                Assert.Equal(wanted.Length, Total(reply));
            }
        }
    }

    [Fact]
    public async Task Pages_FollowEachOther_WithoutGapsOrRepetition_AlsoForOrdersOfTheSameMoment()
    {
        var world = await WorldAsync();
        var shop = Guid.NewGuid();
        await factory.Orders.AddShopAsync(shop, world.Owner, "Busy shop");
        var created = new List<Guid>();
        for (var i = 0; i < 7; i++) created.Add(await factory.Orders.AddOrderAsync(shop, $"SAME-{i}", OrderStatus.Pending, Day));
        foreach (var (url, token) in new[] { ($"{AdminOrders}?shopId={shop}&", world.Admin), ($"{PartnerOrders(shop)}?", world.OwnerToken) })
        {
            var seen = new List<Guid>();
            foreach (var (page, count) in new[] { (1, 3), (2, 3), (3, 1), (4, 0) })
            {
                var reply = await GetAsync($"{url}page={page}&pageSize=3", token);
                Assert.Equal((page, 3, 7, count), (reply.Body.GetProperty("page").GetInt32(), reply.Body.GetProperty("pageSize").GetInt32(), Total(reply), Ids(reply).Length));
                seen.AddRange(Ids(reply));
            }
            Assert.Equal(created.Order(), seen.Order());
            Assert.Equal(20, (await GetAsync(url, token)).Body.GetProperty("pageSize").GetInt32());
        }
    }

    [Fact]
    public async Task TheSummary_CountsWhatTheListFinds_AndNeverAnotherShop()
    {
        var world = await WorldAsync();
        foreach (var (list, token, query) in new[]
        {
            (AdminOrders, world.Admin, $"search={world.Tag}"), (AdminOrders, world.Admin, $"shopId={world.Shop}"), (AdminOrders, world.Admin, $"shopId={world.Shop}&from=2026-12-12T00:00:00Z"),
            (world.ShopUrl, world.OwnerToken, ""), (world.ShopUrl, world.OwnerToken, "to=2026-12-12T00:00:00Z"), (world.ShopUrl, world.OwnerToken, $"search={world.Tag}-A3")
        })
        {
            var summary = (await GetAsync($"{list}/summary?{query}", token)).Body;
            Assert.Equal(["statuses", "totalCount"], Names(summary));
            Assert.Equal(Total(await GetAsync($"{list}?{query}", token)), summary.GetProperty("totalCount").GetInt32());
            Assert.Equal(7, summary.GetProperty("statuses").GetArrayLength());
            foreach (var entry in summary.GetProperty("statuses").EnumerateArray())
                Assert.Equal(Total(await GetAsync($"{list}?{query}&status={entry.GetProperty("status").GetInt32()}", token)), entry.GetProperty("count").GetInt32());
        }
        var own = (await GetAsync($"{world.ShopUrl}/summary", world.OwnerToken)).Body;
        Assert.Equal((5, "2,1,0,0,1,0,1"), (own.GetProperty("totalCount").GetInt32(), string.Join(",", own.GetProperty("statuses").EnumerateArray().Select(entry => entry.GetProperty("count").GetInt32()))));
    }

    [Fact]
    public async Task TheDetails_ShowDeliveryContactShopAndDeadline_ToAdministratorsAndTheOwner()
    {
        var world = await WorldAsync();
        foreach (var (url, token) in new[] { ($"{AdminOrders}/{world.Own[0]}", world.Admin), ($"{world.ShopUrl}/{world.Own[0]}", world.OwnerToken) })
        {
            var reply = await GetAsync(url, token);
            Assert.Equal(DetailFields, Names(reply.Body));
            Assert.Equal("\"o1\"", reply.ETag);
            var delivery = reply.Body.GetProperty("delivery");
            Assert.Equal(DeliveryFields, Names(delivery));
            string?[] stored = [Recipient.Line1, Recipient.Line2, Recipient.City, Recipient.Name, Recipient.Phone, "IN", Recipient.PostalCode, "MH"];
            Assert.Equal(stored, DeliveryFields.Select(field => delivery.GetProperty(field).GetString()));
            Assert.Equal(($"Shop {world.Tag}", Day.AddHours(24)), (reply.Body.GetProperty("shopName").GetString(), reply.Body.GetProperty("confirmBeforeUtc").GetDateTimeOffset()));
            Assert.Equal((3, 1), (reply.Body.GetProperty("items").GetArrayLength(), reply.Body.GetProperty("history").GetArrayLength()));
            AssertNone(Recipient.Internal, reply);
        }
        // A confirmed order has no deadline.
        Assert.Equal(JsonValueKind.Null, (await GetAsync($"{AdminOrders}/{world.Own[2]}", world.Admin)).Body.GetProperty("confirmBeforeUtc").ValueKind);
    }

    [Fact]
    public async Task TheDetails_AreNotKeptByBrowsersOrProxies()
    {
        var world = await WorldAsync();
        foreach (var (url, token) in new[] { ($"{AdminOrders}/{world.Own[0]}", world.Admin), ($"{world.ShopUrl}/{world.Own[0]}", world.OwnerToken) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new("Bearer", token);
            using var response = await client.SendAsync(request);
            Assert.Equal((HttpStatusCode.OK, true), (response.StatusCode, response.Headers.CacheControl?.NoStore));
        }
    }

    [Fact]
    public async Task AnOwner_GetsNothingOfAnotherShop_ByAnyRoute()
    {
        var world = await WorldAsync();
        foreach (var shop in new[] { world.OtherShop, world.DharmaShop, Guid.NewGuid() })
            foreach (var url in new[] { PartnerOrders(shop), $"{PartnerOrders(shop)}/summary", $"{PartnerOrders(shop)}/{world.Other}", $"{PartnerOrders(shop)}/{world.Own[0]}" })
                AssertRefused(await GetAsync(url, world.OwnerToken, HttpStatusCode.NotFound), "shop_not_found");
        foreach (var order in new[] { world.Other, world.Dharma, Guid.NewGuid() })
            AssertRefused(await GetAsync($"{world.ShopUrl}/{order}", world.OwnerToken, HttpStatusCode.NotFound), "order_not_found");

        // There is no shop parameter for owners: naming another shop changes nothing.
        Assert.Equal(world.OwnNewestFirst, Ids(await GetAsync($"{world.ShopUrl}?shopId={world.OtherShop}", world.OwnerToken)));
        Assert.Equal(5, (await GetAsync($"{world.ShopUrl}/summary?shopId={world.OtherShop}", world.OwnerToken)).Body.GetProperty("totalCount").GetInt32());
        Assert.Equal(0, Total(await GetAsync($"{world.ShopUrl}?search={world.Tag}-B", world.OwnerToken)));
    }

    [Fact]
    public async Task EachRouteFamily_AcceptsOnlyItsOwnRole_AsStoredByTheServer()
    {
        var world = await WorldAsync();
        var customer = await factory.SeedUserAsync(Phone(), RoleCodes.Customer);
        // Claims both staff roles; the server reads the roles itself.
        var forged = AdminApiFactory.MintAccessToken(customer, await factory.SeedSessionAsync(customer), AuthPolicyOptions.AdminAudience, RoleCodes.Admin, RoleCodes.PoojaShop);
        foreach (var path in new[] { "", "/summary", $"/{world.Own[0]}" })
        {
            await GetAsync(AdminOrders + path, world.OwnerToken, HttpStatusCode.Forbidden);
            await GetAsync(world.ShopUrl + path, world.Admin, HttpStatusCode.Forbidden);
            foreach (var url in new[] { AdminOrders + path, world.ShopUrl + path })
            {
                await GetAsync(url, forged, HttpStatusCode.Forbidden);
                await GetAsync(url, null, HttpStatusCode.Unauthorized);
            }
        }
    }

    [Fact]
    public async Task InvalidFilters_AnswerAProblem_ThatNamesTheField_AndNeverRepeatsTheValue()
    {
        var world = await WorldAsync();
        foreach (var (url, token) in new[] { (AdminOrders, world.Admin), (world.ShopUrl, world.OwnerToken) })
        {
            foreach (var (query, field) in new[]
            {
                ("status=9", "status"), ("status=Pending", "status"), ("search=%25", "search"), ("search=%2B919812345678", "search"), ("search=Ravindra%20Doorstep", "search"),
                ("from=2026-12-11", "from"), ("to=x", "to"), ("from=2026-12-12T00:00:00Z&to=2026-12-11T00:00:00Z", "to"), ("page=x", "page"), ("pageSize=1.5", "pageSize")
            })
            {
                var reply = await GetAsync($"{url}?{query}", token, HttpStatusCode.BadRequest);
                AssertRefused(reply, "orders_query_invalid");
                Assert.Equal([field], Names(reply.Body.GetProperty("errors")));
            }
            foreach (var query in new[] { "page=0", "pageSize=0", "pageSize=101", $"page={int.MaxValue}&pageSize=100" })
                AssertRefused(await GetAsync($"{url}?{query}", token, HttpStatusCode.BadRequest), "orders_query_invalid");
            AssertRefused(await GetAsync($"{url}/summary?from=x", token, HttpStatusCode.BadRequest), "orders_query_invalid");
        }
        Assert.Equal(["shopId"], Names((await GetAsync($"{AdminOrders}?shopId=x", world.Admin, HttpStatusCode.BadRequest)).Body.GetProperty("errors")));
    }

    [Fact]
    public async Task ListsAndSummaries_HoldNoCustomerData_AndNothingOfItIsLogged()
    {
        var world = await WorldAsync();
        foreach (var (url, token) in new[] { (AdminOrders, world.Admin), (world.ShopUrl, world.OwnerToken) })
        {
            foreach (var path in new[] { "?pageSize=100", "/summary" }) AssertNone(Recipient.Everything, await GetAsync(url + path, token));
            await GetAsync($"{url}/{world.Own[0]}", token);
            await GetAsync($"{url}/{Guid.NewGuid()}", token, HttpStatusCode.NotFound);
            // Somebody types a phone number into the search. It is refused, but it is part of the address of the request.
            await GetAsync($"{url}?search={Recipient.Phone[1..]}x@", token, HttpStatusCode.BadRequest);
        }
        var logs = factory.Logs.Entries.ToArray();
        // Otherwise nothing of these requests was captured, and the next line would prove nothing.
        Assert.Contains(logs, entry => entry.Text.Contains(world.Own[0].ToString(), StringComparison.OrdinalIgnoreCase));

        // Nothing at any level, except that ASP.NET Core itself notes the address of a request, with what was typed, below Warning.
        const string framework = "Microsoft.AspNetCore";
        AssertNotLogged(logs.Where(entry => entry.Category != $"{framework}.Hosting.Diagnostics"));
        // The levels of appsettings.json leave those notes out, so with them nothing is logged at all.
        Assert.Equal(("Information", "Warning"), (Setting("Default"), Setting(framework)));
        AssertNotLogged(logs.Where(entry => entry.Level >= (entry.Category.StartsWith(framework, StringComparison.Ordinal) ? LogLevel.Warning : LogLevel.Information)));

        string? Setting(string category) => factory.Services.GetRequiredService<IConfiguration>()[$"Logging:LogLevel:{category}"];
        static void AssertNotLogged(IEnumerable<CapturedLogs.Entry> entries) =>
            Assert.DoesNotContain(entries, entry => Recipient.ContactData.Any(value => entry.Text.Contains(value, StringComparison.OrdinalIgnoreCase)));
    }

    // ---- helpers ----

    /// <summary>Own orders: 1 Pending with a deadline and three lines, 2 Pending, 3 Confirmed, 4 Out for delivery, 5 Cancelled; one day apart. Then one of the other shop and one of Dharma's.</summary>
    private async Task<World> WorldAsync()
    {
        var tag = $"T{Guid.NewGuid().ToString("N")[..10]}";
        var (_, admin) = await SignInAsync(RoleCodes.Admin);
        var (owner, ownerToken) = await SignInAsync(RoleCodes.PoojaShop);
        var (other, otherToken) = await SignInAsync(RoleCodes.PoojaShop);
        var (shop, otherShop, dharmaShop) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await factory.Orders.AddShopAsync(shop, owner, $"Shop {tag}");
        await factory.Orders.AddShopAsync(otherShop, other, $"Other {tag}");
        await factory.Orders.AddShopAsync(dharmaShop, null, $"Dharma {tag}");
        OrderStatus[] statuses = [OrderStatus.Pending, OrderStatus.Pending, OrderStatus.Confirmed, OrderStatus.OutForDelivery, OrderStatus.Cancelled];
        var own = new Guid[statuses.Length];
        for (var i = 0; i < own.Length; i++)
            own[i] = await factory.Orders.AddOrderAsync(shop, $"{tag}-A{i + 1}", statuses[i], Day.AddDays(i), i == 0 ? 3 : 1, i == 0 ? Day.AddHours(24) : null);
        return new World(tag, admin, owner, ownerToken, otherToken, shop, otherShop, dharmaShop, own,
            await factory.Orders.AddOrderAsync(otherShop, $"{tag}-B1", OrderStatus.Pending, Day.AddDays(10)),
            await factory.Orders.AddOrderAsync(dharmaShop, $"{tag}-C1", OrderStatus.Pending, Day.AddDays(11)));
    }

    private static string Phone() => $"+9194300{Interlocked.Increment(ref phones):D5}";

    private async Task<(Guid Id, string Token)> SignInAsync(string role)
    {
        var user = await factory.SeedUserAsync(Phone(), role);
        return (user.Id, AdminApiFactory.MintAccessToken(user, await factory.SeedSessionAsync(user), AuthPolicyOptions.AdminAudience, role));
    }

    private async Task<ApiReply> GetAsync(string url, string? token, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var reply = await SendAsync(client, HttpMethod.Get, url, token);
        Assert.True(reply.Status == expected, $"GET {url}: {reply}");
        return reply;
    }

    private static void AssertRefused(ApiReply reply, string code)
    {
        AssertProblem(reply, reply.Status, code);
        AssertNone(Recipient.Everything, reply);
    }

    private static void AssertNone(string[] values, ApiReply reply) =>
        Assert.All(values, value => Assert.DoesNotContain(value, reply.Body.GetRawText(), StringComparison.OrdinalIgnoreCase));

    private static JsonElement[] Items(ApiReply reply) => reply.Body.GetProperty("items").EnumerateArray().ToArray();

    private static Guid[] Ids(ApiReply reply) => Items(reply).Select(item => item.GetProperty("id").GetGuid()).ToArray();

    private static int Total(ApiReply reply) => reply.Body.GetProperty("totalCount").GetInt32();

    private static string[] Names(JsonElement element) => element.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray();
}
