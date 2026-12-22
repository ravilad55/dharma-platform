using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Dharma.Order.Domain;
using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;
using static Dharma.Admin.Api.Tests.TwoHosts;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// T17: 200 random actions of customers, staff and the expiry worker, eight at a time, over HTTP. The seed fixes which actions are requested; how they
/// overlap differs in every run. Each action must get one of the answers it may get, the stock must equal what the answers add up to, and the
/// reconciliation must find nothing. Single races are tested in StaffStockRaceTests and CheckoutMySqlTests.
/// </summary>
public sealed class MixedActionTests(TwoHosts hosts, ITestOutputHelper output) : IClassFixture<TwoHosts>
{
    private const int Operations = 200;
    private const int AtOnce = 8;

    private static readonly (string Name, int Weight)[] Mix =
    [
        ("cart-add", 16), ("cart-update", 5), ("cart-remove", 4), ("cart-clear", 2), ("checkout", 24), ("customer-cancel", 4), ("confirm", 11), ("start-processing", 6), ("ready", 5),
        ("dispatch", 8), ("deliver", 4), ("staff-cancel", 3), ("receipts", 4), ("adjustments", 4), ("write-offs", 2), ("stock-count", 3), ("expire", 1)
    ];

    /// <summary>The refusals that each action may get. Anything else, above all a 5xx, fails the run.</summary>
    private static readonly Dictionary<string, string[]> Refusals = new()
    {
        ["cart-add"] = ["cart_concurrent"],
        ["cart-update"] = ["cart_concurrent", "cart_item_not_found"],
        ["cart-remove"] = ["cart_concurrent", "cart_item_not_found"],
        ["cart-clear"] = ["cart_concurrent"],
        ["checkout"] = ["cart_concurrent", "cart_empty", "cart_not_found", "insufficient_stock", "order_busy"],
        ["customer-cancel"] = ["order_state_conflict", "order_busy"],
        ["confirm"] = ["order_state_conflict", "version_mismatch", "order_expired", "order_busy"],
        ["start-processing"] = ["order_state_conflict", "version_mismatch", "order_busy"],
        ["ready"] = ["order_state_conflict", "version_mismatch", "order_busy"],
        ["dispatch"] = ["order_state_conflict", "version_mismatch", "order_busy"],
        ["deliver"] = ["order_state_conflict", "version_mismatch", "order_busy"],
        ["staff-cancel"] = ["order_state_conflict", "version_mismatch", "order_busy"],
        ["receipts"] = ["inventory_busy"],
        ["adjustments"] = ["quantity_exceeds_stock", "inventory_busy"],
        ["write-offs"] = ["quantity_exceeds_stock", "inventory_busy"],
        ["stock-count"] = ["version_mismatch", "quantity_exceeds_stock", "inventory_busy"],
        ["expire"] = []
    };

    private sealed record Step(int Number, string Name, int Customer, int Product, int Quantity, int Pick, bool Admin);
    private sealed record Placed(Guid Id, int Shop, Person Customer);

