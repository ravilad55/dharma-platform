using System.Net;
using System.Text.Json;
using MySqlConnector;
using Xunit.Abstractions;
using static Dharma.Admin.Api.Tests.TwoHosts;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// T20: a checkout and a change by staff want the same product at the same moment. The test holds the product's inventory row, lets both requests
/// queue for it in a chosen order, and lets go. So each order of arrival is really tested, and each has one right result.
/// </summary>
public sealed class StaffStockRaceTests(TwoHosts hosts, ITestOutputHelper output) : IClassFixture<TwoHosts>, IAsyncLifetime
{
    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => InventoryReconciliationScript.AssertCleanAsync(hosts.Database, output);

    /// <summary>
    /// Five units. The last columns are the answers of checkout and staff and the final balance, if the checkout comes first and if staff come first.
    /// For dispatch and release, another order already holds two of the units.
    /// </summary>
    [Theory]
    [InlineData("receipt of 4", 3, "ok ok 9/3", "ok ok 9/3")]
    [InlineData("adjustment by 4", 3, "ok ok 9/3", "ok ok 9/3")]
    [InlineData("adjustment by -4", 3, "ok quantity_exceeds_stock 5/3", "insufficient_stock:1 ok 1/0")]
    [InlineData("adjustment by -2", 3, "ok ok 3/3", "ok ok 3/3")]
    [InlineData("write-off of 4", 3, "ok quantity_exceeds_stock 5/3", "insufficient_stock:1 ok 1/0")]
    [InlineData("count of 1", 3, "ok quantity_exceeds_stock 5/3", "insufficient_stock:1 ok 1/0")]
    [InlineData("count of 5", 3, "ok ok 5/3", "ok ok 5/3")]
    [InlineData("count of 8", 6, "insufficient_stock:5 ok 8/0", "ok ok 8/6")]
    [InlineData("receipt of 1", 6, "insufficient_stock:5 ok 6/0", "ok ok 6/6")]
    [InlineData("dispatch of 2", 3, "ok ok 3/3", "ok ok 3/3")]
    [InlineData("dispatch of 2", 4, "insufficient_stock:3 ok 3/0", "insufficient_stock:3 ok 3/0")]
    [InlineData("release of 2", 4, "insufficient_stock:3 ok 5/0", "ok ok 5/4")]
    public async Task CheckoutAndStaff_InBothOrdersOfArrival(string operation, int ordered, string checkoutFirst, string staffFirst)
    {
        foreach (var (first, expected) in new[] { (true, checkoutFirst), (false, staffFirst) })
        {
            var shop = await hosts.NewShopAsync();
            var product = await hosts.NewProductAsync(shop, 5);
            var (kind, quantity) = (operation.Split(' ')[0], int.Parse(operation.Split(' ')[^1], System.Globalization.CultureInfo.InvariantCulture));
            var other = await hosts.NewCustomerAsync();
            var held = kind is "dispatch" or "release" ? await hosts.PlaceOrderAsync(other, (product, 2)) : Guid.Empty;
            if (kind == "dispatch") await hosts.AdvanceAsync(shop, held, "confirm", "start-processing", "ready");
            var customer = await hosts.NewCustomerAsync();
            AssertOk(await hosts.AddToCartAsync(customer, product, ordered));
            // Read before the race, as a page that staff have open.
            var version = await VersionAsync(shop, product);
            var orderVersion = kind == "dispatch" ? "\"o4\"" : null;

            Task<ApiReply> Checkout() => hosts.CheckoutAsync(customer, "race");
            Task<ApiReply> Staff() => kind switch
            {
                "receipt" => hosts.StockAsync(shop, product, "receipts", new { quantity }),
                "adjustment" => hosts.StockAsync(shop, product, "adjustments", new { quantityChange = quantity, reason = quantity > 0 ? "found" : "lost" }),
                "write-off" => hosts.StockAsync(shop, product, "write-offs", new { type = "damage", quantity, reason = "broken" }),
                "count" => hosts.StockAsync(shop, product, "stock-count", new { countedQuantity = quantity, note = "Shelf count" }, version),
                "dispatch" => hosts.ActAsync(shop, held, "dispatch", orderVersion),
                _ => hosts.CancelAsync(other, held, "release")
            };
            var (one, two) = await QueueAsync(product, first ? Checkout : Staff, first ? Staff : Checkout);
            var (checkout, staff) = first ? (one, two) : (two, one);

            var (onHand, reserved) = await hosts.BalanceAsync(shop, product);
            var actual = $"{Describe(checkout)} {Describe(staff)} {onHand}/{reserved}";
            output.WriteLine($"{operation}, {ordered} ordered, {(first ? "checkout" : "staff")} first: {actual}");
            Assert.Equal(expected, actual);
            // Reserving is no change that staff must reload for; a change of the units on hand is.
            Assert.Equal(onHand == 5, version == await VersionAsync(shop, product));
            // A refused checkout leaves the cart and no trace of an order.
            var orders = await SendForAsync(customer, "/api/v1/orders");
            var cart = await SendForAsync(customer, "/api/v1/cart");
            Assert.Equal(checkout.Status == HttpStatusCode.Created ? (1, 0) : (0, ordered), (orders.GetProperty("totalCount").GetInt32(), cart.GetProperty("itemCount").GetInt32()));
        }
    }

