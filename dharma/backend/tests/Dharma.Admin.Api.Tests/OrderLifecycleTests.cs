using System.Net;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Domain;
using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;
using static Dharma.Admin.Api.Tests.ShopApiDriver;
using static Dharma.Admin.Api.Tests.TwoHosts;

namespace Dharma.Admin.Api.Tests;

/// <summary>T15 and T16: whole order life cycles over HTTP, from the customer's cart in one API to the dispatch by the shop in the other.</summary>
public sealed class OrderLifecycleTests(TwoHosts hosts, ITestOutputHelper output) : IClassFixture<TwoHosts>, IAsyncLifetime
{
    private static readonly string[] ToReady = ["confirm", "start-processing", "ready"];

    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Whatever a test has done, the whole database must be consistent.</summary>
    public Task DisposeAsync() => InventoryReconciliationScript.AssertCleanAsync(hosts.Database, output);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FromCartToDelivery_EveryStepIsVisibleToTheCustomer_AndRepetitionsChangeNothing(bool admin)
    {
        var shop = await hosts.NewShopAsync();
        var (one, two) = (await hosts.NewProductAsync(shop, 10), await hosts.NewProductAsync(shop, 5));
        var customer = await hosts.NewCustomerAsync();
        AssertOk(await hosts.AddToCartAsync(customer, one, 3));
        AssertOk(await hosts.AddToCartAsync(customer, two, 2));

        var created = await hosts.CheckoutAsync(customer, "checkout");
        Assert.Equal((HttpStatusCode.Created, 1, 500m), (created.Status, created.Body.GetProperty("status").GetInt32(), created.Body.GetProperty("total").GetDecimal()));
        var order = created.Body.GetProperty("id").GetGuid();
        Assert.Equal(((10, 3), (5, 2)), (await hosts.BalanceAsync(shop, one), await hosts.BalanceAsync(shop, two)));
        await AssertCustomerSeesAsync(customer, order, OrderStatus.Pending);
        Assert.Equal(0, AssertOk(await RequestAsync(hosts.Customers, HttpMethod.Get, "/api/v1/cart", customer.Token)).Body.GetProperty("itemCount").GetInt32());

        foreach (var (action, status) in new[] { ("confirm", OrderStatus.Confirmed), ("start-processing", OrderStatus.Processing), ("ready", OrderStatus.ReadyForDelivery) })
        {
            var version = AssertOk(await RequestAsync(hosts.Staff.Client, HttpMethod.Get, OrderUrl(shop, order, admin), admin ? shop.Admin : shop.Partner)).ETag;
            var first = AssertOk(await hosts.ActAsync(shop, order, action, version, admin, $"{action}-key"));
            var repeated = AssertOk(await hosts.ActAsync(shop, order, action, version, admin, $"{action}-key"));
            Assert.Equal(first.Body.GetRawText(), repeated.Body.GetRawText());
            await AssertCustomerSeesAsync(customer, order, status);
            // Only checkout and dispatch or cancellation touch stock.
            Assert.Equal(((10, 3), (5, 2)), (await hosts.BalanceAsync(shop, one), await hosts.BalanceAsync(shop, two)));
        }
        AssertProblem(await hosts.CancelAsync(customer, order, "too-late"), HttpStatusCode.Conflict, "order_state_conflict");

        var ready = (await RequestAsync(hosts.Staff.Client, HttpMethod.Get, OrderUrl(shop, order), shop.Partner)).ETag;
        var dispatched = AssertOk(await hosts.ActAsync(shop, order, "dispatch", ready, admin, "dispatch-key"));
        Assert.Equal(dispatched.Body.GetRawText(), AssertOk(await hosts.ActAsync(shop, order, "dispatch", ready, admin, "dispatch-key")).Body.GetRawText());
        AssertProblem(await hosts.ActAsync(shop, order, "dispatch", admin: admin), HttpStatusCode.Conflict, "order_state_conflict");
        AssertProblem(await hosts.ActAsync(shop, order, "cancel", admin: admin), HttpStatusCode.Conflict, "order_state_conflict");

        await AssertCustomerSeesAsync(customer, order, OrderStatus.OutForDelivery);
        Assert.Equal(((7, 0), (3, 0)), (await hosts.BalanceAsync(shop, one), await hosts.BalanceAsync(shop, two)));

        var delivered = AssertOk(await hosts.ActAsync(shop, order, "deliver", dispatched.ETag, admin, "deliver-key"));
        Assert.Equal(delivered.Body.GetRawText(), AssertOk(await hosts.ActAsync(shop, order, "deliver", dispatched.ETag, admin, "deliver-key")).Body.GetRawText());
        Assert.False(AssertOk(await hosts.ActAsync(shop, order, "deliver", admin: admin)).Body.GetProperty("changed").GetBoolean());
        AssertProblem(await hosts.ActAsync(shop, order, "cancel", admin: admin), HttpStatusCode.Conflict, "order_state_conflict");
        AssertProblem(await hosts.CancelAsync(customer, order, "after-delivery"), HttpStatusCode.Conflict, "order_state_conflict");
        await AssertCustomerSeesAsync(customer, order, OrderStatus.Delivered);

        // The delivery added nothing to the stock history.
        Assert.Equal(((7, 0), (3, 0)), (await hosts.BalanceAsync(shop, one), await hosts.BalanceAsync(shop, two)));
        Assert.Equal(["opening_stock 10/0", "reserved 0/3", "dispatched -3/-3"], await hosts.LedgerAsync(shop, one));
        Assert.Equal(["opening_stock 5/0", "reserved 0/2", "dispatched -2/-2"], await hosts.LedgerAsync(shop, two));

        // The app repeats its checkout after all of this: the first answer, and no second order.
        var replay = await hosts.CheckoutAsync(customer, "checkout");
        Assert.Equal((HttpStatusCode.Created, created.Body.GetRawText()), (replay.Status, replay.Body.GetRawText()));
        Assert.Equal((7, 0), await hosts.BalanceAsync(shop, one));
    }

