using System.Data;
using System.Diagnostics;
using System.Globalization;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Application;
using Dharma.Order.Domain;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Stage C2 (28-stage-c-checkout-design.md §3 to §8): checkout creates the order and reserves its stock in one transaction, or does nothing. The
/// real service and stores on the isolated MySQL server; no API is started. Races are steered by held locks: a test goes on when MySQL reports
/// the wait. After every test the whole database is reconciled.
/// </summary>
public sealed partial class CheckoutMySqlTests(OrderActionFixture fixture, ITestOutputHelper output) : IClassFixture<OrderActionFixture>, IAsyncLifetime
{
    private const int TestLimit = 180_000;
    private const string Server = "d6dc0ba2-f774-11f1-8877-26da3485ed0e";
    private const string InventoryLock = "FROM `inventory_items`";
    private const string OrderLock = "FROM `orders` WHERE `Id`";
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 9, 30, 15, 123, 456, TimeSpan.Zero);
    private static readonly DateTimeOffset Earlier = Now.AddHours(-1);

    private sealed record Buyer(Guid Id, Guid Address, Guid Cart);

    public async Task InitializeAsync() => Assert.Equal(Server, await ScalarAsync("SELECT @@server_uuid"));

    /// <summary>No order of checkout without all its reservations, and no reservation without its order.</summary>
    public async Task DisposeAsync()
    {
        await using var connection = await fixture.Database.OpenAsync();
        var server = await ShopMigrationKit.ScalarAsync(connection, "SELECT @@server_uuid");
        output.WriteLine($"database {fixture.Database.Name} on server {server}");
        Assert.Equal(Server, server);
        Assert.Empty(await ShopMigrationKit.RowsAsync(connection,
            "SELECT o.`Id` FROM `orders` o WHERE o.`OrderNumber` LIKE 'DRM-%' AND (NOT EXISTS (SELECT 1 FROM `order_items` i WHERE i.`OrderId` = o.`Id`) " +
            "OR EXISTS (SELECT 1 FROM `order_items` i LEFT JOIN `inventory_reservations` r ON r.`OrderItemId` = i.`Id` AND r.`OrderId` = i.`OrderId` AND r.`ProductId` = i.`ProductId` " +
            "AND r.`Quantity` = i.`Quantity` WHERE i.`OrderId` = o.`Id` AND r.`OrderItemId` IS NULL) " +
            "OR (SELECT COUNT(*) FROM `order_idempotency_records` k WHERE k.`OrderId` = o.`Id`) <> 1 OR (SELECT COUNT(*) FROM `order_addresses` a WHERE a.`OrderId` = o.`Id`) <> 1 " +
            "OR (o.`Status` = 1 AND o.`ReservationExpiresAtUtc` IS NULL))"));
        Assert.Empty(await ShopMigrationKit.RowsAsync(connection, "SELECT r.`OrderItemId` FROM `inventory_reservations` r LEFT JOIN `orders` o ON o.`Id` = r.`OrderId` WHERE o.`Id` IS NULL"));
        await StockReconciliation.AssertAsync(fixture.Database);
        await StockReconciliation.AssertOrdersAsync(fixture.Database);
    }

    // ---------------------------------------------------------------- success

    [Theory(Timeout = TestLimit)]
    [InlineData(1)]
    [InlineData(4)]
    public async Task ACheckout_CreatesThePendingOrder_ReservesEveryLine_AndEmptiesTheCart(int count)
    {
        var products = await NewProductsAsync(Enumerable.Repeat<int?>(10, count).ToArray());
        var buyer = await NewBuyerAsync(products.Reverse().Select((product, index) => (product, index + 1)).ToArray());
        await using var host = NewHost(Now.AddTicks(7)); // finer than MySQL stores
        var answer = await host.CreateAsync(buyer.Id, buyer.Address, "success");

        var total = 100m * count * (count + 1) / 2;
        Assert.Equal((OrderStatus.Pending, total, 0m, 0m, total, "INR", Now), (answer.Status, answer.Subtotal, answer.DeliveryFee, answer.ServiceCharge, answer.Total, answer.Currency, answer.CreatedAtUtc));
        await using var db = fixture.Database.CreateContext();
        var order = await db.Orders.AsNoTracking().SingleAsync(row => row.CustomerId == buyer.Id);
        Assert.Equal((answer.Id, answer.OrderNumber, fixture.Shop, OrderStatus.Pending, 1L, total), (order.Id, order.OrderNumber, order.ShopId, order.Status, order.Version, order.TotalAmount));
        Assert.Equal((Now, Now), (order.CreatedAtUtc, order.UpdatedAtUtc));
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 9, 30, 15, 123, 456, TimeSpan.Zero), order.ReservationExpiresAtUtc);
        var items = await db.OrderItems.AsNoTracking().Where(row => row.OrderId == order.Id).ToListAsync();
        Assert.Equal(products.Order(), items.Select(item => item.ProductId).Order());
        Assert.Equal("Flat 101", (await db.OrderAddresses.AsNoTracking().SingleAsync(row => row.OrderId == order.Id)).AddressLine1);
        var history = await db.OrderStatusHistory.AsNoTracking().SingleAsync(row => row.OrderId == order.Id);
        Assert.Null(history.FromStatus);
        Assert.Equal((OrderStatus.Pending, "customer", Now), (history.ToStatus, history.Actor, history.CreatedAtUtc));
        var key = await db.OrderIdempotencyRecords.AsNoTracking().SingleAsync(row => row.CustomerId == buyer.Id);
        Assert.Equal(("success", buyer.Address.ToString("N"), order.Id), (key.Key, key.RequestFingerprint, key.OrderId));
        foreach (var item in items)
        {
            var reservation = await db.InventoryReservations.AsNoTracking().SingleAsync(row => row.OrderItemId == item.Id);
            Assert.Equal((order.Id, item.ProductId, item.Quantity, Now), (reservation.OrderId, reservation.ProductId, reservation.Quantity, reservation.CreatedAtUtc));
            var movement = await db.InventoryMovements.AsNoTracking().SingleAsync(row => row.OrderId == order.Id && row.ProductId == item.ProductId);
            Assert.Equal((InventoryMovementType.Reserved, item.Quantity, InventoryActorType.Customer, (Guid?)buyer.Id, Now),
                (movement.Type, movement.ReservedDelta, movement.ActorType, movement.ActorUserId, movement.OccurredAtUtc));
            Assert.Equal(CheckoutHost.CorrelationId, movement.CorrelationId);
            var stock = await db.InventoryItems.AsNoTracking().SingleAsync(row => row.ProductId == item.ProductId);
            Assert.Equal((10, item.Quantity, Earlier), (stock.OnHandQuantity, stock.ReservedQuantity, stock.UpdatedAtUtc)); // open staff forms stay valid
        }
        var cart = await db.Carts.AsNoTracking().SingleAsync(row => row.CustomerId == buyer.Id);
        Assert.Equal((buyer.Cart, (Guid?)null, Now), (cart.Id, cart.ShopId, cart.UpdatedAtUtc));
        Assert.False(await db.CartItems.AnyAsync(row => row.CartId == buyer.Cart));
        Assert.Equal(IsolationLevel.ReadCommitted, Assert.Single(host.Attempts).Isolation);
        Assert.Equal(0, host.RedisHeld);
        Assert.Empty(host.Entries);
    }

    /// <summary>The accepted order of the locks (§4). The key is looked up once the cart is locked.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task TheLocks_AreTakenInTheAcceptedOrder_WhateverTheOrderOfTheCart()
    {
        var products = await NewProductsAsync(10, 10, 10, 10, 10);
        foreach (var lines in new[] { products, products.Reverse().ToArray(), [products[2], products[4], products[0], products[3], products[1]] })
        {
            var buyer = await NewBuyerAsync(lines.Select(product => (product, 1)).ToArray());
            await using var host = NewHost();
            await host.CreateAsync(buyer.Id, buyer.Address, "order-of-locks");
            var steps = host.Statements.Select(Step).Where(step => step.Length > 0).ToArray();
            output.WriteLine(string.Join(" → ", steps));
            Assert.Equal([.. "lock cart|lock lines|find key|lock shop|revalidate|address|insert order|lock order".Split('|'), .. products.Order().Select(product => $"lock stock {product}"), "consume cart"], steps);
            Assert.Equal(4 + products.Length, host.Statements.Count(s => s.Sql.Contains("FOR UPDATE", StringComparison.Ordinal) || s.Sql.Contains("FOR SHARE", StringComparison.Ordinal)));
        }

        static string Step((string Sql, object?[] Values) statement)
        {
            var sql = statement.Sql.TrimEnd();
            bool Reads(string text, string ending = "") => sql.Contains(text, StringComparison.Ordinal) && sql.EndsWith(ending, StringComparison.Ordinal);
            return Reads("FROM `carts` WHERE `CustomerId`", "FOR UPDATE") ? "lock cart"
                : Reads("FROM `cart_items` WHERE `CartId`", "FOR UPDATE") ? "lock lines"
                : Reads("FROM `order_idempotency_records`") ? "find key"
                : Reads("FROM `pooja_shops`", "FOR SHARE") ? "lock shop"
                : Reads("LEFT JOIN `products`") ? "revalidate"
                : Reads("FROM `customer_addresses`") ? "address"
                : Reads("INSERT INTO `orders`") ? "insert order"
                : Reads(OrderLock, "FOR UPDATE") ? "lock order"
                : Reads(InventoryLock, "FOR UPDATE") ? $"lock stock {statement.Values[0]}"
                : Reads("DELETE FROM `cart_items`") ? "consume cart" : "";
        }
    }

    /// <summary>The worker of stage B closes the order exactly at the stored deadline, 24 hours after it was created.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task TheDeadline_IsExactly24Hours_AndTheWorkerReleasesTheStockThen()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 3));
        await using var host = NewHost();
        var order = await host.CreateAsync(buyer.Id, buyer.Address, "deadline");
        foreach (var (moment, reserved) in new[] { (Now.AddHours(24).AddMicroseconds(-1), "3"), (Now.AddHours(24), "0"), (Now.AddHours(25), "0") })
        {
            await using var worker = new ExpiryHost(fixture.Database, moment);
            await worker.RunAsync();
            Assert.Equal(reserved, await ReservedAsync(product));
        }
        Assert.Equal("7", await ScalarAsync($"SELECT `Status` FROM `orders` WHERE `Id` = '{order.Id}'"));
    }

    /// <summary>The new order is invisible and locked until the commit.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task BeforeTheCommit_TheRowsAreLocked_AndTheOrderIsInvisible()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 1));
        await using var host = NewHost();
        var probes = new List<string>();
        host.Committing = async (_, _) =>
        {
            var id = host.Statements.Last(s => s.Sql.Contains(OrderLock, StringComparison.Ordinal)).Values[0];
            probes.Add($"visible {await ScalarAsync($"SELECT COUNT(*) FROM `orders` WHERE `Id` = '{id}'")}");
            foreach (var (table, column, value) in new[] { ("carts", "Id", (object?)buyer.Cart), ("orders", "Id", id), ("inventory_items", "ProductId", product), ("pooja_shops", "Id", fixture.Shop) })
                probes.Add($"{table} {(await Assert.ThrowsAsync<MySqlException>(() => ScalarAsync($"SELECT 1 FROM `{table}` WHERE `{column}` = '{value}' FOR UPDATE NOWAIT"))).Number}");
            probes.Add($"shop shared {await ScalarAsync($"SELECT 1 FROM `pooja_shops` WHERE `Id` = '{fixture.Shop}' FOR SHARE NOWAIT")}");
        };
        await host.CreateAsync(buyer.Id, buyer.Address, "held");
        output.WriteLine(string.Join(", ", probes));
        Assert.Equal(["visible 0", "carts 3572", "orders 3572", "inventory_items 3572", "pooja_shops 3572", "shop shared 1"], probes);
    }

    // ---------------------------------------------------------------- stock refusals

    [Theory(Timeout = TestLimit)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(0, 2)]
    public async Task ShortStock_RefusesTheWholeOrder_NamesTheShortLines_AndChangesNothing(params int[] shortLines)
    {
        var products = await NewProductsAsync(Enumerable.Range(0, 3).Select(index => (int?)(shortLines.Contains(index) ? 4 : 10)).ToArray());
        var buyer = await NewBuyerAsync(products.Select(product => (product, 5)).ToArray());
        await using var host = NewHost();
        await UnchangedAsync(async () =>
        {
            var refusal = await RefusedAsync(host, buyer, "short", "insufficient_stock", 409);
            Assert.Equal(shortLines.Select(index => new OrderCheckoutShortage(products[index], OrderStockRefusal.Insufficient, 5, 4)), refusal.Shortages);
        });
        Assert.Single(host.Attempts);

        // The refusal recorded nothing, so the same key works once the stock is there.
        foreach (var index in shortLines)
            await SqlAsync($"UPDATE `inventory_items` SET `OnHandQuantity` = 10 WHERE `ProductId` = '{products[index]}'",
                $"UPDATE `inventory_movements` SET `OnHandDelta` = 10, `OnHandAfter` = 10 WHERE `ProductId` = '{products[index]}'");
        await host.CreateAsync(buyer.Id, buyer.Address, "short");
        await AssertOrdersAsync(buyer, 1);
    }

    /// <summary>The code differs from too little stock, also if another line is short. Opening stock is never invented.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("alone")]
    [InlineData("among good lines")]
    [InlineData("with a short line")]
    public async Task AProductWithoutInventory_RefusesTheWholeOrder_WithACodeOfItsOwn_AndChangesNothing(string situation)
    {
        var products = situation == "alone" ? await NewProductsAsync([null]) : await NewProductsAsync(situation == "with a short line" ? 1 : 10, null, 10);
        var missing = products[situation == "alone" ? 0 : 1];
        var buyer = await NewBuyerAsync(products.Select(product => (product, 2)).ToArray());
        await using var host = NewHost();
        await UnchangedAsync(async () =>
        {
            var refusal = await RefusedAsync(host, buyer, "unconfigured", "inventory_not_configured", 409);
            Assert.Contains(new OrderCheckoutShortage(missing, OrderStockRefusal.NotConfigured, 2, 0), refusal.Shortages);
            Assert.Equal(situation == "with a short line" ? 2 : 1, refusal.Shortages.Count);
        });
        Assert.Contains(missing.ToString(), Assert.Single(host.Logged(3234)).Message, StringComparison.Ordinal);
        Assert.Equal("0", await ScalarAsync($"SELECT COUNT(*) FROM `inventory_items` WHERE `ProductId` = '{missing}'"));
    }

    // ---------------------------------------------------------------- other refusals

    [Theory(Timeout = TestLimit)]
    [InlineData("no cart", "cart_not_found", 409)]
    [InlineData("empty cart", "cart_empty", 409)]
    [InlineData("inactive product", "product_unavailable", 409)]
    [InlineData("changed price", "cart_price_changed", 409)]
    [InlineData("too many units", "invalid_quantity", 409)]
    [InlineData("another customer's address", "address_not_found", 404)]
    [InlineData("incomplete address", "order_validation", 422)]
    [InlineData("inactive shop", "product_unavailable", 409)]
    public async Task AnInvalidRequest_IsRefused_OnceAndWithoutAChange(string situation, string code, int status)
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = situation == "empty cart" ? await NewBuyerAsync() : await NewBuyerAsync((product, situation == "too many units" ? 1_000_001 : 1));
        if (situation == "no cart") await SqlAsync($"DELETE FROM `carts` WHERE `Id` = '{buyer.Cart}'");
        if (situation == "inactive product") await SqlAsync($"UPDATE `products` SET `IsActive` = 0 WHERE `Id` = '{product}'");
        if (situation == "changed price") await SqlAsync($"UPDATE `products` SET `Price` = 101 WHERE `Id` = '{product}'");
        if (situation == "another customer's address") buyer = buyer with { Address = (await NewBuyerAsync()).Address };
        if (situation == "incomplete address") await SqlAsync($"UPDATE `customer_addresses` SET `PostalCode` = '1' WHERE `Id` = '{buyer.Address}'");
        if (situation == "inactive shop") await SqlAsync($"UPDATE `pooja_shops` SET `IsActive` = 0 WHERE `Id` = '{fixture.Shop}'");
        try
        {
            await using var host = NewHost();
            await UnchangedAsync(() => RefusedAsync(host, buyer, "invalid", code, status));
            Assert.Single(host.Attempts);
            Assert.Empty(host.Entries);
        }
        finally { await SqlAsync($"UPDATE `pooja_shops` SET `IsActive` = 1 WHERE `Id` = '{fixture.Shop}'"); }
    }

    /// <summary>Redis only turns double taps away early. Its failure to release changes nothing.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task TheRedisLock_IsOnlyAnOptimisation()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 1));
        await using var host = NewHost();
        host.RedisRefuses = true;
        await RefusedAsync(host, buyer, "redis", "cart_concurrent", 409);
        Assert.Empty(host.Attempts);
        (host.RedisRefuses, host.RedisReleaseFails) = (false, true);
        Assert.Equal(OrderStatus.Pending, (await host.CreateAsync(buyer.Id, buyer.Address, "redis")).Status);
        Assert.Single(host.Logged(3235));
        await AssertOrdersAsync(buyer, 1);
    }

    // ---------------------------------------------------------------- idempotency

    /// <summary>The answer stays the one that was given, whatever has happened to the order and the cart since.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task TheSameKeyAndAddress_GiveTheOriginalAnswer_AndWriteNothing()
    {
        var products = await NewProductsAsync(10, 10);
        var buyer = await NewBuyerAsync((products[0], 2));
        await using var host = NewHost(Now.AddTicks(3));
        var first = await host.CreateAsync(buyer.Id, buyer.Address, "replay");
        Assert.Equal(first, await host.CreateAsync(buyer.Id, buyer.Address, "replay"));
        // Closed by the worker, the cart filled again, the price changed, and a later request in another process.
        await using (var worker = new ExpiryHost(fixture.Database, Now.AddHours(24))) await worker.RunAsync();
        await AddLineAsync(buyer.Cart, products[1], 1);
        await SqlAsync($"UPDATE `products` SET `Price` = 500 WHERE `Id` = '{products[0]}'");
        await using var later = NewHost(Now.AddHours(30));
        await UnchangedAsync(async () => Assert.Equal(first, await later.CreateAsync(buyer.Id, buyer.Address, "replay")));
        Assert.Equal("7", await ScalarAsync($"SELECT `Status` FROM `orders` WHERE `Id` = '{first.Id}'"));
        Assert.Equal([products[1]], await LinesAsync(buyer));
        await AssertOrdersAsync(buyer, 1);
    }

    [Theory(Timeout = TestLimit)]
    [InlineData("other address", "idempotency_conflict", 409)]
    [InlineData("other case", "idempotency_conflict", 409)]
    [InlineData("trailing space", "idempotency_key_invalid", 422)]
    [InlineData("leading space", "idempotency_key_invalid", 422)]
    [InlineData("comma", "idempotency_key_invalid", 422)]
    [InlineData("251 characters", "idempotency_key_invalid", 422)]
    [InlineData("blank", "idempotency_key_invalid", 422)]
    public async Task AKeyThatIsNotTheSame_IsNeverTreatedAsTheSame(string difference, string code, int status)
    {
        var products = await NewProductsAsync(10, 10);
        var buyer = await NewBuyerAsync((products[0], 1));
        await using var host = NewHost();
        await host.CreateAsync(buyer.Id, buyer.Address, "Key-Abc");
        await AddLineAsync(buyer.Cart, products[1], 1); // so that a new order would be possible
        var key = difference switch
        {
            "other address" => "Key-Abc", "other case" => "key-aBC", "trailing space" => "Key-Abc ", "leading space" => " Key-Abc", "comma" => "Key,Abc", "blank" => " ", _ => new string('k', 251)
        };
        if (difference == "other address") buyer = buyer with { Address = await NewAddressAsync(buyer.Id) };
        await UnchangedAsync(() => RefusedAsync(host, buyer, key, code, status));
    }

    [Fact(Timeout = TestLimit)]
    public async Task AKey_BelongsToItsCustomer_AndMayHave250Characters()
    {
        var product = (await NewProductsAsync(10))[0];
        var (one, two) = (await NewBuyerAsync((product, 1)), await NewBuyerAsync((product, 1)));
        await using var host = NewHost();
        var key = new string('~', 250);
        var (first, second) = (await host.CreateAsync(one.Id, one.Address, key), await host.CreateAsync(two.Id, two.Address, key));
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(first, await host.CreateAsync(one.Id, one.Address, key));
        Assert.Equal("2", await ReservedAsync(product));
    }

    /// <summary>Stored before the characters were restricted and before orders had reservations. Such a key still finds its order, and creates none.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("legacy-key-1")]
    [InlineData("Legacy key, with spaces")]
    [InlineData("cl\u00e9-1")]
    public async Task AKeyStoredEarlier_StillGivesItsOrder(string key)
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 1));
        var legacy = await NewLegacyOrderAsync(buyer, key);
        await using var host = NewHost();
        await UnchangedAsync(async () =>
        {
            var answer = await host.CreateAsync(buyer.Id, buyer.Address, key);
            Assert.Equal((legacy, OrderStatus.Pending, 42m, Earlier), (answer.Id, answer.Status, answer.Total, answer.CreatedAtUtc));
            var valid = OrderCheckoutKey.IsValid(key);
            await RefusedAsync(host, buyer, key.ToUpperInvariant(), valid ? "idempotency_conflict" : "idempotency_key_invalid", valid ? 409 : 422);
            await RefusedAsync(host, buyer with { Address = Guid.NewGuid() }, key, "idempotency_conflict", 409);
        });
    }

    // ---------------------------------------------------------------- races

    /// <summary>The first checkout holds its locks until MySQL reports that the second one waits for the cart.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoCheckoutsOfOneCart_CreateOneOrder(bool sameKey)
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 2));
        await using var first = NewHost();
        await using var second = NewHost();
        Task<OrderCreatedDto>? waiting = null;
        first.Committing = async (_, _) =>
        {
            waiting = second.CreateAsync(buyer.Id, buyer.Address, sameKey ? "one" : "two");
            await WaitForLockWaitAsync("carts");
        };
        var order = await first.CreateAsync(buyer.Id, buyer.Address, "one");
        if (sameKey) Assert.Equal(order, await waiting!);
        else Assert.Equal("cart_empty", (await Assert.ThrowsAsync<CartRevalidationException>(() => waiting!)).Code);
        Assert.Single(second.Attempts);
        await AssertOrdersAsync(buyer, 1);
        Assert.Equal("2", await ReservedAsync(product));
    }

    [Theory(Timeout = TestLimit)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EightCheckoutsOfOneCartAtOnce_CreateOneOrder(bool sameKey)
    {
        var products = await NewProductsAsync(10, 10);
        var buyer = await NewBuyerAsync((products[0], 1), (products[1], 2));
        await using var host = NewHost();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(index => Task.Run(() => OutcomeAsync(host, buyer, sameKey ? "same" : $"key-{index}"))));
        output.WriteLine(string.Join(", ", results));
        var created = results.Where(result => Guid.TryParse(result, out _)).ToArray();
        Assert.Single(created.Distinct());
        Assert.All(results, result => Assert.True(Guid.TryParse(result, out _) || result == (sameKey ? "order_busy" : "cart_empty"), result));
        if (!sameKey) Assert.Single(created);
        await AssertOrdersAsync(buyer, 1);
        Assert.Equal(("1", "2"), (await ReservedAsync(products[0]), await ReservedAsync(products[1])));
    }

    /// <summary>Twelve customers, carts in opposite orders, five units of one product. No deadlock, and never more than there is.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task ManyCustomers_NeverGetMoreThanTheStock_AndDoNotDeadlock()
    {
        var products = await NewProductsAsync(100, 5, 100);
        var buyers = new List<Buyer>();
        for (var index = 0; index < 12; index++) buyers.Add(await NewBuyerAsync((index % 2 == 0 ? products : products.Reverse()).Select(product => (product, 1)).ToArray()));
        await using var host = NewHost();
        var results = await Task.WhenAll(buyers.Select(buyer => Task.Run(() => OutcomeAsync(host, buyer, "many"))));
        output.WriteLine(string.Join(", ", results));
        Assert.Equal(5, results.Count(result => Guid.TryParse(result, out _)));
        Assert.Equal(7, results.Count(result => result == "insufficient_stock"));
        Assert.Equal(("5", "5", "5"), (await ReservedAsync(products[0]), await ReservedAsync(products[1]), await ReservedAsync(products[2])));
        Assert.Empty(host.Logged(3231));
        Assert.Equal(12, host.Attempts.Select(attempt => attempt.Context).Distinct().Count());
    }

    /// <summary>The second checkout waits for the last unit. What it decides on is the balance after the first one has ended.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheLastUnit_GoesToOneOrder(bool firstSucceeds)
    {
        var product = (await NewProductsAsync(1))[0];
        var (one, two) = (await NewBuyerAsync((product, 1)), await NewBuyerAsync((product, 1)));
        await using var first = NewHost();
        await using var second = NewHost();
        using var cancelled = new CancellationTokenSource();
        Task<OrderCreatedDto>? waiting = null;
        // Before the second save: the first checkout holds the stock, but has not saved it.
        first.Executing = async command =>
        {
            if (waiting is not null || !command.CommandText.Contains("DELETE FROM `cart_items`", StringComparison.Ordinal)) return;
            waiting = second.CreateAsync(two.Id, two.Address, "last");
            await WaitForLockWaitAsync("inventory_items");
            if (!firstSucceeds) await cancelled.CancelAsync();
        };
        if (firstSucceeds)
        {
            await first.CreateAsync(one.Id, one.Address, "last", cancelled.Token);
            Assert.Equal("insufficient_stock", (await Assert.ThrowsAsync<OrderCheckoutException>(() => waiting!)).Code);
        }
        else
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.CreateAsync(one.Id, one.Address, "last", cancelled.Token));
            await waiting!;
        }
        await AssertOrdersAsync(one, firstSucceeds ? 1 : 0);
        await AssertOrdersAsync(two, firstSucceeds ? 0 : 1);
        Assert.Equal("1", await ReservedAsync(product));
    }

    /// <summary>
    /// The cart service changes the cart while checkout holds it. It waits, and the order is exactly what was validated. Then it decides on the
    /// emptied cart: a product is added, and a line that was ordered is not found (stage C4).
    /// </summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("add")]
    [InlineData("increase")]
    [InlineData("change")]
    [InlineData("remove")]
    [InlineData("clear")]
    public async Task ACartChangeDuringCheckout_Waits_AndNeverReachesTheOrder(string change)
    {
        var products = await NewProductsAsync(10, 10);
        var buyer = await NewBuyerAsync((products[0], 2));
        var line = Guid.Parse(await ScalarAsync($"SELECT `Id` FROM `cart_items` WHERE `CartId` = '{buyer.Cart}'"));
        await using var host = NewHost();
        await using var changing = NewHost();
        Task<string>? waiting = null;
        host.Committing = async (_, _) =>
        {
            waiting = ChangeAsync(changing, buyer, change, line, change == "add" ? products[1] : products[0]);
            await WaitForLockWaitAsync("carts");
            Assert.False(waiting.IsCompleted);
        };
        var order = await host.CreateAsync(buyer.Id, buyer.Address, "cart-race");
        Assert.Equal(change is "change" or "remove" ? "cart_item_not_found" : "done", await waiting!);
        Assert.Single(changing.Attempts);
        Assert.Equal("2", await ScalarAsync($"SELECT GROUP_CONCAT(`Quantity`) FROM `order_items` WHERE `OrderId` = '{order.Id}'"));
        Assert.Equal(("2", "0"), (await ReservedAsync(products[0]), await ReservedAsync(products[1])));
        Assert.Equal(change switch { "add" => $"{products[1]}:4", "increase" => $"{products[0]}:4", _ => "" }, await CartAsync(buyer));
    }

    /// <summary>The change came first and is not yet committed. Checkout waits and then orders the cart as it is afterwards.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("change")]
    [InlineData("add")]
    [InlineData("remove")]
    public async Task ACartChangeBeforeCheckout_IsPartOfTheOrder(string change)
    {
        var products = await NewProductsAsync(10, 10);
        var buyer = await NewBuyerAsync((products[0], 2));
        await using var other = await fixture.Database.OpenAsync();
        await using var transaction = await other.BeginTransactionAsync();
        await ShopMigrationKit.ExecuteAsync(other, transaction, change switch
        {
            "change" => $"UPDATE `cart_items` SET `Quantity` = 5 WHERE `CartId` = '{buyer.Cart}'",
            "add" => LineSql(buyer.Cart, products[1], 3),
            _ => $"DELETE FROM `cart_items` WHERE `CartId` = '{buyer.Cart}'"
        });
        await using var host = NewHost();
        var waiting = host.CreateAsync(buyer.Id, buyer.Address, "cart-first");
        await WaitForLockWaitAsync("carts", "cart_items");
        await transaction.CommitAsync();
        if (change == "remove")
        {
            Assert.Equal("cart_empty", (await Assert.ThrowsAsync<CartRevalidationException>(() => waiting)).Code);
            return;
        }
        await waiting;
        Assert.Equal(change == "change" ? ("5", "0") : ("2", "3"), (await ReservedAsync(products[0]), await ReservedAsync(products[1])));
        Assert.Empty(await LinesAsync(buyer));
        Assert.Single(host.Attempts);
    }

    /// <summary>Only the lines that were locked are deleted, by their ids. Nothing reads the cart again to find out.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task ExactlyTheLockedLines_AreDeleted()
    {
        var products = await NewProductsAsync(10, 10);
        var (buyer, other) = (await NewBuyerAsync((products[0], 1), (products[1], 1)), await NewBuyerAsync((products[0], 1)));
        var locked = (await RowsAsync($"SELECT `Id` FROM `cart_items` WHERE `CartId` = '{buyer.Cart}'")).Select(row => row[0]).ToArray();
        await using var host = NewHost();
        await host.CreateAsync(buyer.Id, buyer.Address, "exact");
        var statements = host.Statements.Where(s => s.Sql.Contains("`cart_items`", StringComparison.Ordinal)).Select(s => (Sql: s.Sql.ReplaceLineEndings(" "), s.Values)).ToArray();
        Assert.Equal(3, statements.Length); // the lock, the revalidation and the deletion
        Assert.Equal(2, statements[2].Sql.Split("DELETE FROM `cart_items` WHERE `Id` = ").Length - 1);
        Assert.All(locked, id => Assert.Contains(id, statements[2].Values));
        Assert.Empty(await LinesAsync(buyer));
        Assert.Single(await LinesAsync(other));
    }

    /// <summary>The last safeguard: even if the cart were not locked, a line could be ordered only once.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task WithoutTheCartLock_TheSameLinesStillCannotBeOrderedTwice()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 2));
        await using var first = NewHost();
        await using var second = NewHost();
        OrderCreatedDto? order = null;
        second.Executing = async command =>
        {
            if (order is not null) return;
            if (command.CommandText.Contains("FROM `carts` WHERE", StringComparison.Ordinal) || command.CommandText.Contains("FROM `cart_items` WHERE", StringComparison.Ordinal))
                command.CommandText = command.CommandText.Replace("FOR UPDATE", "", StringComparison.Ordinal);
            // The second has read and revalidated the cart. Now the first orders it.
            if (command.CommandText.Contains("INSERT INTO `orders`", StringComparison.Ordinal)) order = await first.CreateAsync(buyer.Id, buyer.Address, "first");
        };
        Assert.Equal("cart_empty", (await Assert.ThrowsAsync<CartRevalidationException>(() => second.CreateAsync(buyer.Id, buyer.Address, "second"))).Code);
        Assert.IsType<ConcurrencyConflictException>(Assert.Single(second.Logged(3231)).Exception);
        await AssertOrdersAsync(buyer, 1);
        Assert.Equal("2", await ReservedAsync(product));
    }

    /// <summary>A deactivation that came first is seen; checkout waits for it.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task AShopDeactivation_ThatCameFirst_RefusesTheOrder()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 1));
        try
        {
            await using var other = await fixture.Database.OpenAsync();
            await using var transaction = await other.BeginTransactionAsync();
            await ShopMigrationKit.ExecuteAsync(other, transaction, $"UPDATE `pooja_shops` SET `IsActive` = 0 WHERE `Id` = '{fixture.Shop}'");
            await using var host = NewHost();
            var waiting = host.CreateAsync(buyer.Id, buyer.Address, "closed");
            await WaitForLockWaitAsync("pooja_shops");
            await transaction.CommitAsync();
            Assert.Equal("product_unavailable", (await Assert.ThrowsAsync<CartRevalidationException>(() => waiting)).Code);
        }
        finally { await SqlAsync($"UPDATE `pooja_shops` SET `IsActive` = 1 WHERE `Id` = '{fixture.Shop}'"); }
        await AssertOrdersAsync(buyer, 0);
    }

    /// <summary>Order lines take a shared lock on their product through the foreign key. A staff edit only delays the order.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task AProductBeingEdited_OnlyDelaysTheOrder()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 1));
        await using var other = await fixture.Database.OpenAsync();
        await using var transaction = await other.BeginTransactionAsync();
        await ShopMigrationKit.ExecuteAsync(other, transaction, $"UPDATE `products` SET `Price` = 120 WHERE `Id` = '{product}'");
        await using var host = NewHost();
        var waiting = host.CreateAsync(buyer.Id, buyer.Address, "edited");
        await WaitForLockWaitAsync("products");
        await transaction.CommitAsync();
        Assert.Equal(100m, (await waiting).Total); // the committed price when the cart was checked
        Assert.Single(host.Attempts);
    }

    // ---------------------------------------------------------------- conflicts that are repeated

    /// <summary>A real deadlock over two inventory records. MySQL ends the checkout's transaction; a new one succeeds with the same key.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task ADeadlock_IsRepeated_InANewScope_WithTheSameKey()
    {
        var products = await NewProductsAsync(10, 10);
        var buyer = await NewBuyerAsync((products[0], 1), (products[1], 1));
        await using var host = NewHost();
        await using var other = await fixture.Database.OpenAsync();
        await using var transaction = await other.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        // More changed rows than the checkout has, so MySQL gives up the checkout.
        await ShopMigrationKit.ExecuteAsync(other, transaction, "INSERT INTO `product_categories` (`Id`, `Name`, `SortOrder`, `IsActive`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
            "SELECT UUID(), UUID(), 1, 1, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6) FROM information_schema.COLUMNS LIMIT 200");
        await ShopMigrationKit.ExecuteAsync(other, transaction, $"UPDATE `inventory_items` SET `OnHandQuantity` = 11 WHERE `ProductId` = '{products[1]}'");
        var checkout = host.CreateAsync(buyer.Id, buyer.Address, "deadlock");
        await WaitForLockWaitAsync("inventory_items");
        await ShopMigrationKit.ExecuteAsync(other, transaction, $"UPDATE `inventory_items` SET `OnHandQuantity` = 11 WHERE `ProductId` = '{products[0]}'");
        await transaction.RollbackAsync();
        var order = await checkout;

        var error = ShopMigrationKit.MySqlErrorOf(Assert.IsType<LockConflictException>(Assert.Single(host.Logged(3231)).Exception));
        output.WriteLine($"{error.Number} {error.Message}");
        Assert.Equal(1213, error.Number);
        AssertFreshAttempts(host, 2, "deadlock");
        Assert.Equal(order, await host.CreateAsync(buyer.Id, buyer.Address, "deadlock"));
        await AssertOrdersAsync(buyer, 1);
        Assert.Equal(("1", "1"), (await ReservedAsync(products[0]), await ReservedAsync(products[1])));
    }

    /// <summary>A lock that is never released: three attempts, then an answer that tells the client to repeat. The same key succeeds afterwards.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("carts")]
    [InlineData("inventory_items")]
    public async Task AfterThreeLockTimeouts_TheOrderIsBusy_NothingChanged_AndTheKeyStaysUsable(string table)
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 1));
        await using var host = NewHost();
        await UnchangedAsync(async () =>
        {
            await using var other = await fixture.Database.OpenAsync();
            await using var transaction = await other.BeginTransactionAsync();
            await ShopMigrationKit.ExecuteAsync(other, transaction, $"SELECT 1 FROM `{table}` WHERE {(table == "carts" ? $"`Id` = '{buyer.Cart}'" : $"`ProductId` = '{product}'")} FOR UPDATE");
            var refusal = await RefusedAsync(host, buyer, "busy", "order_busy", 409);
            Assert.Contains("same Idempotency-Key", refusal.Message, StringComparison.Ordinal);
            await transaction.RollbackAsync();
        });
        Assert.Equal(2, host.Logged(3231).Count);
        Assert.Equal(1205, ShopMigrationKit.MySqlErrorOf(Assert.Single(host.Logged(3233)).Exception!).Number);
        Assert.Equal(3, host.Attempts.Select(attempt => attempt.Context).Distinct().Count());
        if (table == "inventory_items") AssertFreshAttempts(host, 3, "busy");
        await host.CreateAsync(buyer.Id, buyer.Address, "busy");
        await AssertOrdersAsync(buyer, 1);
    }

    /// <summary>Someone who ignored the cart lock has saved the same key. The unique index refuses ours, and the next attempt finds theirs.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task ADuplicateKey_IsRepeated_AndFindsTheOtherOrder()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 1));
        await using var host = NewHost();
        Guid theirs = default;
        host.Executing = async command =>
        {
            if (theirs == default && command.CommandText.Contains("INSERT INTO `orders`", StringComparison.Ordinal)) theirs = await NewLegacyOrderAsync(buyer, "duplicate");
        };
        var answer = await host.CreateAsync(buyer.Id, buyer.Address, "duplicate");
        Assert.Equal((theirs, 42m), (answer.Id, answer.Total));
        Assert.IsType<DuplicateKeyException>(Assert.Single(host.Logged(3231)).Exception);
        AssertFreshAttempts(host, 2, "duplicate");
        Assert.Equal("0", await ReservedAsync(product));
        Assert.Single(await LinesAsync(buyer));
    }

    // ---------------------------------------------------------------- unconfirmed commits

    /// <summary>The server saved the order and the confirmation was lost, or the connection was cut before the commit arrived.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnconfirmedCommit_IsSettledByTheNextAttempt_WithOneOrder(bool saved)
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 3));
        await using var host = NewHost();
        if (saved) host.Committed = number => { if (number == 1) throw new IOException("The confirmation was lost."); };
        else host.Committing = (connection, number) => number == 1 ? KillAsync((MySqlConnection)connection) : Task.CompletedTask;
        var answer = await host.CreateAsync(buyer.Id, buyer.Address, "unconfirmed");
        var first = Guid.Parse((string)host.Statements.First(s => s.Sql.Contains(OrderLock, StringComparison.Ordinal)).Values[0]!);
        Assert.Equal(saved, answer.Id == first); // the original order, or a new one after the first was rolled back
        Assert.Equal((Now, OrderStatus.Pending, 300m), (answer.CreatedAtUtc, answer.Status, answer.Total));
        Assert.IsType<CommitOutcomeUnknownException>(Assert.Single(host.Logged(3231)).Exception);
        AssertFreshAttempts(host, 2, "unconfirmed");
        await AssertOrdersAsync(buyer, 1);
        Assert.Equal("3", await ReservedAsync(product));
        Assert.Equal(answer, await host.CreateAsync(buyer.Id, buyer.Address, "unconfirmed"));
    }

    /// <summary>No attempt could settle it. The client is told so, and its repetition gets the one order.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("every confirmation is lost", true, 3)]
    [InlineData("saved, then the server is gone", true, 1)]
    [InlineData("cut, then the server is gone", false, 1)]
    public async Task AnOutcomeThatStaysUnknown_IsReportedAsUnknown_AndTheRepetitionSettlesIt(string situation, bool saved, int lookups)
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 3));
        await using var host = NewHost();
        if (saved) host.Committed = _ => { host.ConnectionsFail = lookups == 1; throw new IOException("The confirmation was lost."); };
        else host.Committing = async (connection, _) => { await KillAsync((MySqlConnection)connection); host.ConnectionsFail = true; };
        var refusal = await RefusedAsync(host, buyer, "unknown", "order_outcome_unknown", 503);
        output.WriteLine($"{situation}: {refusal.Message}");
        Assert.Contains("same Idempotency-Key", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(2, host.Logged(3231).Count);
        Assert.Single(host.Logged(3232));
        Assert.Equal(lookups, host.KeysLookedUp.Length);
        await AssertOrdersAsync(buyer, saved ? 1 : 0);

        (host.Committed, host.Committing, host.ConnectionsFail) = (null, null, false);
        await host.CreateAsync(buyer.Id, buyer.Address, "unknown");
        await AssertOrdersAsync(buyer, 1);
        Assert.Equal("3", await ReservedAsync(product));
    }

    /// <summary>The commit never arrived, and somebody else took the units. The lookup has settled the first attempt, so the refusal is conclusive.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task ARefusalAfterTheLookup_IsConclusive()
    {
        var product = (await NewProductsAsync(3))[0];
        var (buyer, quicker) = (await NewBuyerAsync((product, 3)), await NewBuyerAsync((product, 3)));
        await using var host = NewHost();
        await using var others = NewHost();
        host.Committing = async (connection, _) =>
        {
            await KillAsync((MySqlConnection)connection);
            await others.CreateAsync(quicker.Id, quicker.Address, "quicker");
        };
        await RefusedAsync(host, buyer, "late", "insufficient_stock", 409);
        Assert.Equal(2, host.Attempts.Count);
        await AssertOrdersAsync(buyer, 0);
        await AssertOrdersAsync(quicker, 1);
    }

    /// <summary>The caller gave up. Before the commit nothing is saved; during it the order is complete.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACancelledRequest_LeavesNothingOrEverything(bool duringTheCommit)
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 1));
        await using var host = NewHost();
        using var cancelled = new CancellationTokenSource();
        if (duringTheCommit)
        {
            host.Committing = (_, _) => cancelled.CancelAsync();
            await host.CreateAsync(buyer.Id, buyer.Address, "cancelled", cancelled.Token);
            await AssertOrdersAsync(buyer, 1);
            return;
        }
        host.Executing = command => command.CommandText.Contains(InventoryLock, StringComparison.Ordinal) ? cancelled.CancelAsync() : Task.CompletedTask;
        await UnchangedAsync(() => Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.CreateAsync(buyer.Id, buyer.Address, "cancelled", cancelled.Token)));
        Assert.Single(host.Attempts);
    }

    // ---------------------------------------------------------------- deliberate faults

    /// <summary>One statement fails inside MySQL. Whatever was saved before it goes too, and the same key succeeds without the fault.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("orders", "AFTER INSERT", "TRUE")]
    [InlineData("order_items", "AFTER INSERT", "(SELECT COUNT(*) FROM `order_items` WHERE `OrderId` = NEW.`OrderId`) = 2")]
    [InlineData("order_addresses", "AFTER INSERT", "TRUE")]
    [InlineData("order_status_history", "AFTER INSERT", "TRUE")]
    [InlineData("order_idempotency_records", "AFTER INSERT", "TRUE")]
    [InlineData("inventory_reservations", "AFTER INSERT", "(SELECT COUNT(*) FROM `inventory_reservations` WHERE `OrderId` = NEW.`OrderId`) = 2")]
    [InlineData("inventory_movements", "AFTER INSERT", "(SELECT COUNT(*) FROM `inventory_movements` WHERE `OrderId` = NEW.`OrderId`) = 2")]
    [InlineData("inventory_items", "AFTER UPDATE", "TRUE")]
    [InlineData("cart_items", "AFTER DELETE", "(SELECT COUNT(*) FROM `cart_items` WHERE `CartId` = OLD.`CartId`) = 0")]
    [InlineData("carts", "AFTER UPDATE", "TRUE")]
    public async Task AFailedStatement_LeavesNothingBehind(string table, string moment, string condition)
    {
        var products = await NewProductsAsync(10, 10);
        var buyer = await NewBuyerAsync((products[0], 1), (products[1], 2));
        await using var host = NewHost();
        await SqlAsync($"CREATE TRIGGER `c2_fault` {moment} ON `{table}` FOR EACH ROW BEGIN IF {condition} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'deliberate fault'; END IF; END");
        try
        {
            await UnchangedAsync(async () =>
            {
                var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => host.CreateAsync(buyer.Id, buyer.Address, "fault")));
                Assert.Equal((1644, "deliberate fault"), (error.Number, error.Message));
            });
        }
        finally { await SqlAsync("DROP TRIGGER `c2_fault`"); }
        Assert.Single(host.Attempts); // not a conflict, so it is not repeated
        await host.CreateAsync(buyer.Id, buyer.Address, "fault");
        await AssertOrdersAsync(buyer, 1);
        Assert.Equal(("1", "2"), (await ReservedAsync(products[0]), await ReservedAsync(products[1])));
    }

    /// <summary>The order is saved but not yet committed when the connection is cut.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task AConnectionLostAfterTheFirstSave_LeavesNothingBehind()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 1));
        await using var host = NewHost();
        host.Executing = command => command.CommandText.Contains(InventoryLock, StringComparison.Ordinal) ? KillAsync((MySqlConnection)command.Connection!) : Task.CompletedTask;
        await UnchangedAsync(async () =>
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => host.CreateAsync(buyer.Id, buyer.Address, "cut"));
            output.WriteLine($"{error.GetType().Name}: {error.Message}");
            Assert.IsNotType<OrderCheckoutException>(error);
        });
        host.Executing = null;
        await host.CreateAsync(buyer.Id, buyer.Address, "cut");
        await AssertOrdersAsync(buyer, 1);
    }

    /// <summary>Without the proof that the new row is there and locked, no stock is even looked at.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task AnOrderThatCannotBeReadBack_IsNotRegistered_AndChangesNothing()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 1));
        await using var host = NewHost();
        host.Executing = command =>
        {
            if (command.CommandText.Contains(OrderLock, StringComparison.Ordinal)) command.CommandText = command.CommandText.Replace("FOR UPDATE", "AND FALSE FOR UPDATE", StringComparison.Ordinal);
            return Task.CompletedTask;
        };
        await UnchangedAsync(async () => Assert.Contains("cannot be read back",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => host.CreateAsync(buyer.Id, buyer.Address, "proof"))).Message, StringComparison.Ordinal));
        Assert.DoesNotContain(host.Statements, s => s.Sql.Contains(InventoryLock, StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- the store's own rules

    [Fact(Timeout = TestLimit)]
    public async Task TheStore_RefusesStepsWithoutTheirLocks()
    {
        var product = (await NewProductsAsync(10))[0];
        var (buyer, stranger) = (await NewBuyerAsync((product, 1)), await NewBuyerAsync((product, 1)));
        await using var db = fixture.Database.CreateContext();
        using var locks = new TransactionLockRegistry(db);
        var store = new EfOrderCheckoutStore(db, locks);

        foreach (var step in new Func<Task>[] { () => store.LockCartAsync(buyer.Id, default), () => store.FindCheckoutAsync(buyer.Id, "k", default), () => store.LockShopAsync(fixture.Shop, default) })
            await RefusedStepAsync(step, "READ COMMITTED");
        await using (await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead)) await RefusedStepAsync(() => store.LockCartAsync(buyer.Id, default), "READ COMMITTED");
        LockedCart old;
        await using (await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            await RefusedStepAsync(() => store.InsertOrderAsync(Order(buyer.Id), default), "only from the cart locked");
            old = (await store.LockCartAsync(buyer.Id, default))!;
            await RefusedStepAsync(() => store.LockCartAsync(stranger.Id, default), "Wrong lock order");
            await RefusedStepAsync(() => store.InsertOrderAsync(Order(stranger.Id), default), "only from the cart locked");
            await RefusedStepAsync(() => store.InsertOrderAsync(Order(buyer.Id), default), "its own shop is locked");
            Assert.Throws<InvalidOperationException>(() => store.StageCartConsumed(old with { ItemIds = [Guid.NewGuid()] }, Now));
        }
        await using (await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            Assert.Throws<InvalidOperationException>(() => store.StageCartConsumed(old, Now)); // locked by an earlier transaction
            await RefusedStepAsync(() => store.LockCartAsync(buyer.Id, default), "must not be loaded");
        }
        Assert.Single(await LinesAsync(buyer));

        static async Task RefusedStepAsync(Func<Task> step, string message) =>
            Assert.Contains(message, (await Assert.ThrowsAsync<InvalidOperationException>(step)).Message, StringComparison.Ordinal);
        NewOrder Order(Guid customer) => new(new Dharma.Order.Domain.Order(customer, fixture.Shop, Now, "INR", "customer"), "X", [],
            new OrderAddressSnapshot("a", "b", "c", null, "d", "e", "400601", "IN", null, null), Now, "k", "f");
    }

    /// <summary>The account of the application, with the privileges of the existing script.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task TheRuntimeAccount_CanCheckOut_WithItsExistingPrivileges()
    {
        var products = await NewProductsAsync(10, null);
        var (buyer, refused) = (await NewBuyerAsync((products[0], 1)), await NewBuyerAsync((products[1], 1)));
        await using var root = await GrantsScript.OpenRootAsync(new MySqlConnectionStringBuilder(fixture.Database.ConnectionString) { Pooling = false }.ConnectionString);
        await GrantsScript.InstallAsync(root);
        await using var runtime = await ReservationMigrationMySqlTests.RuntimeUser.CreateAsync(root, fixture.Database);
        await runtime.GrantAsync();
        await using var host = new CheckoutHost(fixture.Database, Now, runtime.ConnectionString);
        var order = await host.CreateAsync(buyer.Id, buyer.Address, "runtime");
        Assert.Equal(order, await host.CreateAsync(buyer.Id, buyer.Address, "runtime"));
        await RefusedAsync(host, refused, "runtime", "inventory_not_configured", 409);
        await AssertOrdersAsync(buyer, 1);
    }

    /// <summary>
    /// The runtime account can read and add checkout keys, and nothing more. It starts with what the previous version of the script granted on this
    /// table, so every statement is seen to work before the script ran and to be refused afterwards. TRUNCATE needs DROP, which it never had.
    /// </summary>
    [Fact(Timeout = TestLimit)]
    public async Task TheRuntimeAccount_CanReadAndAddCheckoutKeys_ButNeverChangeOrRemoveThem()
    {
        const string Table = "order_idempotency_records";
        var proof = new SqlProof("idempotency grants", output);
        var products = await NewProductsAsync(10, 10);
        var (buyer, other) = (await NewBuyerAsync((products[0], 2)), await NewBuyerAsync((products[1], 1)));
        await using (var existing = NewHost()) await existing.CreateAsync(other.Id, other.Address, "existing");

        await using var root = await GrantsScript.OpenRootAsync(new MySqlConnectionStringBuilder(fixture.Database.ConnectionString) { Pooling = false }.ConnectionString);
        await proof.DatabaseAsync(root);
        await GrantsScript.InstallAsync(root);
        await using var runtime = await ReservationMigrationMySqlTests.RuntimeUser.CreateAsync(root, fixture.Database);
        async Task<string[]> GrantsAsync() => (await ShopMigrationKit.RowsAsync(root, $"SHOW GRANTS FOR {runtime.Grantee}")).Select(row => row[0]).ToArray();
        string OnTable(string privileges) => $"GRANT {privileges} ON `{fixture.Database.Name}`.`{Table}` TO `{runtime.Name}`@`%`";
        var ofOther = $"`CustomerId` = '{other.Id}'";
        string[] changes = [$"UPDATE `{Table}` SET `RequestFingerprint` = 'x' WHERE {ofOther}", $"DELETE FROM `{Table}` WHERE {ofOther}"];

        // Before.
        await ReservationWorld.RunAsync(root, $"GRANT SELECT ON `{fixture.Database.Name.Replace("_", "\\_", StringComparison.Ordinal)}`.* TO {runtime.Grantee}");
        await ReservationWorld.RunAsync(root, $"GRANT INSERT, UPDATE, DELETE ON `{fixture.Database.Name}`.`{Table}` TO {runtime.Grantee}");
        Assert.Contains(OnTable("INSERT, UPDATE, DELETE"), await GrantsAsync());
        await using (var before = await runtime.OpenAsync())
        {
            await ReservationWorld.RunAsync(before, "START TRANSACTION");
            foreach (var sql in changes) await proof.AcceptedAsync(before, sql);
            await ReservationWorld.RunAsync(before, "ROLLBACK");
        }

        // After.
        await runtime.GrantAsync();
        var grants = await GrantsAsync();
        foreach (var grant in grants) proof.Note(grant);
        Assert.Equal(OnTable("INSERT"), Assert.Single(grants, grant => grant.Contains($"`{Table}`", StringComparison.Ordinal)));

        // The normal application path adds a key and finds it again.
        await using var host = new CheckoutHost(fixture.Database, Now, runtime.ConnectionString);
        var order = await host.CreateAsync(buyer.Id, buyer.Address, "runtime-key");
        proof.Note($"checkout as {runtime.Name}: order {order.OrderNumber}");
        await using var app = await runtime.OpenAsync();
        Assert.Equal(order.Id.ToString(), await ShopMigrationKit.ScalarAsync(app, $"SELECT `OrderId` FROM `{Table}` WHERE `CustomerId` = '{buyer.Id}' AND `Key` = 'runtime-key'"));
        proof.Note("SELECT: the new key is found");

        await UnchangedAsync(async () =>
        {
            foreach (var sql in (string[])
                     [
                         .. changes, $"UPDATE `{Table}` SET `OrderId` = `OrderId`", $"DELETE FROM `{Table}`", $"TRUNCATE TABLE `{Table}`", $"DROP TABLE `{Table}`",
                         $"REPLACE INTO `{Table}` SELECT * FROM `{Table}`", $"INSERT INTO `{Table}` SELECT * FROM `{Table}` AS `old` ON DUPLICATE KEY UPDATE `RequestFingerprint` = 'x'"
                     ])
                await proof.RefusedAsync(app, sql, MySqlErrors.NoPrivilege, $"command denied to user '{runtime.Name}'@");

            Assert.Equal(order, await host.CreateAsync(buyer.Id, buyer.Address, "runtime-key"));
            proof.Note("same key again: the original answer, and no table changed");
        });
        await AssertOrdersAsync(buyer, 1);
    }

    // ---------------------------------------------------------------- helpers

    private CheckoutHost NewHost(DateTimeOffset? now = null) => new(fixture.Database, now ?? Now);

    private static async Task<string> OutcomeAsync(CheckoutHost host, Buyer buyer, string key)
    {
        try { return (await host.CreateAsync(buyer.Id, buyer.Address, key)).Id.ToString(); }
        catch (OrderCheckoutException refusal) { return refusal.Code; }
        catch (CartRevalidationException refusal) { return refusal.Code; }
    }

    /// <summary>Refused with this code. Cart refusals have a type of their own, which the API answers with 409.</summary>
    private static async Task<OrderCheckoutException> RefusedAsync(CheckoutHost host, Buyer buyer, string key, string code, int status)
    {
        var error = await Record.ExceptionAsync(() => host.CreateAsync(buyer.Id, buyer.Address, key));
        var refusal = error is CartRevalidationException cart ? new OrderCheckoutException(cart.Code, 409, cart.Message) : Assert.IsType<OrderCheckoutException>(error);
        Assert.Equal((code, status), (refusal.Code, refusal.Status));
        return refusal;
    }

    /// <summary>Every attempt had a transaction and a context of its own and looked up the client's key.</summary>
    private static void AssertFreshAttempts(CheckoutHost host, int attempts, string key)
    {
        Assert.Equal(attempts, host.Attempts.Count);
        Assert.Equal(attempts, host.Attempts.Select(attempt => attempt.Context).Distinct().Count());
        Assert.All(host.Attempts, attempt => Assert.Equal(IsolationLevel.ReadCommitted, attempt.Isolation));
        Assert.Equal(Enumerable.Repeat(key, attempts), host.KeysLookedUp);
    }

    /// <summary>Row count and checksum of every table are the same before and after.</summary>
    private async Task UnchangedAsync(Func<Task> action)
    {
        var before = await ChecksumsAsync();
        await action();
        Assert.Equal(before, await ChecksumsAsync());
    }

    private async Task<string[]> ChecksumsAsync()
    {
        await using var connection = await fixture.Database.OpenAsync();
        var tables = (await ShopMigrationKit.RowsAsync(connection, "SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_TYPE = 'BASE TABLE' ORDER BY TABLE_NAME")).Select(row => row[0]).ToArray();
        Assert.True(tables.Length > 20);
        var result = new List<string>();
        foreach (var table in tables)
            result.Add($"{await ShopMigrationKit.ScalarAsync(connection, $"SELECT COUNT(*) FROM `{table}`")} rows, checksum {string.Join(' ', (await ShopMigrationKit.RowsAsync(connection, $"CHECKSUM TABLE `{table}` EXTENDED"))[0])}");
        return [.. result];
    }

    private async Task AssertOrdersAsync(Buyer buyer, int count) =>
        Assert.Equal(count.ToString(CultureInfo.InvariantCulture), await ScalarAsync($"SELECT COUNT(*) FROM `orders` WHERE `CustomerId` = '{buyer.Id}'"));

    private Task<string> ReservedAsync(Guid product) => ScalarAsync($"SELECT `ReservedQuantity` FROM `inventory_items` WHERE `ProductId` = '{product}'");

    private async Task<Guid[]> LinesAsync(Buyer buyer) =>
        (await RowsAsync($"SELECT `ProductId` FROM `cart_items` WHERE `CartId` = '{buyer.Cart}'")).Select(row => Guid.Parse(row[0])).ToArray();

    private Task KillAsync(MySqlConnection connection) => SqlAsync($"KILL {connection.ServerThread}");

    private async Task WaitForLockWaitAsync(params string[] tables)
    {
        await using var connection = await fixture.Database.OpenAsync();
        var names = string.Join(", ", tables.Select(table => $"'{table}'"));
        for (var watch = Stopwatch.StartNew(); watch.Elapsed < TimeSpan.FromSeconds(20); await Task.Delay(10))
            if (await ShopMigrationKit.ScalarAsync(connection, $"SELECT COUNT(*) FROM performance_schema.data_locks WHERE `OBJECT_SCHEMA` = DATABASE() AND `OBJECT_NAME` IN ({names}) AND `LOCK_STATUS` = 'WAITING'") != "0") return;
        throw new TimeoutException($"Nothing waited for a row of {names}.");
    }

    private async Task<string> ScalarAsync(string sql)
    {
        await using var connection = await fixture.Database.OpenAsync();
        return await ShopMigrationKit.ScalarAsync(connection, sql);
    }

    private async Task<List<string[]>> RowsAsync(string sql)
    {
        await using var connection = await fixture.Database.OpenAsync();
        return await ShopMigrationKit.RowsAsync(connection, sql);
    }

    private async Task SqlAsync(params string[] statements)
    {
        await using var connection = await fixture.Database.OpenAsync();
        foreach (var sql in statements) await ReservationWorld.RunAsync(connection, sql);
    }

    /// <summary>A customer with an address and a cart of the fixture's shop.</summary>
    private async Task<Buyer> NewBuyerAsync(params (Guid Product, int Quantity)[] lines)
    {
        var (customer, cart) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var db = fixture.Database.CreateContext())
        {
            db.IdentityUsers.Add(new IdentityUserRecord { Id = customer, PhoneNormalized = $"+{customer:N}"[..16], PhoneLookupHash = customer.ToString("N"), DisplayName = "Buyer", IsActive = true, CreatedAt = Earlier, UpdatedAt = Earlier });
            await db.SaveChangesAsync();
            db.Carts.Add(new CartRecord { Id = cart, CustomerId = customer, ShopId = fixture.Shop, CreatedAtUtc = Earlier, UpdatedAtUtc = Earlier });
            await db.SaveChangesAsync();
        }
        foreach (var (product, quantity) in lines) await AddLineAsync(cart, product, quantity);
        return new Buyer(customer, await NewAddressAsync(customer), cart);
    }

    private async Task<Guid> NewAddressAsync(Guid customer)
    {
        var id = Guid.NewGuid();
        await using var db = fixture.Database.CreateContext();
        db.CustomerAddresses.Add(new CustomerAddressRecord
        {
            Id = id, CustomerId = customer, Label = "Home", ContactName = "Ravi Sharma", ContactPhone = "+919876543210", AddressLine1 = "Flat 101", City = "Thane", State = "Maharashtra", PostalCode = "400601",
            CreatedAtUtc = Earlier, UpdatedAtUtc = Earlier
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static string LineSql(Guid cart, Guid product, int quantity) =>
        "INSERT INTO `cart_items` (`Id`, `CartId`, `ProductId`, `Quantity`, `UnitPrice`, `Currency`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
        $"VALUES ('{Guid.NewGuid()}', '{cart}', '{product}', {quantity}, 100, 'INR', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))";

    /// <summary>With the shop of the cart, which a checkout has removed (stage C7). Without it the cart could not be ordered.</summary>
    private async Task AddLineAsync(Guid cart, Guid product, int quantity)
    {
        await SqlAsync(LineSql(cart, product, quantity));
        await SqlAsync($"UPDATE `carts` SET `ShopId` = '{fixture.Shop}' WHERE `Id` = '{cart}'");
    }

    /// <summary>An order from before stage C: no reservation and no deadline.</summary>
    private async Task<Guid> NewLegacyOrderAsync(Buyer buyer, string key)
    {
        var id = Guid.NewGuid();
        await using var db = fixture.Database.CreateContext();
        db.Orders.Add(new OrderRecord
        {
            Id = id, OrderNumber = $"LEGACY-{id:N}"[..32], CustomerId = buyer.Id, ShopId = fixture.Shop, Status = OrderStatus.Confirmed, Subtotal = 42, TotalAmount = 42, Currency = "INR",
            CreatedAtUtc = Earlier, UpdatedAtUtc = Earlier
        });
        await db.SaveChangesAsync();
        db.OrderIdempotencyRecords.Add(new OrderIdempotencyRecord { Id = Guid.NewGuid(), CustomerId = buyer.Id, Key = key, RequestFingerprint = buyer.Address.ToString("N"), OrderId = id, CreatedAtUtc = Earlier });
        await db.SaveChangesAsync();
        return id;
    }

    /// <summary>Products at 100 each in ascending order of their ids. Null: without inventory.</summary>
    private async Task<Guid[]> NewProductsAsync(params int?[] onHand)
    {
        var ids = onHand.Select(_ => Guid.NewGuid()).Order().ToArray();
        await using var db = fixture.Database.CreateContext();
        var category = await db.ProductCategories.Where(row => row.Name == "Order actions").Select(row => row.Id).SingleAsync();
        db.Products.AddRange(ids.Select(id => new ProductRecord
        {
            Id = id, PoojaShopId = fixture.Shop, CategoryId = category, Name = "Diya", Sku = $"SKU-{id:N}", Price = 100m, Currency = "INR", IsActive = true, IsAvailable = true,
            ApprovalStatus = ProductApprovalStatus.Approved, CreatedAtUtc = Earlier, UpdatedAtUtc = Earlier
        }));
        await db.SaveChangesAsync();
        foreach (var (id, units) in ids.Zip(onHand))
        {
            if (units is not { } count) continue;
            db.InventoryItems.Add(new InventoryItemRecord { ProductId = id, OnHandQuantity = count, Unit = InventoryUnit.Piece, LastMovementNumber = 1, CreatedAtUtc = Earlier, UpdatedAtUtc = Earlier });
            db.InventoryMovements.Add(new InventoryMovementRecord
            {
                Id = Guid.NewGuid(), ProductId = id, ShopId = fixture.Shop, MovementNumber = 1, Type = InventoryMovementType.OpeningStock, OnHandDelta = count, OnHandAfter = count,
                ActorType = InventoryActorType.Admin, ActorUserId = Guid.NewGuid(), RequestKey = "client:opening", RequestLine = 1, RequestFingerprint = "f", CorrelationId = "seed", OccurredAtUtc = Earlier
            });
        }
        await db.SaveChangesAsync();
        return ids;
    }
}