    [Theory]
    [InlineData(20261220)]
    [InlineData(1)]
    [InlineData(271828)]
    [InlineData(314159)]
    [InlineData(602214)]
    public async Task TwoHundredMixedActions_KeepStockLedgerAndOrdersConsistent(int seed)
    {
        // Two shops with three products each, and eight customers, half of them in each shop.
        Shop[] shops = [await hosts.NewShopAsync(), await hosts.NewShopAsync()];
        var products = new List<Guid>();
        for (var i = 0; i < 6; i++) products.Add(await hosts.NewProductAsync(shops[i / 3], 15));
        var customers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => hosts.NewCustomerAsync()));
        var expected = new ConcurrentDictionary<Guid, int>(products.Select(product => KeyValuePair.Create(product, 15)));
        var orders = new ConcurrentQueue<Placed>();
        var log = new ConcurrentQueue<(int Number, string Line)>();
        var results = new ConcurrentQueue<(string Name, string Result)>();

        // Orders in every state before dispatch, most of them ready, so that the actions have something to act on.
        string[] progress = ["confirm", "start-processing", "ready"];
        for (var i = 0; i < customers.Length; i++)
        {
            var order = await hosts.PlaceOrderAsync(customers[i], (products[(i % 2 * 3) + (i % 3)], 2));
            await hosts.AdvanceAsync(shops[i % 2], order, progress[..Math.Min(i, 3)]);
            orders.Enqueue(new Placed(order, i % 2, customers[i]));
        }

        var steps = Plan(seed);
        var watch = Stopwatch.StartNew();
        await Parallel.ForEachAsync(steps, new ParallelOptions { MaxDegreeOfParallelism = AtOnce }, async (step, _) =>
        {
            var started = watch.ElapsedMilliseconds;
            var (target, reply) = await RunAsync(step);
            var result = reply is null ? target == "nothing to act on" ? "skipped" : "ok" : reply.Status is HttpStatusCode.OK or HttpStatusCode.Created ? "ok" : reply.Code ?? reply.ToString();
            results.Enqueue((step.Name, result));
            log.Enqueue((step.Number, $"OP seed={seed} #{step.Number:D3} {started,5}-{watch.ElapsedMilliseconds,-5}ms {step.Name,-16} {target} => {result}"));
        });

        foreach (var (_, line) in log.OrderBy(entry => entry.Number)) output.WriteLine(line);
        output.WriteLine($"RUN seed={seed}: {Operations} actions in {watch.ElapsedMilliseconds} ms, {orders.Count} orders with the first {customers.Length}; " +
            string.Join("; ", results.GroupBy(entry => entry.Name).OrderBy(group => group.Key).Select(group => $"{group.Key}: {string.Join(", ", group.GroupBy(entry => entry.Result).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}"))}")));
        Assert.Equal(Operations, results.Count);
        Assert.DoesNotContain(results, entry => entry.Result is not ("ok" or "skipped") && !Refusals[entry.Name].Contains(entry.Result));
        // A run in which nothing happened would prove nothing.
        Assert.True(orders.Count >= 25 && results.Where(entry => entry is { Name: "dispatch", Result: "ok" }).Skip(2).Any(), "The run placed or dispatched too little.");

        // What the answers add up to is what the shop sees, and what is reserved is what open orders hold.
        var held = await hosts.Staff.QueryAsync(db => db.OrderItems.Where(item => products.Contains(item.ProductId) && db.Orders.Any(order => order.Id == item.OrderId && (int)order.Status < (int)OrderStatus.OutForDelivery))
            .GroupBy(item => item.ProductId).Select(group => new { group.Key, Units = group.Sum(item => item.Quantity) }).ToDictionaryAsync(row => row.Key, row => row.Units));
        for (var i = 0; i < products.Count; i++)
            Assert.Equal((expected[products[i]], held.GetValueOrDefault(products[i])), await hosts.BalanceAsync(shops[i / 3], products[i]));
        // Every order was answered to its customer, and no other exists.
        var customerIds = customers.Select(customer => customer.Id).ToArray();
        var stored = await hosts.Staff.QueryAsync(db => db.Orders.Where(order => customerIds.Contains(order.CustomerId)).Select(order => order.Id).ToListAsync());
        Assert.Equal(orders.Select(order => order.Id).Order(), stored.Order());
        await InventoryReconciliationScript.AssertCleanAsync(hosts.Database, output);

        async Task<(string Target, ApiReply? Reply)> RunAsync(Step step)
        {
            var shopIndex = step.Product / 3;
            var (shop, product) = (shops[shopIndex], products[step.Product]);
            // A cart belongs to one shop, so each customer buys in one only.
            var customer = customers[step.Customer];
            var own = products[(step.Customer % 2 * 3) + (step.Product % 3)];
            switch (step.Name)
            {
                case "cart-add":
                    return ($"customer {step.Customer} product {own} quantity {step.Quantity}", await hosts.AddToCartAsync(customer, own, step.Quantity));
                case "cart-update" or "cart-remove":
                    var lines = AssertOk(await RequestAsync(hosts.Customers, HttpMethod.Get, "/api/v1/cart", customer.Token)).Body.GetProperty("items");
                    if (lines.GetArrayLength() == 0) return ("nothing to act on", null);
                    var line = lines[step.Pick % lines.GetArrayLength()].GetProperty("id").GetGuid();
                    return ($"customer {step.Customer} line {line}", step.Name == "cart-remove"
                        ? await RequestAsync(hosts.Customers, HttpMethod.Delete, $"/api/v1/cart/items/{line}", customer.Token)
                        : await RequestAsync(hosts.Customers, HttpMethod.Put, $"/api/v1/cart/items/{line}", customer.Token, new { quantity = step.Quantity }));
                case "cart-clear":
                    return ($"customer {step.Customer}", await RequestAsync(hosts.Customers, HttpMethod.Delete, "/api/v1/cart", customer.Token));
                case "checkout":
                    // As from an impatient customer: the same request twice at once. Both must mean the same order.
                    var key = $"{seed}-{step.Number}";
                    if (AssertOk(await RequestAsync(hosts.Customers, HttpMethod.Get, "/api/v1/cart", customer.Token)).Body.GetProperty("itemCount").GetInt32() == 0) await hosts.AddToCartAsync(customer, own, step.Quantity);
                    var twice = step.Pick % 4 == 0 ? await Task.WhenAll(hosts.CheckoutAsync(customer, key), hosts.CheckoutAsync(customer, key)) : [await hosts.CheckoutAsync(customer, key)];
                    var created = twice.Where(reply => reply.Status == HttpStatusCode.Created).Select(reply => reply.Body.GetProperty("id").GetGuid()).Distinct().ToArray();
                    if (created.Length == 0) return ($"customer {step.Customer} x{twice.Length}", twice[0]);
                    orders.Enqueue(new Placed(Assert.Single(created), step.Customer % 2, customer));
                    return ($"customer {step.Customer} x{twice.Length} order {created[0]}", twice.First(reply => reply.Status == HttpStatusCode.Created));
                case "receipts" or "adjustments" or "write-offs" or "stock-count":
                    object body = step.Name switch
                    {
                        "receipts" => new { quantity = step.Quantity, note = "Restock" },
                        "adjustments" => new { quantityChange = step.Pick % 2 == 0 ? step.Quantity : -step.Quantity, reason = step.Pick % 2 == 0 ? "found" : "lost", note = "Correction" },
                        "write-offs" => new { type = "damage", quantity = step.Quantity, reason = "broken", note = "Broken" },
                        _ => new { countedQuantity = step.Pick % 20, note = "Shelf count" }
                    };
                    var change = await hosts.StockAsync(shop, product, step.Name, body, admin: step.Admin);
                    if (change.Status == HttpStatusCode.OK)
                        expected.AddOrUpdate(product, 0, (_, units) => units + change.Body.GetProperty("movements").EnumerateArray().Sum(row => row.GetProperty("onHandDelta").GetInt32()));
                    return ($"product {product} {System.Text.Json.JsonSerializer.Serialize(body)}", change);
                case "expire":
                    var run = await hosts.ExpireAsync(TimeSpan.FromHours(25), maxOrders: 2);
                    Assert.True(run.Completed && run.Failed.Count == 0, $"The worker failed: {run.Error}");
                    return ($"closed {run.Closed}, skipped {run.Skipped}", null);
                default:
                    var order = await ChooseAsync(step);
                    if (step.Name == "customer-cancel") return ($"order {order.Id}", await hosts.CancelAsync(order.Customer, order.Id, NewKey()));
                    var acted = await hosts.ActAsync(shops[order.Shop], order.Id, step.Name == "staff-cancel" ? "cancel" : step.Name, admin: step.Admin);
                    if (step.Name == "dispatch" && acted.Status == HttpStatusCode.OK)
                        foreach (var item in AssertOk(await hosts.OrderAsync(order.Customer, order.Id)).Body.GetProperty("items").EnumerateArray())
                            expected.AddOrUpdate(item.GetProperty("productId").GetGuid(), 0, (_, units) => units - item.GetProperty("quantity").GetInt32());
                    return ($"order {order.Id}", acted);
            }
        }

        // Mostly an order that the action fits, sometimes any. Another action may still be faster.
        async Task<Placed> ChooseAsync(Step step)
        {
            var all = orders.ToArray();
            if (step.Pick % 5 == 0) return all[step.Pick % all.Length];
            OrderStatus[] fitting = step.Name switch
            {
                "start-processing" => [OrderStatus.Confirmed],
                "ready" => [OrderStatus.Processing],
                "dispatch" => [OrderStatus.ReadyForDelivery],
                "deliver" => [OrderStatus.OutForDelivery],
                "staff-cancel" => [OrderStatus.Confirmed, OrderStatus.Processing, OrderStatus.ReadyForDelivery],
                _ => [OrderStatus.Pending]
            };
            var ids = all.Select(order => order.Id).ToArray();
            var states = await hosts.Staff.QueryAsync(db => db.Orders.AsNoTracking().Where(order => ids.Contains(order.Id)).Select(order => new { order.Id, order.Status }).ToListAsync());
            var fits = all.Where(order => states.Any(state => state.Id == order.Id && fitting.Contains(state.Status))).ToArray();
            return fits.Length > 0 ? fits[step.Pick % fits.Length] : all[step.Pick % all.Length];
        }
    }

    private static List<Step> Plan(int seed)
    {
#pragma warning disable CA5394 // Repeatable, not secret.
        var random = new Random(seed);
        var total = Mix.Sum(entry => entry.Weight);
        return Enumerable.Range(1, Operations).Select(number =>
        {
            var point = random.Next(total);
            var name = Mix.First(entry => (point -= entry.Weight) < 0).Name;
            return new Step(number, name, random.Next(8), random.Next(6), random.Next(1, 4), random.Next(1000), random.Next(3) == 0);
        }).ToList();
#pragma warning restore CA5394
    }
}