    [Fact]
    public async Task ACustomerCancelsTheirPendingOrder_AndTheStockIsReleasedOnce()
    {
        var shop = await hosts.NewShopAsync();
        var product = await hosts.NewProductAsync(shop, 4);
        var customer = await hosts.NewCustomerAsync();
        var order = await hosts.PlaceOrderAsync(customer, (product, 4));
        Assert.Equal((4, 4), await hosts.BalanceAsync(shop, product));

        // At the same moment, with the same key, other keys, and by the shop.
        var version = (await RequestAsync(hosts.Staff.Client, HttpMethod.Get, OrderUrl(shop, order), shop.Partner)).ETag;
        var replies = await Task.WhenAll(
            hosts.CancelAsync(customer, order, "same"), hosts.CancelAsync(customer, order, "same"), hosts.CancelAsync(customer, order, "other"), hosts.ActAsync(shop, order, "cancel", version));
        Assert.All(replies, reply => AssertOk(reply));
        Assert.Single(replies.Where(reply => reply.Body.GetProperty("changed").GetBoolean()).Select(reply => reply.Text("version") + reply.Text("occurredAtUtc")).Distinct());

        await AssertCustomerSeesAsync(customer, order, OrderStatus.Cancelled);
        Assert.Equal((4, 0), await hosts.BalanceAsync(shop, product));
        Assert.Equal(["opening_stock 4/0", "reserved 0/4", "released 0/-4"], await hosts.LedgerAsync(shop, product));
        // The units can be sold again.
        await hosts.PlaceOrderAsync(await hosts.NewCustomerAsync(), (product, 4));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task StaffCancelAnOrderBeforeDispatch_AndTheStockIsReleasedOnce(int steps)
    {
        var shop = await hosts.NewShopAsync();
        var product = await hosts.NewProductAsync(shop, 6);
        var customer = await hosts.NewCustomerAsync();
        var order = await hosts.PlaceOrderAsync(customer, (product, 2));
        await hosts.AdvanceAsync(shop, order, ToReady[..steps]);

        AssertOk(await hosts.ActAsync(shop, order, "cancel", key: "c", ifMatch: $"\"o{steps + 1}\""));
        AssertOk(await hosts.ActAsync(shop, order, "cancel", key: "c", ifMatch: $"\"o{steps + 1}\""));
        AssertOk(await hosts.ActAsync(shop, order, "cancel", admin: true));
        foreach (var action in new[] { "confirm", "dispatch" })
            AssertProblem(await hosts.ActAsync(shop, order, action), HttpStatusCode.Conflict, "order_state_conflict");

        await AssertCustomerSeesAsync(customer, order, OrderStatus.Cancelled);
        Assert.Equal((6, 0), await hosts.BalanceAsync(shop, product));
        Assert.Equal(["opening_stock 6/0", "reserved 0/2", "released 0/-2"], await hosts.LedgerAsync(shop, product));
    }

    [Fact]
    public async Task AnOrderThatIsNotConfirmedInTime_IsClosedByTheWorker_OnceAndForAll()
    {
        var shop = await hosts.NewShopAsync();
        var product = await hosts.NewProductAsync(shop, 6);
        var (late, confirmed) = (await hosts.NewCustomerAsync(), await hosts.NewCustomerAsync());
        var expired = await hosts.PlaceOrderAsync(late, (product, 2));
        var kept = await hosts.PlaceOrderAsync(confirmed, (product, 1));
        await hosts.AdvanceAsync(shop, kept, "confirm");

        await hosts.ExpireAsync(TimeSpan.FromHours(23.5));
        await AssertCustomerSeesAsync(late, expired, OrderStatus.Pending);
        await Task.WhenAll(hosts.ExpireAsync(TimeSpan.FromHours(25)), hosts.ExpireAsync(TimeSpan.FromHours(25)));
        await hosts.ExpireAsync(TimeSpan.FromHours(26));

        await AssertCustomerSeesAsync(late, expired, OrderStatus.Cancelled);
        await AssertCustomerSeesAsync(confirmed, kept, OrderStatus.Confirmed);
        Assert.Equal((6, 1), await hosts.BalanceAsync(shop, product));
        Assert.Equal(["opening_stock 6/0", "reserved 0/2", "reserved 0/1", "released 0/-2"], await hosts.LedgerAsync(shop, product));
        AssertProblem(await hosts.ActAsync(shop, expired, "confirm"), HttpStatusCode.Conflict, "order_expired");
        AssertOk(await hosts.CancelAsync(late, expired, "after-expiry"));
        Assert.Equal((6, 1), await hosts.BalanceAsync(shop, product));
    }

    [Fact]
    public async Task DeactivatingTheShop_StopsCheckout_ClosesPendingOrders_AndLetsConfirmedOnesFinish()
    {
        var shop = await hosts.NewShopAsync();
        var product = await hosts.NewProductAsync(shop, 9);
        var (first, second, third) = (await hosts.NewCustomerAsync(), await hosts.NewCustomerAsync(), await hosts.NewCustomerAsync());
        var pending = await hosts.PlaceOrderAsync(first, (product, 2));
        var confirmed = await hosts.PlaceOrderAsync(second, (product, 3));
        await hosts.AdvanceAsync(shop, confirmed, "confirm");
        AssertOk(await hosts.AddToCartAsync(third, product, 1));

        AssertOk(await hosts.Staff.SendAsync(HttpMethod.Post, $"{Shops}/{shop.Id}/deactivate", shop.Admin, new { reason = "owner_request" }, await hosts.Staff.ShopVersionAsync(shop.Id)));
        AssertProblem(await hosts.CheckoutAsync(third, "closed"), HttpStatusCode.Conflict, "product_unavailable");
        await hosts.ExpireAsync(TimeSpan.Zero);

        await AssertCustomerSeesAsync(first, pending, OrderStatus.Cancelled);
        await hosts.AdvanceAsync(shop, confirmed, "start-processing", "ready", "dispatch");
        await AssertCustomerSeesAsync(second, confirmed, OrderStatus.OutForDelivery);
        Assert.Equal(["opening_stock 9/0", "reserved 0/2", "reserved 0/3", "released 0/-2", "dispatched -3/-3"], await hosts.LedgerAsync(shop, product));
    }

    /// <summary>T16. Only seeding can create an order as it was before reservations existed.</summary>
    [Fact]
    public async Task AnOrderFromBeforeReservations_IsLeftAlone_CannotBeConfirmed_AndCanBeCancelled()
    {
        var shop = await hosts.NewShopAsync();
        var (customer, _) = await hosts.Staff.SeedUserAsync(true, RoleCodes.Customer);
        var trade = await hosts.Staff.SeedTradeAsync(shop.Id, customer);
        // SeedTradeAsync writes the order without its first history row, which checkout has always written.
        await hosts.Staff.ExecuteAsync(db =>
        {
            db.OrderStatusHistory.Add(new OrderStatusHistoryRecord { Id = Guid.NewGuid(), OrderId = trade.OrderId, ToStatus = OrderStatus.Pending, Actor = "customer", CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1) });
            return db.SaveChangesAsync();
        });
        AssertOk(await hosts.StockAsync(shop, trade.ProductId, "opening-stock", new { unit = "piece", quantity = 5 }));
        var buyer = await hosts.NewCustomerAsync();
        var order = await hosts.PlaceOrderAsync(buyer, (trade.ProductId, 2));

        await hosts.ExpireAsync(TimeSpan.FromHours(25));
        await AssertCustomerSeesAsync(buyer, order, OrderStatus.Cancelled);
        var legacy = await hosts.Staff.QueryAsync(db => db.Orders.AsNoTracking().SingleAsync(row => row.Id == trade.OrderId));
        Assert.Equal((OrderStatus.Pending, 1L, (DateTimeOffset?)null), (legacy.Status, legacy.Version, legacy.ReservationExpiresAtUtc));
        AssertProblem(await hosts.ActAsync(shop, trade.OrderId, "confirm"), HttpStatusCode.Conflict, "reservation_missing");
        await InventoryReconciliationScript.AssertCleanAsync(hosts.Database, output);

        AssertOk(await hosts.ActAsync(shop, trade.OrderId, "cancel"));
        Assert.Equal(["opening_stock 5/0", "reserved 0/2", "released 0/-2"], await hosts.LedgerAsync(shop, trade.ProductId));
    }

