using System.Data;
using System.Data.Common;
using System.Globalization;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MySqlConnector;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Stage C4 (28-stage-c-checkout-design.md §8.3): every cart change locks the cart row first. The real cart service and stores, against each other
/// and against checkout, with the Redis lock switched off. The same races over HTTP are in CheckoutApiTests.
/// </summary>
public sealed partial class CheckoutMySqlTests
{
    private static readonly string[] Changes = ["add", "change", "remove", "clear"];

    // ---------------------------------------------------------------- the protocol

    /// <summary>The statements of the transaction itself: nothing about lines before the cart row is locked.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("add", "lock carts", "read products", "read cart_items", "insert cart_items", "update carts")]
    [InlineData("increase", "lock carts", "read products", "read cart_items", "update cart_items", "update carts")]
    [InlineData("change", "lock carts", "read cart_items", "read products", "read cart_items", "update cart_items")]
    [InlineData("accept", "lock carts", "read cart_items", "read products", "read cart_items", "update cart_items")]
    [InlineData("remove", "lock carts", "read cart_items", "read cart_items", "delete cart_items", "update carts")]
    [InlineData("clear", "lock carts", "read cart_items", "delete cart_items", "update carts")]
    [InlineData("first add", "lock carts", "read products", "insert carts", "lock carts", "read cart_items", "insert cart_items", "update carts")]
    public async Task EveryChange_LocksTheCartRowFirst_InAReadCommittedTransaction(string change, params string[] expected)
    {
        var products = await NewProductsAsync(10, 10);
        var buyer = await NewBuyerAsync((products[0], 2));
        var line = await LineAsync(buyer);
        if (change == "first add") await RemoveCartAsync(buyer);
        if (change == "accept") await SetPriceAsync(products[0], 120);
        await using var host = NewHost();
        var sent = new List<string>();
        host.Executing = command =>
        {
            if (command.Transaction is not null) sent.AddRange(command.CommandText.Split(';').Select(Summary).OfType<string>());
            return Task.CompletedTask;
        };
        Assert.Equal("done", await ChangeAsync(host, buyer, change, line, change == "increase" ? products[0] : products[1]));
        output.WriteLine(string.Join(" > ", sent));
        // EF chooses the order of the statements of the last save.
        var last = expected.Reverse().TakeWhile(step => !step.StartsWith("read", StringComparison.Ordinal)).Count();
        Assert.Equal(expected[..^last], sent.SkipLast(last));
        Assert.Equal(expected[^last..].Order(), sent.TakeLast(last).Order());
        Assert.Equal(IsolationLevel.ReadCommitted, Assert.Single(host.Attempts).Isolation);
        Assert.Equal(0, host.RedisHeld);

        static string? Summary(string sql)
        {
            var reads = sql.TrimEnd().EndsWith("FOR UPDATE", StringComparison.Ordinal) ? "lock" : "read";
            foreach (var (start, name) in new[] { ("INSERT INTO `", "insert"), ("UPDATE `", "update"), ("DELETE FROM `", "delete"), ("FROM `", reads) })
                if (sql.IndexOf(start, StringComparison.Ordinal) is >= 0 and var at) return $"{name} {sql[(at + start.Length)..].Split('`')[0]}";
            return null;
        }
    }

    /// <summary>The registry refuses, before anything is sent, every step that is not covered by the cart lock of the running transaction.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task TheCartStore_SendsNothing_WithoutTheCartLock()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 1));
        var line = await LineAsync(buyer);
        var sent = new SentStatements();
        await using var db = new DharmaDbContext(new DbContextOptionsBuilder<DharmaDbContext>()
            .UseMySql(fixture.Database.ConnectionString, ServerVersion.AutoDetect(fixture.Database.ConnectionString)).AddInterceptors(sent).Options);
        using var locks = new TransactionLockRegistry(db);
        var store = new EfCartChangeStore(db, locks);
        var data = new CartProductData(product, fixture.Shop, "Shop", "Diya", null, 100m, "INR", true);
        var onLines = new Func<Task>[]
        {
            () => store.GetItemProductIdAsync(line, default), () => store.AddOrIncreaseItemAsync(data, 1, default), () => store.UpdateItemAsync(line, 3, default), () => store.AcceptPriceAsync(line, 3m, default),
            () => store.RemoveItemAsync(line, default), () => store.ClearItemsAsync(default)
        };
        var onCart = new Func<Task>[] { () => store.LockCartAsync(buyer.Id, default), () => store.CreateCartAsync(buyer.Id, fixture.Shop, "INR", default) };

