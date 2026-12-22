using System.Net;
using System.Text.Json;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using static Dharma.Admin.Api.Tests.ShopApiDriver;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The staff order list, summary and details (doc 28 §10.4) on the isolated MySQL test server: what depends on MySQL itself, namely the comparison
/// of order numbers and times, the sorting of ids, ownership after a transfer, and that reading changes nothing. The rest is in StaffOrderApiTests.
/// </summary>
public sealed class StaffOrderListMySqlTests(AdminMySqlFactory factory) : IClassFixture<AdminMySqlFactory>
{
    private const string AdminOrders = "/api/v1/admin/orders";
    private const string ContactName = "Ravindra Doorstep";
    private const string ContactPhone = "+919812345678";
    private const string AddressLine = "42 Hidden Lotus Lane";
    private static readonly DateTimeOffset Moment = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddMinutes(-5));
    private readonly ShopApiDriver api = new(factory, "+91932");

    [Fact]
    public async Task ListSummaryAndDetails_AgreeForBothRoles_AndChangeNothing()
    {
        var (_, admin) = await api.SignInAsync(RoleCodes.Admin);
        var (owner, partner) = await api.SignInAsync(RoleCodes.PoojaShop);
        var shop = await api.SeedShopAsync(ShopOperatedBy.Partner, owner, true, "List shop");
        var foreign = await api.SeedShopAsync(ShopOperatedBy.Dharma, null, true, "Dharma shop");
        var (customer, _) = await api.SeedUserAsync(true, RoleCodes.Customer);
        // Three orders of the same moment, so that only the id orders them.
        var orders = new List<(Guid Id, string Number)>();
        for (var i = 0; i < 3; i++) orders.Add(await SeedOrderAsync(shop, (await api.SeedUserAsync(true, RoleCodes.Customer)).Id));
        var other = await SeedOrderAsync(foreign, customer);
        var before = await api.CaptureAsync();

        foreach (var (list, token) in new[] { ($"{AdminOrders}?shopId={shop}", admin), ($"{PartnerShops}/{shop}/orders?", partner) })
        {
            var seen = new List<Guid>();
            for (var page = 1; page <= 3; page++)
            {
                var reply = await GetAsync($"{list}&page={page}&pageSize=1", token);
                Assert.Equal(3, reply.Body.GetProperty("totalCount").GetInt32());
                seen.Add(Assert.Single(Items(reply)).GetProperty("id").GetGuid());
            }
            Assert.Equal(orders.Select(order => order.Id).Order(), seen.Order());
            // Case does not matter, as for shop names.
            Assert.Equal(orders[0].Id, Assert.Single(Items(await GetAsync($"{list}&search={orders[0].Number[4..].ToUpperInvariant()}", token))).GetProperty("id").GetGuid());
            Assert.Equal(3, Items(await GetAsync($"{list}&status=1", token)).Length);
            Assert.Empty(Items(await GetAsync($"{list}&status=2,3", token)));
            Assert.Empty(Items(await GetAsync($"{list}&search={other.Number}", token)));
            var row = Items(await GetAsync(list, token))[0];
            var created = Uri.EscapeDataString(row.GetProperty("createdAtUtc").GetDateTimeOffset().ToString("O"));
            Assert.Equal(3, Items(await GetAsync($"{list}&from={created}", token)).Length);
            Assert.Empty(Items(await GetAsync($"{list}&to={created}", token)));
            Assert.Equal(1, row.GetProperty("itemCount").GetInt32());
        }
        foreach (var (summary, token) in new[] { ($"{AdminOrders}/summary?shopId={shop}", admin), ($"{PartnerShops}/{shop}/orders/summary", partner) })
        {
            var body = (await GetAsync(summary, token)).Body;
            Assert.Equal(3, body.GetProperty("totalCount").GetInt32());
            Assert.Equal([3, 0, 0, 0, 0, 0, 0], body.GetProperty("statuses").EnumerateArray().Select(entry => entry.GetProperty("count").GetInt32()));
        }
        foreach (var (url, token) in new[] { ($"{AdminOrders}/{orders[0].Id}", admin), ($"{PartnerShops}/{shop}/orders/{orders[0].Id}", partner) })
        {
            var body = (await GetAsync(url, token)).Body;
            var delivery = body.GetProperty("delivery");
            Assert.Equal((ContactName, ContactPhone, AddressLine, "List shop"), (delivery.GetProperty("contactName").GetString(), delivery.GetProperty("contactPhone").GetString(),
                delivery.GetProperty("addressLine1").GetString(), body.GetProperty("shopName").GetString()));
        }
        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after reading");
    }

    [Fact]
    public async Task AFormerOwner_LosesTheOrdersAtOnce_AndTheNewOwnerGetsThem()
    {
        var (first, former) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (second, next) = await api.SignInAsync(RoleCodes.PoojaShop);
        var shop = await api.SeedShopAsync(ShopOperatedBy.Partner, first, true, "Transferred shop");
        var order = await SeedOrderAsync(shop, (await api.SeedUserAsync(true, RoleCodes.Customer)).Id);
        string[] urls = [$"{PartnerShops}/{shop}/orders", $"{PartnerShops}/{shop}/orders/summary", $"{PartnerShops}/{shop}/orders/{order.Id}"];

        foreach (var url in urls)
        {
            await GetAsync(url, former);
            await GetAsync(url, next, HttpStatusCode.NotFound);
        }
        await api.ExecuteAsync(async db =>
        {
            (await db.PoojaShops.FindAsync(shop))!.OwnerUserId = second;
            await db.SaveChangesAsync();
        });
        foreach (var url in urls)
        {
            var refused = await GetAsync(url, former, HttpStatusCode.NotFound);
            AssertProblem(refused, HttpStatusCode.NotFound, "shop_not_found");
            Assert.DoesNotContain(ContactName, refused.Body.GetRawText(), StringComparison.Ordinal);
            await GetAsync(url, next);
        }
    }

    private async Task<(Guid Id, string Number)> SeedOrderAsync(Guid shop, Guid customer)
    {
        var id = (await api.SeedTradeAsync(shop, customer)).OrderId;
        var number = $"DRM-{Guid.NewGuid():N}"[..32];
        await api.ExecuteAsync(async db =>
        {
            var order = (await db.Orders.FindAsync(id))!;
            (order.OrderNumber, order.CreatedAtUtc) = (number, Moment);
            db.OrderAddresses.Add(new OrderAddressRecord { Id = Guid.NewGuid(), OrderId = id, ContactName = ContactName, ContactPhone = ContactPhone, AddressLine1 = AddressLine, City = "Pune", State = "MH", PostalCode = "411001" });
            await db.SaveChangesAsync();
        });
        return (id, number);
    }

    private async Task<ApiReply> GetAsync(string url, string token, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var reply = await api.SendAsync(HttpMethod.Get, url, token);
        Assert.True(reply.Status == expected, $"GET {url}: {reply}");
        return reply;
    }

    private static JsonElement[] Items(ApiReply reply) => reply.Body.GetProperty("items").EnumerateArray().ToArray();
}