    /// <summary>Ownership across both hosts, and nothing about customers in what the shop sees of its stock.</summary>
    [Fact]
    public async Task OrdersAndStock_AreOnlyReachedByTheirOwners_AndTheStockHistoryNamesNoCustomer()
    {
        var (shop, otherShop) = (await hosts.NewShopAsync(), await hosts.NewShopAsync());
        var product = await hosts.NewProductAsync(shop, 5);
        var (customer, stranger) = (await hosts.NewCustomerAsync(), await hosts.NewCustomerAsync());
        AssertOk(await hosts.AddToCartAsync(customer, product, 2));
        var created = await hosts.CheckoutAsync(customer, "mine");
        var order = created.Body.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await hosts.OrderAsync(stranger, order)).Status);
        AssertProblem(await hosts.CancelAsync(stranger, order, "k"), HttpStatusCode.NotFound, "order_not_found");
        // A key is the customer's own: the same key of someone else finds nothing.
        AssertProblem(await hosts.CheckoutAsync(stranger, "mine"), HttpStatusCode.Conflict, "cart_not_found");
        var foreign = otherShop with { Id = shop.Id };
        AssertProblem(await hosts.ActAsync(foreign, order, "confirm", "\"o1\""), HttpStatusCode.NotFound, "shop_not_found");
        AssertProblem(await hosts.ActAsync(otherShop, order, "confirm", "\"o1\""), HttpStatusCode.NotFound, "order_not_found");
        AssertProblem(await hosts.StockAsync(foreign, product, "receipts", new { quantity = 5 }), HttpStatusCode.NotFound, "shop_not_found");
        AssertProblem(await hosts.StockAsync(otherShop, product, "receipts", new { quantity = 5 }), HttpStatusCode.NotFound, "product_not_found");
        Assert.Equal(HttpStatusCode.Forbidden, (await RequestAsync(hosts.Staff.Client, HttpMethod.Get, StockUrl(shop, product, admin: true), shop.Partner)).Status);

        // Each host refuses the other's tokens.
        foreach (var url in new[] { StockUrl(shop, product), StockUrl(shop, product, admin: true), OrderUrl(shop, order), OrderUrl(shop, order, admin: true) })
            Assert.Equal(HttpStatusCode.Unauthorized, (await RequestAsync(hosts.Staff.Client, HttpMethod.Get, url, customer.Token)).Status);
        foreach (var token in new[] { shop.Admin, shop.Partner })
            Assert.Equal(HttpStatusCode.Unauthorized, (await RequestAsync(hosts.Customers, HttpMethod.Get, $"/api/v1/orders/{order}", token)).Status);

        Assert.Equal((5, 2), await hosts.BalanceAsync(shop, product));
        foreach (var admin in new[] { false, true })
        {
            var history = AssertOk(await RequestAsync(hosts.Staff.Client, HttpMethod.Get, $"{StockUrl(shop, product, admin)}/movements?includeReservations=true", admin ? shop.Admin : shop.Partner)).Body.GetRawText();
            Assert.Contains("\"reserved\"", history, StringComparison.Ordinal);
            foreach (var secret in new[] { customer.Id.ToString(), customer.Address.ToString(), "Asha", "9876543210", "Flat 101", "+9192000" }) Assert.DoesNotContain(secret, history, StringComparison.OrdinalIgnoreCase);
        }
    }

    private async Task AssertCustomerSeesAsync(Person customer, Guid order, OrderStatus status) =>
        Assert.Equal((int)status, AssertOk(await hosts.OrderAsync(customer, order)).Body.GetProperty("status").GetInt32());
}