    /// <summary>Everything at once on two products that are sold together in opposite orders. The result must add up from the answers alone.</summary>
    [Fact]
    public async Task ManyCheckoutsAndAllStaffOperationsAtOnce_NeverOversell()
    {
        for (var round = 0; round < 5; round++)
        {
            var shop = await hosts.NewShopAsync();
            var products = new[] { await hosts.NewProductAsync(shop, 12), await hosts.NewProductAsync(shop, 12) };
            var (dispatching, releasing) = (await hosts.NewCustomerAsync(), await hosts.NewCustomerAsync());
            var ready = await hosts.PlaceOrderAsync(dispatching, (products[0], 2), (products[1], 2));
            await hosts.AdvanceAsync(shop, ready, "confirm", "start-processing", "ready");
            var pending = await hosts.PlaceOrderAsync(releasing, (products[0], 3), (products[1], 3));
            var buyers = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => hosts.NewCustomerAsync()));
            for (var i = 0; i < buyers.Length; i++)
                foreach (var product in i % 2 == 0 ? products : products.Reverse()) AssertOk(await hosts.AddToCartAsync(buyers[i], product, 2));

            var checkouts = buyers.Select(buyer => hosts.CheckoutAsync(buyer, "storm")).ToArray();
            var dispatches = Enumerable.Range(0, 3).Select(_ => hosts.ActAsync(shop, ready, "dispatch", "\"o4\"")).ToArray();
            var cancellations = Enumerable.Range(0, 3).Select(_ => hosts.CancelAsync(releasing, pending, NewKey())).ToArray();
            var stock = products.Select(product => new[]
            {
                hosts.StockAsync(shop, product, "receipts", new { quantity = 3 }), hosts.StockAsync(shop, product, "adjustments", new { quantityChange = -2, reason = "lost" }),
                hosts.StockAsync(shop, product, "adjustments", new { quantityChange = 1, reason = "found" }), hosts.StockAsync(shop, product, "write-offs", new { type = "damage", quantity = 1, reason = "broken" }),
                hosts.StockAsync(shop, product, "stock-count", new { countedQuantity = 11, note = "Shelf count" })
            }).ToArray();
            await Task.WhenAll([.. checkouts, .. dispatches, .. cancellations, .. stock.SelectMany(task => task)]);

            var sold = 0;
            foreach (var reply in checkouts.Select(task => task.Result))
            {
                if (reply.Status == HttpStatusCode.Created) sold++;
                else Assert.True(reply.Code is "insufficient_stock" or "order_busy", reply.ToString());
            }
            Assert.Single(dispatches.Select(task => task.Result.Status), status => status == HttpStatusCode.OK);
            foreach (var task in cancellations) AssertOk(await task);
            for (var i = 0; i < products.Length; i++)
            {
                var changes = 0;
                foreach (var reply in stock[i].Select(task => task.Result))
                {
                    if (reply.Status == HttpStatusCode.OK) changes += reply.Body.GetProperty("movements").EnumerateArray().Sum(row => row.GetProperty("onHandDelta").GetInt32());
                    else Assert.True(reply.Code is "quantity_exceeds_stock" or "version_mismatch" or "inventory_busy", reply.ToString());
                }
                Assert.Equal((12 + changes - 2, 2 * sold), await hosts.BalanceAsync(shop, products[i]));
            }
            output.WriteLine($"round {round + 1}: {sold} of 10 checkouts sold; refused: {string.Join(", ", checkouts.Select(task => task.Result.Code).Concat(stock.SelectMany(tasks => tasks).Select(task => task.Result.Code)).OfType<string>().GroupBy(code => code).Select(group => $"{group.Key} {group.Count()}"))}");
            await InventoryReconciliationScript.AssertCleanAsync(hosts.Database, output);
        }
    }

    private static string Describe(ApiReply reply) => reply.Status is HttpStatusCode.OK or HttpStatusCode.Created ? "ok"
        : reply.Code == "insufficient_stock" ? $"{reply.Code}:{reply.Body.GetProperty("items")[0].GetProperty("availableQuantity").GetInt32()}" : $"{reply.Code ?? reply.ToString()}";

    private async Task<JsonElement> SendForAsync(Person customer, string url) => AssertOk(await RequestAsync(hosts.Customers, HttpMethod.Get, url, customer.Token)).Body;

    private async Task<string?> VersionAsync(Shop shop, Guid product) => AssertOk(await RequestAsync(hosts.Staff.Client, HttpMethod.Get, StockUrl(shop, product), shop.Partner)).ETag;

    /// <summary>Both requests wait for the product's row, the first one ahead of the second. MySQL gives a row lock to those who wait in their order.</summary>
    private async Task<(ApiReply First, ApiReply Second)> QueueAsync(Guid product, Func<Task<ApiReply>> first, Func<Task<ApiReply>> second)
    {
        await using var holder = await hosts.Database.OpenAsync();
        await using var watcher = await hosts.Database.OpenAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await using (var hold = new MySqlCommand($"SELECT `ProductId` FROM `inventory_items` WHERE `ProductId` = '{product}' FOR UPDATE", holder, transaction)) await hold.ExecuteScalarAsync();
        var one = first();
        await WaitAsync(watcher, 1, one);
        var two = second();
        await WaitAsync(watcher, 2, two);
        await transaction.CommitAsync();
        return (await one, await two);
    }

    private async Task WaitAsync(MySqlConnection watcher, int requests, Task<ApiReply> request)
    {
        for (var attempt = 0; attempt < 120; attempt++)
        {
            Assert.False(request.IsCompleted, "The request did not wait for the inventory row.");
            var waiting = await ShopMigrationKit.ScalarAsync(watcher, "SELECT COUNT(DISTINCT `ENGINE_TRANSACTION_ID`) FROM performance_schema.data_locks " +
                $"WHERE `OBJECT_SCHEMA` = '{hosts.Database.Name}' AND `OBJECT_NAME` = 'inventory_items' AND `LOCK_STATUS` = 'WAITING'");
            if (waiting == $"{requests}") return;
            await Task.Delay(25);
        }
        throw new TimeoutException($"{requests} request(s) never waited for the inventory row.");
    }
}