        await RefusedStepsAsync(onCart, "READ COMMITTED");
        await RefusedStepsAsync(onLines, "must be locked");
        await using (await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead)) await RefusedStepsAsync(onCart, "READ COMMITTED");
        await using (await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            await RefusedStepsAsync(onLines, "must be locked");
            Assert.Null(await store.LockCartAsync(Guid.NewGuid(), default)); // a missing cart locks nothing
            await RefusedStepsAsync(onLines, "must be locked");
            Assert.NotNull(await store.LockCartAsync(buyer.Id, default));
            await RefusedStepsAsync(onCart, "Wrong lock order");
        }
        // The lock ended with its transaction.
        await RefusedStepsAsync(onLines, "only inside the caller's transaction");
        await using (await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            await RefusedStepsAsync(onLines, "must be locked");
            await RefusedStepsAsync(onCart, "must not be loaded");
        }
        db.ChangeTracker.Clear();
        // A shop before the cart would contradict the order of checkout.
        await using (await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            locks.BeforeShopLock(fixture.Shop);
            locks.ShopLocked(fixture.Shop);
            await RefusedStepsAsync(onCart, "Wrong lock order");
        }
        Assert.False(db.ChangeTracker.HasChanges());
        Assert.Equal($"{product}:1", await CartAsync(buyer));

        async Task RefusedStepsAsync(Func<Task>[] steps, string message)
        {
            foreach (var step in steps)
            {
                var before = sent.Count;
                Assert.Contains(message, (await Assert.ThrowsAsync<InvalidOperationException>(step)).Message, StringComparison.Ordinal);
                Assert.Equal(before, sent.Count);
            }
        }
    }

    // ---------------------------------------------------------------- two changes

    /// <summary>The second change waits for the first, and decides on the cart that the first has left.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("add", "add", "done", 10)]
    [InlineData("add", "change", "done", 7)]
    [InlineData("change", "add", "done", 11)]
    [InlineData("change", "change", "done", 7)]
    [InlineData("change", "clear", "done", 0)]
    [InlineData("remove", "add", "done", 4)]
    [InlineData("remove", "change", "cart_item_not_found", 0)]
    [InlineData("remove", "remove", "cart_item_not_found", 0)]
    [InlineData("clear", "change", "cart_item_not_found", 0)]
    [InlineData("clear", "clear", "done", 0)]
    public async Task TwoChangesOfOneCart_RunOneAfterTheOther(string first, string second, string outcome, int units)
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 2));
        var line = await LineAsync(buyer);
        await using var one = NewHost();
        await using var two = NewHost();
        Task<string>? waiting = null;
        one.Committing = async (_, _) =>
        {
            waiting = ChangeAsync(two, buyer, second, line, product);
            await WaitForLockWaitAsync("carts");
            Assert.False(waiting.IsCompleted);
        };
        Assert.Equal("done", await ChangeAsync(one, buyer, first, line, product));
        Assert.Equal(outcome, await waiting!);
        Assert.Single(two.Attempts);
        Assert.Equal(units == 0 ? "" : $"{product}:{units}", await CartAsync(buyer));
    }

    /// <summary>No unit is lost and none is counted twice: what was added is either ordered or still in the cart.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task ManyAddsAndCheckoutsAtOnce_LoseNoUnit()
    {
        var product = (await NewProductsAsync(1000))[0];
        var buyer = await NewBuyerAsync();
        await using var host = NewHost();
        var adds = Enumerable.Range(0, 16).Select(_ => Task.Run(() => ChangeAsync(host, buyer, "add", Guid.Empty, product)));
        var checkouts = Enumerable.Range(0, 6).Select(index => Task.Run(() => OutcomeAsync(host, buyer, $"mixed-{index}")));
        var results = await Task.WhenAll(adds.Concat(checkouts));
        output.WriteLine(string.Join(", ", results));
        Assert.All(results, result => Assert.True(result is "done" or "cart_empty" or "cart_concurrent" or "order_busy" || Guid.TryParse(result, out _), result));
        var orders = results.Count(result => Guid.TryParse(result, out _));
        await AssertOrdersAsync(buyer, orders);
        var ordered = int.Parse(await ReservedAsync(product), CultureInfo.InvariantCulture);
        var left = int.Parse(await ScalarAsync($"SELECT COALESCE(SUM(`Quantity`), 0) FROM `cart_items` WHERE `CartId` = '{buyer.Cart}'"), CultureInfo.InvariantCulture);
        output.WriteLine($"{orders} orders with {ordered} units, {left} left in the cart, {host.Logged(3241).Count + host.Logged(3231).Count} repetitions");
        Assert.Equal(4 * results.Count(result => result == "done"), ordered + left);
    }

    /// <summary>One customer's change is complete but not committed. Another customer changes and orders the same product without waiting.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task CartsOfDifferentCustomers_DoNotWaitForEachOther()
    {
        var product = (await NewProductsAsync(10))[0];
        var (buyer, stranger) = (await NewBuyerAsync((product, 1)), await NewBuyerAsync((product, 1)));
        await using var one = NewHost();
        await using var two = NewHost();
        one.Committing = async (_, _) =>
        {
            foreach (var change in new[] { "add", "change", "remove", "add" })
                Assert.Equal("done", await ChangeAsync(two, stranger, change, await LineAsync(stranger), product).WaitAsync(TimeSpan.FromSeconds(4)));
            await two.CreateAsync(stranger.Id, stranger.Address, "independent").WaitAsync(TimeSpan.FromSeconds(4));
        };
        Assert.Equal("done", await ChangeAsync(one, buyer, "add", Guid.Empty, product));
        Assert.Equal(5, two.Attempts.Count); // none was repeated
        Assert.Equal(($"{product}:5", ""), (await CartAsync(buyer), await CartAsync(stranger)));
    }

    // ---------------------------------------------------------------- a customer without a cart

    [Fact(Timeout = TestLimit)]
    public async Task WithoutACart_OnlyAnAddCreatesOne()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync();
        await RemoveCartAsync(buyer);
        await using var host = NewHost();
        await UnchangedAsync(async () =>
        {
            Assert.Equal("cart_item_not_found", await ChangeAsync(host, buyer, "change", Guid.NewGuid(), product));
            Assert.Equal("cart_item_not_found", await ChangeAsync(host, buyer, "remove", Guid.NewGuid(), product));
            Assert.Equal("done", await ChangeAsync(host, buyer, "clear", Guid.Empty, product));
            Assert.Equal("cart_not_found", await OutcomeAsync(host, buyer, "no-cart"));
        });
        Assert.Equal("done", await ChangeAsync(host, buyer, "add", Guid.Empty, product));
        Assert.Equal($"{product}:4", await CartAsync(buyer));
    }

    /// <summary>Two first products at once. Either the second finds the new cart when it locks, or the unique index refuses its own cart.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoFirstAdds_CreateOneCart_WithBothProducts(bool bothFoundNoCart)
    {
        var products = await NewProductsAsync(10, 10);
        var buyer = await NewBuyerAsync();
        await RemoveCartAsync(buyer);
        await using var one = NewHost();
        await using var two = NewHost();
        Task<string>? other = null;
        if (bothFoundNoCart)
        {
            // The first has found no cart and is about to insert one. Now the second creates it.
            one.Executing = async command =>
            {
                if (other is not null || !command.CommandText.Contains("INSERT INTO `carts`", StringComparison.Ordinal)) return;
                other = ChangeAsync(two, buyer, "add", Guid.Empty, products[1]);
                await other;
            };
        }
        else
        {
            one.Committing = async (_, _) =>
            {
                other = ChangeAsync(two, buyer, "add", Guid.Empty, products[1]);
                await WaitForLockWaitAsync("carts");
            };
        }
        Assert.Equal("done", await ChangeAsync(one, buyer, "add", Guid.Empty, products[0]));
        Assert.Equal("done", await other!);
        Assert.Single(two.Attempts);
        if (bothFoundNoCart)
        {
            Assert.Equal(1062, ShopMigrationKit.MySqlErrorOf(Assert.IsType<DuplicateKeyException>(Assert.Single(one.Logged(3241)).Exception)).Number);
            AssertFreshContexts(one, 2);
        }
        Assert.Equal("1", await ScalarAsync($"SELECT COUNT(*) FROM `carts` WHERE `CustomerId` = '{buyer.Id}'"));
        Assert.Equal($"{products[0]}:4,{products[1]}:4", await CartAsync(buyer));
    }

    /// <summary>Many first products at once, without steering. The inserts also wait for each other at the unique index.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task ManyFirstAdds_CreateOneCart()
    {
        var product = (await NewProductsAsync(10))[0];
        await using var host = NewHost();
        for (var round = 0; round < 5; round++)
        {
            var buyer = await NewBuyerAsync();
            await RemoveCartAsync(buyer);
            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => ChangeAsync(host, buyer, "add", Guid.Empty, product))));
            output.WriteLine(string.Join(", ", results));
            Assert.All(results, result => Assert.True(result is "done" or "cart_concurrent", result));
            Assert.Equal($"{product}:{4 * results.Count(result => result == "done")}", await CartAsync(buyer));
            Assert.Equal("1", await ScalarAsync($"SELECT COUNT(*) FROM `carts` WHERE `CustomerId` = '{buyer.Id}'"));
        }
        output.WriteLine($"repeated: {string.Join(", ", host.Logged(3241).GroupBy(entry => entry.Exception!.GetType().Name).Select(group => $"{group.Count()} {group.Key}"))}");
    }

    /// <summary>The cart is created but not committed. Checkout waits for it and orders its first product.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task ACheckoutDuringTheFirstAdd_OrdersTheNewCart()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync();
        await RemoveCartAsync(buyer);
        await using var adding = NewHost();
        await using var ordering = NewHost();
        Task<OrderCreatedDto>? waiting = null;
        adding.Committing = async (_, _) =>
        {
            waiting = ordering.CreateAsync(buyer.Id, buyer.Address, "first-add");
            await WaitForLockWaitAsync("carts");
        };
        Assert.Equal("done", await ChangeAsync(adding, buyer, "add", Guid.Empty, product));
        await waiting!;
        await AssertOrdersAsync(buyer, 1);
        Assert.Equal(("4", ""), (await ReservedAsync(product), await CartAsync(buyer)));
    }

    // ---------------------------------------------------------------- what is read after the wait

    /// <summary>The product changes while the request waits for the cart. The cart is changed according to the product as it is afterwards.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("add", "`Price` = 120", "done", "100.00", 6)] // stage C7: only the customer changes the price of a line
    [InlineData("change", "`Price` = 120", "done", "100.00", 7)]
    [InlineData("add", "`IsActive` = 0", "product_unavailable", "100.00", 2)]
    [InlineData("change", "`IsActive` = 0", "product_unavailable", "100.00", 2)]
    public async Task AProductChangedDuringTheWait_IsReadAgain(string change, string update, string outcome, string price, int units)
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 2));
        var line = await LineAsync(buyer);
        await using var host = NewHost();
        await using var other = await fixture.Database.OpenAsync();
        await using var transaction = await other.BeginTransactionAsync();
        await ShopMigrationKit.ExecuteAsync(other, transaction, $"SELECT 1 FROM `carts` WHERE `Id` = '{buyer.Cart}' FOR UPDATE");
        var waiting = ChangeAsync(host, buyer, change, line, product);
        await WaitForLockWaitAsync("carts");
        await SqlAsync($"UPDATE `products` SET {update} WHERE `Id` = '{product}'");
        await transaction.CommitAsync();
        Assert.Equal(outcome, await waiting);
        Assert.Equal(price, await ScalarAsync($"SELECT CAST(`UnitPrice` AS CHAR) FROM `cart_items` WHERE `CartId` = '{buyer.Cart}'"));
        Assert.Equal($"{product}:{units}", await CartAsync(buyer));
    }

    // ---------------------------------------------------------------- conflicts and faults

    [Theory(Timeout = TestLimit)]
    [InlineData("add")]
    [InlineData("change")]
    [InlineData("remove")]
    [InlineData("clear")]
    public async Task AfterThreeLockTimeouts_TheCartIsBusy_AndUnchanged(string change)
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 2));
        var line = await LineAsync(buyer);
        await using var host = NewHost();
        await UnchangedAsync(async () =>
        {
            await using var other = await fixture.Database.OpenAsync();
            await using var transaction = await other.BeginTransactionAsync();
            await ShopMigrationKit.ExecuteAsync(other, transaction, $"SELECT 1 FROM `carts` WHERE `Id` = '{buyer.Cart}' FOR UPDATE");
            Assert.Equal("cart_concurrent", await ChangeAsync(host, buyer, change, line, product));
            await transaction.RollbackAsync();
        });
        Assert.Equal(2, host.Logged(3241).Count);
        Assert.Equal(1205, ShopMigrationKit.MySqlErrorOf(Assert.IsType<LockConflictException>(Assert.Single(host.Logged(3242)).Exception)).Number);
        AssertFreshContexts(host, 3);
        Assert.Equal(0, host.RedisHeld);
        Assert.Equal("done", await ChangeAsync(host, buyer, change, line, product));
    }

    /// <summary>A real deadlock: the add holds the cart and needs the product for its foreign key; the other transaction takes them the other way round.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task ADeadlockOfACartChange_IsRepeated_InANewScope()
    {
        var products = await NewProductsAsync(10, 10);
        var buyer = await NewBuyerAsync((products[0], 2));
        await using var host = NewHost();
        await using var other = await fixture.Database.OpenAsync();
        await using var transaction = await other.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        // More changed rows than the add has, so MySQL gives up the add.
        await ShopMigrationKit.ExecuteAsync(other, transaction, "INSERT INTO `product_categories` (`Id`, `Name`, `SortOrder`, `IsActive`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
            "SELECT UUID(), UUID(), 1, 1, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6) FROM information_schema.COLUMNS LIMIT 200");
        await ShopMigrationKit.ExecuteAsync(other, transaction, $"SELECT 1 FROM `products` WHERE `Id` = '{products[1]}' FOR UPDATE");
        var adding = ChangeAsync(host, buyer, "add", Guid.Empty, products[1]);
        await WaitForLockWaitAsync("products");
        await ShopMigrationKit.ExecuteAsync(other, transaction, $"SELECT 1 FROM `carts` WHERE `Id` = '{buyer.Cart}' FOR UPDATE");
        await transaction.RollbackAsync();
        Assert.Equal("done", await adding);
        var error = ShopMigrationKit.MySqlErrorOf(Assert.IsType<LockConflictException>(Assert.Single(host.Logged(3241)).Exception));
        output.WriteLine($"{error.Number} {error.Message}");
        Assert.Equal(1213, error.Number);
        AssertFreshContexts(host, 2);
        Assert.Equal($"{products[0]}:2,{products[1]}:4", await CartAsync(buyer));
    }

    /// <summary>One statement fails inside MySQL, also after others of the same change. Nothing of the change remains, and it is not repeated.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("add", "cart_items", "AFTER INSERT", "TRUE")]
    [InlineData("add", "carts", "AFTER UPDATE", "TRUE")]
    [InlineData("first add", "carts", "AFTER INSERT", "TRUE")]
    [InlineData("first add", "cart_items", "AFTER INSERT", "TRUE")]
    [InlineData("change", "cart_items", "AFTER UPDATE", "TRUE")]
    [InlineData("remove", "cart_items", "AFTER DELETE", "TRUE")]
    [InlineData("clear", "cart_items", "AFTER DELETE", "(SELECT COUNT(*) FROM `cart_items` WHERE `CartId` = OLD.`CartId`) = 0")]
    public async Task AFailedCartChange_LeavesTheCartAsItWas(string change, string table, string moment, string condition)
    {
        var products = await NewProductsAsync(10, 10, 10);
        var buyer = await NewBuyerAsync((products[0], 1), (products[1], 2));
        var line = await LineAsync(buyer);
        if (change == "first add") await RemoveCartAsync(buyer);
        await using var host = NewHost();
        await SqlAsync($"CREATE TRIGGER `c4_fault` {moment} ON `{table}` FOR EACH ROW BEGIN IF {condition} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'deliberate fault'; END IF; END");
        try
        {
            await UnchangedAsync(async () =>
            {
                var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => ChangeAsync(host, buyer, change, line, products[2])));
                Assert.Equal((1644, "deliberate fault"), (error.Number, error.Message));
            });
        }
        finally { await SqlAsync("DROP TRIGGER `c4_fault`"); }
        Assert.Single(host.Attempts);
        Assert.Equal(0, host.RedisHeld);
        Assert.Equal("done", await ChangeAsync(host, buyer, change, line, products[2]));
    }

    [Theory(Timeout = TestLimit)]
    [InlineData("add", "INSERT INTO `cart_items`")]
    [InlineData("change", "UPDATE `cart_items`")]
    [InlineData("clear", "DELETE FROM `cart_items`")]
    public async Task AConnectionLostDuringACartChange_LeavesTheCartAsItWas(string change, string statement)
    {
        var products = await NewProductsAsync(10, 10);
        var buyer = await NewBuyerAsync((products[0], 1));
        var line = await LineAsync(buyer);
        await using var host = NewHost();
        host.Executing = command => command.CommandText.Contains(statement, StringComparison.Ordinal) ? KillAsync((MySqlConnection)command.Connection!) : Task.CompletedTask;
        await UnchangedAsync(async () =>
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => ChangeAsync(host, buyer, change, line, products[1]));
            output.WriteLine($"{error.GetType().Name}: {error.Message}");
        });
        host.Executing = null;
        Assert.Single(host.Attempts);
        Assert.Equal("done", await ChangeAsync(host, buyer, change, line, products[1]));
    }

    /// <summary>The commit is not confirmed. Repeating an add that was saved would add the product twice, so nothing is repeated.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnconfirmedCartChange_IsNeverRepeated(bool saved)
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 1));
        await using var host = NewHost();
        if (saved) host.Committed = _ => throw new IOException("The confirmation was lost.");
        else host.Committing = (connection, _) => KillAsync((MySqlConnection)connection);
        await Assert.ThrowsAsync<CommitOutcomeUnknownException>(() => ChangeAsync(host, buyer, "add", Guid.Empty, product));
        Assert.Single(host.Attempts);
        Assert.Equal($"{product}:{(saved ? 5 : 1)}", await CartAsync(buyer));
    }

    /// <summary>Existing behaviour: while Redis refuses the lock, the database is not asked for a change at all.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task ARefusedRedisLock_ChangesNothing()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 2));
        var line = await LineAsync(buyer);
        await using var host = NewHost();
        host.RedisRefuses = true;
        await UnchangedAsync(async () =>
        {
            foreach (var change in Changes) Assert.Equal("cart_concurrent", await ChangeAsync(host, buyer, change, line, product));
        });
        Assert.Empty(host.Attempts);
    }

    /// <summary>
    /// Redis fails while releasing the lock. The customer gets the true result: a saved change as saved, a refusal as refused, an unconfirmed
    /// commit as unconfirmed. An error for a saved add would lead to a second one.
    /// </summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("add", 6)]
    [InlineData("change", 7)]
    [InlineData("accept", 2)]
    [InlineData("remove", 0)]
    [InlineData("clear", 0)]
    public async Task ARedisLockThatCannotBeReleased_DoesNotReplaceTheAnswer(string change, int quantity)
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 2));
        var line = await LineAsync(buyer);
        if (change == "accept") await SetPriceAsync(product, 120);
        await using var host = NewHost();
        host.RedisReleaseFails = true;
        Assert.Equal("done", await ChangeAsync(host, buyer, change, line, product));
        Assert.Equal(quantity == 0 ? "" : $"{product}:{quantity}", await CartAsync(buyer));
        Assert.Single(host.Attempts);
        Assert.IsType<IOException>(Assert.Single(host.Logged(3243)).Exception);

        Assert.Equal("cart_item_not_found", await ChangeAsync(host, buyer, "remove", Guid.NewGuid(), product));
        host.Committed = _ => throw new InvalidOperationException("The confirmation was lost.");
        await Assert.ThrowsAsync<CommitOutcomeUnknownException>(() => ChangeAsync(host, buyer, "add", Guid.Empty, product));
        Assert.Equal(3, host.Logged(3243).Count);
    }

    /// <summary>The account of the application, with the privileges of the existing script.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task TheRuntimeAccount_CanChangeCarts_WithItsExistingPrivileges()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync();
        await RemoveCartAsync(buyer);
        await using var root = await GrantsScript.OpenRootAsync(new MySqlConnectionStringBuilder(fixture.Database.ConnectionString) { Pooling = false }.ConnectionString);
        await GrantsScript.InstallAsync(root);
        await using var runtime = await ReservationMigrationMySqlTests.RuntimeUser.CreateAsync(root, fixture.Database);
        await runtime.GrantAsync();
        await using var host = new CheckoutHost(fixture.Database, Now, runtime.ConnectionString);
        foreach (var change in new[] { "add", "add", "change", "remove", "add", "clear" })
            Assert.Equal("done", await ChangeAsync(host, buyer, change, await LineAsync(buyer), product));
        Assert.Equal("", await CartAsync(buyer));
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Adds 4, changes to 7, removes or clears. The result is "done" or the code of the refusal.</summary>
    private static async Task<string> ChangeAsync(CheckoutHost host, Buyer buyer, string change, Guid line, Guid product)
    {
        try
        {
            await host.CartAsync(carts => change switch
            {
                "add" or "increase" or "first add" => carts.AddItemAsync(buyer.Id, new AddCartItemRequest(product, 4)),
                "change" => carts.UpdateItemAsync(buyer.Id, line, new UpdateCartItemRequest(7)),
                "remove" => carts.RemoveItemAsync(buyer.Id, line),
                "accept" => carts.AcceptPriceAsync(buyer.Id, line, new AcceptCartPriceRequest(120)),
                _ => carts.ClearAsync(buyer.Id)
            });
            return "done";
        }
        catch (CartException refusal) { return refusal.Code; }
    }

    private static void AssertFreshContexts(CheckoutHost host, int attempts)
    {
        Assert.Equal(attempts, host.Attempts.Count);
        Assert.Equal(attempts, host.Attempts.Select(attempt => attempt.Context).Distinct().Count());
        Assert.All(host.Attempts, attempt => Assert.Equal(IsolationLevel.ReadCommitted, attempt.Isolation));
    }

    private Task RemoveCartAsync(Buyer buyer) => SqlAsync($"DELETE FROM `carts` WHERE `Id` = '{buyer.Cart}'");

    /// <summary>Product and quantity of every line of the customer, by product.</summary>
    private Task<string> CartAsync(Buyer buyer) =>
        ScalarAsync($"SELECT COALESCE(GROUP_CONCAT(i.`ProductId`, ':', i.`Quantity` ORDER BY i.`ProductId`), '') FROM `cart_items` i JOIN `carts` c ON c.`Id` = i.`CartId` WHERE c.`CustomerId` = '{buyer.Id}'");

    /// <summary>The id of one line; for an empty cart an id that does not exist.</summary>
    private async Task<Guid> LineAsync(Buyer buyer) =>
        Guid.Parse(await ScalarAsync($"SELECT COALESCE(MIN(i.`Id`), UUID()) FROM `cart_items` i JOIN `carts` c ON c.`Id` = i.`CartId` WHERE c.`CustomerId` = '{buyer.Id}'"));

    private sealed class SentStatements : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }
}
