using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Application;
using Dharma.Order.Domain;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Stage C, step 1 (28-stage-c-checkout-design.md §5.3, T25 and T26): the registry's cart lock and new-order lock, with the real registry,
/// stores, stock service and transaction boundary on the isolated MySQL server. Checkout does not use them yet, so the test plays the part
/// of its store: insert, locking read, register only if a row came back. Deadlocks are real; a test goes on when MySQL reports the wait.
/// </summary>
public sealed class NewOrderLockMySqlTests(OrderActionFixture fixture, ITestOutputHelper output) : IClassFixture<OrderActionFixture>
{
    private const int TestLimit = 120_000;
    private const string Server = "d6dc0ba2-f774-11f1-8877-26da3485ed0e";
    private const string NotLocked = "order must be locked";
    private const string Ended = "server has ended this transaction";
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 9, 30, 15, TimeSpan.Zero);

    // ---------------------------------------------------------------- the cart

    [Fact(Timeout = TestLimit)]
    public async Task ALockedCart_IsHeldInMySqlAndInTheRegistry_OnlyInItsTransaction()
    {
        await using var host = new Host(fixture.Database, output);
        var cart = await NewCartAsync();
        await using var other = await OpenAsync();
        await host.InScopeAsync(async s =>
        {
            await using (await s.BeginAsync())
            {
                Assert.False(s.Registry.HoldsCart(cart));
                await LockCartAsync(s, cart);
                Assert.True(s.Registry.HoldsCart(cart));
                Assert.False(s.Registry.HoldsCart(Guid.NewGuid()));
                Assert.Equal("3572", await ProbeAsync(other, "carts", cart));
                // Another scope at the same time knows nothing of it.
                await host.InScopeAsync(async second =>
                {
                    await using var _ = await second.BeginAsync();
                    Assert.False(second.Registry.HoldsCart(cart));
                });
                // A cart does not replace the later locks.
                Refused(() => s.Registry.BeforeOrderInsert(Guid.NewGuid(), fixture.Shop), "its own shop is locked");
            }
            Refused(() => s.Registry.HoldsCart(cart), "caller's transaction");
            Refused(() => s.Registry.CartLocked(cart), "caller's transaction");
            await using (await s.BeginAsync()) Assert.False(s.Registry.HoldsCart(cart));
            Assert.Equal("row", await ProbeAsync(other, "carts", cart));
        });
    }

    /// <summary>The cart is the first lock. Each claim stands for a lock that the transaction holds already.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("no transaction")]
    [InlineData("cart")]
    [InlineData("shop")]
    [InlineData("order")]
    [InlineData("inventory")]
    public async Task ACartIsRefused_AfterAnyOtherLock(string held)
    {
        await using var host = new Host(fixture.Database, output);
        await host.InScopeAsync(async s =>
        {
            await using var transaction = held == "no transaction" ? null : await s.BeginAsync();
            if (held == "cart") s.Registry.CartLocked(Guid.NewGuid());
            if (held == "shop") Assert.NotNull(await s.Orders.LockShopAsync(fixture.Shop, default));
            if (held == "order") s.Registry.OrderLocked(Guid.NewGuid(), fixture.Shop);
            if (held == "inventory") s.Registry.InventoryLocked(Guid.NewGuid());
            Refused(s.Registry.BeforeCartLock, held == "no transaction" ? "caller's transaction" : "Wrong lock order");
        });
    }

    // ---------------------------------------------------------------- a registered order

    [Fact(Timeout = TestLimit)]
    public async Task ANewOrder_IsRegisteredAfterTheLockingRead_AndItsStockIsReservedInTheSameTransaction()
    {
        await using var host = new Host(fixture.Database, output);
        var (cart, product, order) = (await NewCartAsync(), await NewProductAsync(10), NewOrder.In(fixture.Shop));
        await using var other = await OpenAsync();
        await host.RunAsync(async s =>
        {
            await LockCartAsync(s, cart);
            Assert.NotNull(await s.Orders.LockShopAsync(order.Shop, default));
            s.Registry.BeforeOrderInsert(order.Id, order.Shop);
            Assert.False(s.Registry.HoldsOrder(order.Id)); // an announcement is no lock
            await InsertAsync(s, order, product);
            Assert.False(s.Registry.HoldsOrder(order.Id)); // neither is the save
            Assert.True(await ReadLockedAsync(s, order));
            s.Registry.OrderInserted(order.Id, order.Shop);

            Assert.True(s.Registry.HoldsOrder(order.Id));
            Assert.Equal(order.Shop, s.Registry.RequireOrderWithShop(order.Id));
            Assert.True(s.Registry.HoldsCart(cart));
            Assert.Equal("3572", await ProbeAsync(other, "orders", order.Id));
            Assert.Empty((await s.Stock.ReserveAsync(order.Context, [order.Line(product)], default)).Refused);
        });

        Assert.Equal("row", await ProbeAsync(other, "orders", order.Id));
        Assert.Equal("1", await ScalarAsync($"SELECT COUNT(*) FROM `inventory_reservations` WHERE `OrderId` = '{order.Id}'"));
        Assert.Equal("3", await ScalarAsync($"SELECT `ReservedQuantity` FROM `inventory_items` WHERE `ProductId` = '{product}'"));
        await StockReconciliation.AssertAsync(fixture.Database);
        // The accepted lock order.
        Assert.Equal(["carts", "pooja_shops", "orders", "inventory_items"], host.LockedTables);
    }

    // ---------------------------------------------------------------- T25

    /// <summary>OrderInserted is refused, and afterwards the stock of the order is neither read nor reserved.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("without announcement", "not announced")]
    [InlineData("before the save", "not saved")]
    [InlineData("with another shop", "not announced")]
    [InlineData("saved with another shop", "not saved")]
    [InlineData("in the next transaction", "not announced")]
    [InlineData("in another scope", "not announced")]
    [InlineData("with an inventory record locked", "before inventory records")]
    [InlineData("without a transaction", "READ COMMITTED")]
    public async Task T25_AnUnprovenOrder_IsNotRegistered(string situation, string message)
    {
        await using var host = new Host(fixture.Database, output);
        var (product, order) = (await NewProductAsync(10), NewOrder.In(fixture.Shop));
        await host.InScopeAsync(async s =>
        {
            var transaction = await s.BeginAsync();
            Assert.NotNull(await s.Orders.LockShopAsync(order.Shop, default));
            if (situation != "without announcement") s.Registry.BeforeOrderInsert(order.Id, order.Shop);
            if (situation == "before the save") s.Db.Orders.Add(Record(order));
            else if (situation == "saved with another shop") await InsertAsync(s, order with { Shop = fixture.OtherShop }, product);
            else await InsertAsync(s, order, product);
            var claimed = situation == "with another shop" ? fixture.OtherShop : order.Shop;
            if (claimed != order.Shop) Assert.NotNull(await s.Orders.LockShopAsync(claimed, default));
            if (situation == "with an inventory record locked") s.Registry.InventoryLocked(product);
            if (situation == "in the next transaction")
            {
                // Committed, so that the order exists and stays tracked as saved: only the announcement is missing.
                await transaction.CommitAsync();
                await transaction.DisposeAsync();
                transaction = await s.BeginAsync();
                Assert.NotNull(await s.Orders.LockShopAsync(order.Shop, default));
            }
            if (situation == "without a transaction") await transaction.RollbackAsync();
            if (situation == "in another scope")
                await host.InScopeAsync(async second =>
                {
                    await using var _ = await second.BeginAsync();
                    Assert.NotNull(await second.Orders.LockShopAsync(order.Shop, default));
                    Refused(() => second.Registry.OrderInserted(order.Id, claimed), message);
                    await AssertStockRefusedAsync(second, order, product, NotLocked);
                });
            else Refused(() => s.Registry.OrderInserted(order.Id, claimed), message);

            if (situation != "without a transaction") Assert.False(s.Registry.HoldsOrder(order.Id));
            await AssertStockRefusedAsync(s, order, product, situation == "without a transaction" ? "transaction" : NotLocked);
            await transaction.DisposeAsync();
        });
    }

    /// <summary>A second registration is refused. The first one is true and stays.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task T25_ASecondRegistration_IsRefused_AndTheFirstStays()
    {
        await using var host = new Host(fixture.Database, output);
        var (product, order) = (await NewProductAsync(10), NewOrder.In(fixture.Shop));
        await host.InScopeAsync(async s =>
        {
            await using var _ = await s.BeginAsync();
            await RegisterAsync(s, order, product);
            Refused(() => s.Registry.OrderInserted(order.Id, order.Shop), "registered already");
            Refused(() => s.Registry.BeforeOrderInsert(order.Id, order.Shop), "announced once");
            Assert.True(s.Registry.HoldsOrder(order.Id));
        });
    }

    /// <summary>The save inserts the order, then fails. EF returns to its own savepoint, and the transaction stays open.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task T25_AfterAFailedSave_TheOrderIsGoneAndNotRegistered_AndCanBeInsertedAgain()
    {
        await using var host = new Host(fixture.Database, output);
        var (product, order, earlier) = (await NewProductAsync(10), NewOrder.In(fixture.Shop), NewOrder.In(fixture.Shop));
        var history = Guid.NewGuid();
        await host.RunAsync(s => RegisterAsync(s, earlier, product, history));

        await host.RunAsync(async s =>
        {
            Assert.NotNull(await s.Orders.LockShopAsync(order.Shop, default));
            s.Registry.BeforeOrderInsert(order.Id, order.Shop);
            var failure = await Assert.ThrowsAsync<DbUpdateException>(() => InsertAsync(s, order, product, history));
            var error = Assert.IsType<MySqlException>(failure.InnerException);
            output.WriteLine($"save: {error.Number} {error.Message}");
            Assert.Equal(1062, error.Number);

            Assert.False(await ReadLockedAsync(s, order));
            // Even a store that ignored the empty answer, with a context that claims the save succeeded, registers nothing.
            s.Db.ChangeTracker.Clear();
            s.Db.Attach(Record(order));
            Refused(() => s.Registry.OrderInserted(order.Id, order.Shop), "not announced");
            Assert.False(s.Registry.HoldsOrder(order.Id));
            await AssertStockRefusedAsync(s, order, product, NotLocked);
            Assert.True(s.Registry.HoldsShop(order.Shop)); // the shop's lock outlives the savepoint

            // The announcement went with the row, so the same transaction may begin again.
            s.Db.ChangeTracker.Clear();
            await RegisterAsync(s, order, product);
            Assert.True(s.Registry.HoldsOrder(order.Id));
        });
        Assert.Contains(host.Events, name => name.EndsWith("RollingBackToTransactionSavepoint", StringComparison.Ordinal));
        Assert.Equal("1", await ScalarAsync($"SELECT COUNT(*) FROM `orders` WHERE `Id` = '{order.Id}'"));
    }

    /// <summary>The order was registered rightly and is then taken back. Nothing in the context or in EF's transaction shows it.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task T25_ReturningToASavepointAfterTheRegistration_WithdrawsIt()
    {
        await using var host = new Host(fixture.Database, output);
        var (product, order) = (await NewProductAsync(10), NewOrder.In(fixture.Shop));
        await using var other = await OpenAsync();
        await host.InScopeAsync(async s =>
        {
            await using var transaction = await s.BeginAsync();
            Assert.NotNull(await s.Orders.LockShopAsync(order.Shop, default));
            await transaction.CreateSavepointAsync("before_order");
            await RegisterAsync(s, order, product);
            Assert.True(s.Registry.HoldsOrder(order.Id));
            Assert.Equal("3572", await ProbeAsync(other, "orders", order.Id));
            await transaction.RollbackToSavepointAsync("before_order");

            Assert.Equal(EntityState.Unchanged, s.Db.ChangeTracker.Entries<OrderRecord>().Single().State); // the context still believes in it
            Assert.Equal("no row", await ProbeAsync(other, "orders", order.Id));
            Assert.False(s.Registry.HoldsOrder(order.Id));
            Refused(() => s.Registry.OrderInserted(order.Id, order.Shop), "not announced");
            await AssertStockRefusedAsync(s, order, product, NotLocked);
            Assert.True(s.Registry.HoldsShop(order.Shop));
            await transaction.CommitAsync();
        });
        Assert.Equal("0", await ScalarAsync($"SELECT COUNT(*) FROM `orders` WHERE `Id` = '{order.Id}'"));
    }

    /// <summary>An existing order that was only locked is not affected by a savepoint: MySQL keeps its lock, and the entry stays true.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task T25_ReturningToASavepoint_KeepsTheLockOfAnExistingOrder()
    {
        await using var host = new Host(fixture.Database, output);
        var (product, order) = (await NewProductAsync(10), NewOrder.In(fixture.Shop));
        await host.RunAsync(s => RegisterAsync(s, order, product));
        await using var other = await OpenAsync();
        await host.InScopeAsync(async s =>
        {
            await using var transaction = await s.BeginAsync();
            Assert.NotNull(await s.Orders.LockShopAsync(order.Shop, default));
            await transaction.CreateSavepointAsync("before_order");
            Assert.NotNull(await s.Orders.LockOrderAsync(order.Id, default));
            await transaction.RollbackToSavepointAsync("before_order");
            Assert.Equal("3572", await ProbeAsync(other, "orders", order.Id));
            Assert.True(s.Registry.HoldsOrder(order.Id));
        });
    }

    [Theory(Timeout = TestLimit)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T25_ARegistration_EndsWithItsTransaction(bool commit)
    {
        await using var host = new Host(fixture.Database, output);
        var (product, order, cart) = (await NewProductAsync(10), NewOrder.In(fixture.Shop), await NewCartAsync());
        await host.InScopeAsync(async s =>
        {
            await using (var transaction = await s.BeginAsync())
            {
                await LockCartAsync(s, cart);
                await RegisterAsync(s, order, product);
                if (commit) await transaction.CommitAsync();
                else await transaction.RollbackAsync();
            }
            Refused(() => s.Registry.HoldsOrder(order.Id), "caller's transaction");
            await AssertStockRefusedAsync(s, order, product, "transaction");
            // The same scope, context and registry. The order is still tracked as saved, also after the rollback.
            await using var next = await s.BeginAsync();
            Assert.False(s.Registry.HoldsOrder(order.Id));
            Assert.False(s.Registry.HoldsCart(cart));
            Assert.False(s.Registry.HoldsShop(order.Shop));
            Refused(() => s.Registry.OrderInserted(order.Id, order.Shop), "not announced");
            await AssertStockRefusedAsync(s, order, product, NotLocked);
        });
        Assert.Equal(commit ? "1" : "0", await ScalarAsync($"SELECT COUNT(*) FROM `orders` WHERE `Id` = '{order.Id}'"));
    }

    // ---------------------------------------------------------------- T25: the server ends the transaction

    /// <summary>
    /// A real deadlock whose error the caller swallows. EF still has an open transaction and connection, the server has none. The three
    /// statements cover the three ways in which EF reports the error.
    /// </summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("command", true)]
    [InlineData("rows", true)]
    [InlineData("save", true)]
    [InlineData("command", false)]
    [InlineData("rows", false)]
    [InlineData("save", false)]
    public async Task T25_AfterASwallowedDeadlock_NothingCountsAsLocked(string statement, bool registeredBefore)
    {
        await using var host = new Host(fixture.Database, output);
        var (cart, order) = (await NewCartAsync(), NewOrder.In(fixture.Shop));
        var (product, mine, theirs) = (await NewProductAsync(10), await NewProductAsync(1), await NewProductAsync(1));
        await using var other = await OpenAsync();
        await host.InScopeAsync(async s =>
        {
            await using var transaction = await s.BeginAsync();
            await LockCartAsync(s, cart);
            Assert.NotNull(await s.Orders.LockShopAsync(order.Shop, default));
            s.Registry.BeforeOrderInsert(order.Id, order.Shop);
            await InsertAsync(s, order, product);
            if (registeredBefore)
            {
                Assert.True(await ReadLockedAsync(s, order));
                s.Registry.OrderInserted(order.Id, order.Shop);
            }
            var last = await s.Db.Products.SingleAsync(row => row.Id == theirs);
            var error = await DeadlockAsync(s, other, mine, theirs, () => statement switch
            {
                "command" => RenameAsync(s, theirs),
                "rows" => ReadFromAsync(s, theirs),
                _ => SaveNameAsync(s, last)
            });
            output.WriteLine($"{statement}: {error.Number} {error.Message}; EF reported: {string.Join(", ", host.Failures)}");
            Assert.Equal(1213, error.Number);
            Assert.Contains(statement switch { "command" => "CommandError", "rows" => "QueryIterationFailed", _ => "SaveChangesFailed" }, host.Failures);

            // EF does not know.
            Assert.NotNull(s.Db.Database.CurrentTransaction);
            Assert.Equal(ConnectionState.Open, s.Db.Database.GetDbConnection().State);
            Assert.Equal(EntityState.Unchanged, s.Db.ChangeTracker.Entries<OrderRecord>().Single().State);
            // MySQL holds no lock for this connection, and the order is gone.
            Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM performance_schema.data_locks l JOIN performance_schema.threads t ON t.`THREAD_ID` = l.`THREAD_ID` " +
                $"WHERE t.`PROCESSLIST_ID` = {((MySqlConnection)s.Db.Database.GetDbConnection()).ServerThread}"));
            Assert.Equal("no row", await ProbeAsync(other, "orders", order.Id));
            Assert.False(await ReadLockedAsync(s, order));

            // Neither does the registry claim anything.
            Refused(() => s.Registry.HoldsOrder(order.Id), Ended);
            Refused(() => s.Registry.HoldsCart(cart), Ended);
            Refused(() => s.Registry.HoldsShop(order.Shop), Ended);
            Refused(() => s.Registry.OrderInserted(order.Id, order.Shop), Ended);
            Refused(() => s.Registry.BeforeOrderInsert(Guid.NewGuid(), order.Shop), Ended);
            await AssertStockRefusedAsync(s, order, product, Ended);

            // A new transaction of the same scope starts with nothing, and works.
            await transaction.DisposeAsync();
            s.Db.ChangeTracker.Clear();
            await using var next = await s.BeginAsync();
            Assert.False(s.Registry.HoldsOrder(order.Id));
            await RegisterAsync(s, order, product);
            Assert.True(s.Registry.HoldsOrder(order.Id));
        });
        Assert.Equal("0", await ScalarAsync($"SELECT COUNT(*) FROM `orders` WHERE `Id` = '{order.Id}'"));
        Assert.Equal("0", await ScalarAsync($"SELECT `ReservedQuantity` FROM `inventory_items` WHERE `ProductId` = '{product}'"));
    }

    /// <summary>The normal way: the boundary rolls back and reports the conflict, and the whole transaction can be repeated.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task T25_ADeadlockThroughTheBoundary_LeavesNothing_AndARepetitionSucceeds()
    {
        await using var host = new Host(fixture.Database, output);
        var (order, product, mine, theirs) = (NewOrder.In(fixture.Shop), await NewProductAsync(10), await NewProductAsync(1), await NewProductAsync(1));
        await using var other = await OpenAsync();
        await host.InScopeAsync(async s =>
        {
            var conflict = await Assert.ThrowsAsync<LockConflictException>(() => s.Boundary.ExecuteAsync(async _ =>
            {
                await RegisterAsync(s, order, product);
                throw await DeadlockAsync(s, other, mine, theirs, () => RenameAsync(s, theirs));
            }, Host.Settings));
            Assert.Equal(1213, ShopMigrationKit.MySqlErrorOf(conflict).Number);
            Refused(() => s.Registry.HoldsOrder(order.Id), "caller's transaction");
            Assert.Equal("0", await ScalarAsync($"SELECT COUNT(*) FROM `orders` WHERE `Id` = '{order.Id}'"));
            s.Db.ChangeTracker.Clear();
            await s.Boundary.ExecuteAsync(async _ =>
            {
                await RegisterAsync(s, order, product);
                Assert.Empty((await s.Stock.ReserveAsync(order.Context, [order.Line(product)], default)).Refused);
            }, Host.Settings);
        });
        Assert.Equal("3", await ScalarAsync($"SELECT `ReservedQuantity` FROM `inventory_items` WHERE `ProductId` = '{product}'"));
        await StockReconciliation.AssertAsync(fixture.Database);
    }

    /// <summary>After a lock timeout MySQL has undone only the statement. The order is still locked, and the registry still says so.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task T25_ALockTimeout_EndsNothing()
    {
        await using var host = new Host(fixture.Database, output);
        var (order, product, theirs) = (NewOrder.In(fixture.Shop), await NewProductAsync(10), await NewProductAsync(1));
        await using var observer = await OpenAsync();
        await using var other = await OpenAsync();
        await using var blocker = await other.BeginTransactionAsync();
        await ShopMigrationKit.ExecuteAsync(other, blocker, $"UPDATE `products` SET `Name` = 'theirs' WHERE `Id` = '{theirs}'");
        await host.InScopeAsync(async s =>
        {
            await using var _ = await s.BeginAsync();
            await RegisterAsync(s, order, product);
            await s.Db.Database.ExecuteSqlAsync($"SET SESSION innodb_lock_wait_timeout = 1");
            Assert.Equal(1205, (await Assert.ThrowsAsync<MySqlException>(() => RenameAsync(s, theirs))).Number);
            Assert.True(s.Registry.HoldsOrder(order.Id));
            Assert.Equal("3572", await ProbeAsync(observer, "orders", order.Id));
        });
    }

    /// <summary>The server cuts the connection. The next statement notices it, and from then on nothing counts as locked.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task T25_AfterALostConnection_NothingCountsAsLocked()
    {
        await using var host = new Host(fixture.Database, output);
        var (order, product) = (NewOrder.In(fixture.Shop), await NewProductAsync(10));
        await using var other = await OpenAsync();
        await host.InScopeAsync(async s =>
        {
            await using var _ = await s.BeginAsync();
            await RegisterAsync(s, order, product);
            await ReservationWorld.RunAsync(other, $"KILL {((MySqlConnection)s.Db.Database.GetDbConnection()).ServerThread}");
            var error = await Assert.ThrowsAnyAsync<Exception>(() => ReadLockedAsync(s, order));
            output.WriteLine($"{error.GetType().Name}: {error.Message}; connection {s.Db.Database.GetDbConnection().State}; EF transaction {(s.Db.Database.CurrentTransaction is null ? "none" : "still there")}");
            Assert.NotNull(s.Db.Database.CurrentTransaction);
            Refused(() => s.Registry.HoldsOrder(order.Id), Ended);
            Refused(() => s.Registry.OrderInserted(order.Id, order.Shop), Ended);
            await AssertStockRefusedAsync(s, order, product, Ended);
        });
        Assert.Equal("0", await ScalarAsync($"SELECT COUNT(*) FROM `orders` WHERE `Id` = '{order.Id}'"));
    }

    /// <summary>EF publishes the events of all contexts in one place, for rows even without a context. A deadlock of one scope says nothing about another.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("command")]
    [InlineData("rows")]
    public async Task T25_TheDeadlockOfOneScope_DoesNotAffectAnother(string statement)
    {
        await using var host = new Host(fixture.Database, output);
        var (order, product, mine, theirs) = (NewOrder.In(fixture.Shop), await NewProductAsync(10), await NewProductAsync(1), await NewProductAsync(1));
        await using var other = await OpenAsync();
        await host.InScopeAsync(async s =>
        {
            await using var _ = await s.BeginAsync();
            await RegisterAsync(s, order, product);
            Assert.True(s.Registry.HoldsOrder(order.Id)); // used by this method, which then awaits the other scope
            await host.InScopeAsync(async victim =>
            {
                await using var __ = await victim.BeginAsync();
                Assert.NotNull(await victim.Orders.LockShopAsync(order.Shop, default));
                // As every store does, the method that sends the statement asks its registry first.
                Assert.True(victim.Registry.HoldsShop(order.Shop));
                Assert.Equal(1213, (await DeadlockAsync(victim, other, mine, theirs, () => statement == "rows" ? ReadFromAsync(victim, theirs) : RenameAsync(victim, theirs))).Number);
                Refused(() => victim.Registry.HoldsShop(order.Shop), Ended);
            });
            Assert.True(s.Registry.HoldsOrder(order.Id));
            Assert.True(s.Registry.HoldsShop(order.Shop));
        });
    }

    // ---------------------------------------------------------------- T26

    /// <summary>The announcement is refused before any statement is sent.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("no transaction", "READ COMMITTED")]
    [InlineData("REPEATABLE READ", "READ COMMITTED")]
    [InlineData("no shop", "its own shop is locked")]
    [InlineData("another shop", "its own shop is locked")]
    [InlineData("the shop of an earlier transaction", "its own shop is locked")]
    [InlineData("inventory record locked", "before inventory records")]
    [InlineData("announced already", "announced once")]
    [InlineData("locked already", "announced once")]
    [InlineData("in the context already", "announced once")]
    public async Task T26_AnAnnouncementOutOfPlace_IsRefusedBeforeAnyStatement(string situation, string message)
    {
        await using var host = new Host(fixture.Database, output);
        var order = NewOrder.In(fixture.Shop);
        await host.InScopeAsync(async s =>
        {
            if (situation == "the shop of an earlier transaction")
                await using (await s.BeginAsync()) Assert.NotNull(await s.Orders.LockShopAsync(order.Shop, default));
            await using var transaction = situation == "no transaction" ? null
                : await s.Db.Database.BeginTransactionAsync(situation == "REPEATABLE READ" ? IsolationLevel.RepeatableRead : IsolationLevel.ReadCommitted);
            if (situation == "another shop") Assert.NotNull(await s.Orders.LockShopAsync(fixture.OtherShop, default));
            else if (situation is not ("no transaction" or "no shop" or "the shop of an earlier transaction")) Assert.NotNull(await s.Orders.LockShopAsync(order.Shop, default));
            if (situation == "inventory record locked") s.Registry.InventoryLocked(Guid.NewGuid());
            if (situation == "announced already") s.Registry.BeforeOrderInsert(order.Id, order.Shop);
            if (situation == "locked already") s.Registry.OrderLocked(order.Id, order.Shop);
            if (situation == "in the context already") s.Db.Orders.Add(Record(order));
            var sent = host.Statements.Count;
            Refused(() => s.Registry.BeforeOrderInsert(order.Id, order.Shop), message);
            Assert.Equal(sent, host.Statements.Count);
        });
    }

    // ---------------------------------------------------------------- what the checkout store will do

    private sealed record NewOrder(Guid Id, Guid Shop, Guid Item)
    {
        public OrderStockContext Context => new(Id, Shop, new OrderStockActor(OrderStockActorType.System, null), "corr-c1b", Now);
        public static NewOrder In(Guid shop) => new(Guid.NewGuid(), shop, Guid.NewGuid());
        public OrderStockLine Line(Guid product) => new(Item, product, 3);
    }

    private sealed record LockedRow(Guid Id, Guid ShopId, int Status);

    private OrderRecord Record(NewOrder order) => new()
    {
        Id = order.Id, OrderNumber = $"C1-{order.Id:N}"[..32], CustomerId = fixture.Customer, ShopId = order.Shop, Status = OrderStatus.Pending, Subtotal = 3, TotalAmount = 3,
        Currency = "INR", CreatedAtUtc = Now, UpdatedAtUtc = Now
    };

    private static async Task LockCartAsync(Session s, Guid cart)
    {
        s.Registry.BeforeCartLock();
        Assert.Single(await s.Db.Database.SqlQuery<Guid>($"SELECT `Id` AS `Value` FROM `carts` WHERE `Id` = {cart.ToString()} FOR UPDATE").ToListAsync());
        s.Registry.CartLocked(cart);
    }

    /// <summary>The first save: the order, a line and the first history row.</summary>
    private async Task InsertAsync(Session s, NewOrder order, Guid product, Guid? history = null)
    {
        s.Db.Orders.Add(Record(order));
        s.Db.OrderItems.Add(new OrderItemRecord { Id = order.Item, OrderId = order.Id, ProductId = product, ProductNameSnapshot = "Diya", SkuSnapshot = "SKU", Quantity = 3, UnitPrice = 1, LineTotal = 3 });
        s.Db.OrderStatusHistory.Add(new OrderStatusHistoryRecord { Id = history ?? Guid.NewGuid(), OrderId = order.Id, ToStatus = OrderStatus.Pending, Actor = "customer", CreatedAtUtc = Now });
        await s.Db.SaveChangesAsync();
    }

    /// <summary>The locking read of §5.2. True if it returned the order.</summary>
    private static async Task<bool> ReadLockedAsync(Session s, NewOrder order)
    {
        var rows = await s.Db.Database.SqlQuery<LockedRow>($"SELECT `Id`, `ShopId`, `Status` FROM `orders` WHERE `Id` = {order.Id.ToString()} FOR UPDATE").ToListAsync();
        return rows is [var row] && row == new LockedRow(order.Id, order.Shop, (int)OrderStatus.Pending);
    }

    private async Task RegisterAsync(Session s, NewOrder order, Guid product, Guid? history = null)
    {
        if (!s.Registry.HoldsShop(order.Shop)) Assert.NotNull(await s.Orders.LockShopAsync(order.Shop, default));
        s.Registry.BeforeOrderInsert(order.Id, order.Shop);
        await InsertAsync(s, order, product, history);
        Assert.True(await ReadLockedAsync(s, order));
        s.Registry.OrderInserted(order.Id, order.Shop);
    }

    // ---------------------------------------------------------------- helpers

    private void Refused(Action call, string message)
    {
        var error = Assert.Throws<InvalidOperationException>(call);
        output.WriteLine($"refused: {error.Message}");
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    private static async Task AssertStockRefusedAsync(Session s, NewOrder order, Guid product, string message)
    {
        foreach (var call in new Func<Task>[] { () => s.Stock.ReserveAsync(order.Context, [order.Line(product)], default), () => s.Stock.GetStateAsync(order.Id, default) })
            Assert.Contains(message, (await Assert.ThrowsAsync<InvalidOperationException>(call)).Message, StringComparison.Ordinal);
        Assert.Empty(s.Db.ChangeTracker.Entries<InventoryMovementRecord>());
    }

    private static Task<int> RenameAsync(Session s, Guid product) =>
        s.Db.Database.ExecuteSqlAsync($"UPDATE `products` SET `Name` = 'mine' WHERE `Id` = {product.ToString()}");

    /// <summary>A range, so that MySQL answers first and finds the lock while the rows are read.</summary>
    private static Task<List<string>> ReadFromAsync(Session s, Guid product) =>
        s.Db.Database.SqlQuery<string>($"SELECT `Name` AS `Value` FROM `products` WHERE `Id` >= {product.ToString()} ORDER BY `Id` LIMIT 1 FOR UPDATE").ToListAsync();

    private static Task<int> SaveNameAsync(Session s, ProductRecord product)
    {
        product.Name = "mine";
        return s.Db.SaveChangesAsync();
    }

    /// <summary>
    /// Ours locks one product, the other transaction the second one and changes many more rows, so that MySQL gives up ours. Ours then asks for
    /// the second product, and once MySQL reports that wait, the other transaction closes the circle.
    /// </summary>
    private async Task<MySqlException> DeadlockAsync(Session s, MySqlConnection other, Guid mine, Guid theirs, Func<Task> last)
    {
        await RenameAsync(s, mine);
        await using var transaction = await other.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await ShopMigrationKit.ExecuteAsync(other, transaction, "INSERT INTO `product_categories` (`Id`, `Name`, `SortOrder`, `IsActive`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
            "SELECT UUID(), UUID(), 1, 1, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6) FROM information_schema.COLUMNS LIMIT 200");
        await ShopMigrationKit.ExecuteAsync(other, transaction, $"UPDATE `products` SET `Name` = 'theirs' WHERE `Id` = '{theirs}'");
        var waiting = last();
        await WaitForLockWaitAsync("products");
        await ShopMigrationKit.ExecuteAsync(other, transaction, $"UPDATE `products` SET `Name` = 'theirs' WHERE `Id` = '{mine}'");
        var error = await Assert.ThrowsAnyAsync<Exception>(() => waiting.WaitAsync(TimeSpan.FromSeconds(30)));
        await transaction.RollbackAsync();
        return ShopMigrationKit.MySqlErrorOf(error);
    }

    private async Task WaitForLockWaitAsync(string table)
    {
        await using var connection = await fixture.Database.OpenAsync();
        for (var watch = Stopwatch.StartNew(); watch.Elapsed < TimeSpan.FromSeconds(20); await Task.Delay(20))
            if (await ShopMigrationKit.ScalarAsync(connection, $"SELECT COUNT(*) FROM performance_schema.data_locks WHERE `OBJECT_SCHEMA` = DATABASE() AND `OBJECT_NAME` = '{table}' AND `LOCK_STATUS` = 'WAITING'") != "0") return;
        throw new TimeoutException($"Nothing waited for a row of {table}.");
    }

    /// <summary>What an independent connection gets at once: <c>row</c>, <c>no row</c> or the number of the error.</summary>
    private async Task<string> ProbeAsync(MySqlConnection connection, string table, Guid id)
    {
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await using var command = new MySqlCommand($"SELECT `Id` FROM `{table}` WHERE `Id` = '{id}' FOR UPDATE NOWAIT", connection, transaction);
        string answer;
        try { answer = await command.ExecuteScalarAsync() is null ? "no row" : "row"; }
        catch (MySqlException error) { answer = $"{error.Number}"; }
        await transaction.RollbackAsync();
        output.WriteLine($"probe from connection {connection.ServerThread}, {table} {id}: {answer}");
        return answer;
    }

    private async Task<MySqlConnection> OpenAsync()
    {
        var connection = await fixture.Database.OpenAsync();
        var server = await ShopMigrationKit.ScalarAsync(connection, "SELECT @@server_uuid");
        output.WriteLine($"database {fixture.Database.Name} on server {server}, connection {connection.ServerThread}");
        Assert.Equal(Server, server);
        return connection;
    }

    private async Task<string> ScalarAsync(string sql)
    {
        await using var connection = await fixture.Database.OpenAsync();
        return await ShopMigrationKit.ScalarAsync(connection, sql);
    }

    /// <summary>A cart of a new customer: a customer has only one.</summary>
    private async Task<Guid> NewCartAsync()
    {
        var (customer, cart) = (Guid.NewGuid(), Guid.NewGuid());
        await using var db = fixture.Database.CreateContext();
        db.IdentityUsers.Add(new IdentityUserRecord { Id = customer, PhoneNormalized = $"+{customer:N}"[..16], PhoneLookupHash = customer.ToString("N"), DisplayName = "Cart", IsActive = true, CreatedAt = Now, UpdatedAt = Now });
        await db.SaveChangesAsync();
        db.Carts.Add(new CartRecord { Id = cart, CustomerId = customer, ShopId = fixture.Shop, CreatedAtUtc = Now, UpdatedAtUtc = Now });
        await db.SaveChangesAsync();
        return cart;
    }

    private async Task<Guid> NewProductAsync(int onHand)
    {
        var id = Guid.NewGuid();
        await using var db = fixture.Database.CreateContext();
        var category = await db.ProductCategories.Where(row => row.Name == "Order actions").Select(row => row.Id).SingleAsync();
        db.Products.Add(new ProductRecord
        {
            Id = id, PoojaShopId = fixture.Shop, CategoryId = category, Name = "Diya", Sku = $"SKU-{id:N}", Price = 1m, Currency = "INR", IsActive = true, IsAvailable = true,
            ApprovalStatus = ProductApprovalStatus.Approved, CreatedAtUtc = Now, UpdatedAtUtc = Now
        });
        await db.SaveChangesAsync();
        db.InventoryItems.Add(new InventoryItemRecord { ProductId = id, OnHandQuantity = onHand, Unit = InventoryUnit.Piece, LastMovementNumber = 1, CreatedAtUtc = Now, UpdatedAtUtc = Now });
        db.InventoryMovements.Add(new InventoryMovementRecord
        {
            Id = Guid.NewGuid(), ProductId = id, ShopId = fixture.Shop, MovementNumber = 1, Type = InventoryMovementType.OpeningStock, OnHandDelta = onHand, OnHandAfter = onHand,
            ActorType = InventoryActorType.Admin, ActorUserId = Guid.NewGuid(), RequestKey = "client:opening", RequestLine = 1, RequestFingerprint = "f", CorrelationId = "seed", OccurredAtUtc = Now
        });
        await db.SaveChangesAsync();
        return id;
    }

    private sealed record Session(DharmaDbContext Db, IOrderActionStore Orders, IOrderInventory Stock, TransactionLockRegistry Registry, ITransactionBoundary Boundary)
    {
        public Task<IDbContextTransaction> BeginAsync() => Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
    }

    /// <summary>The real services without an API. It records the statements and what EF reports. The registry needs nothing from it.</summary>
    private sealed class Host : DbCommandInterceptor, ILoggerProvider, ILogger, IAsyncDisposable
    {
        public static readonly TransactionSettings Settings = new(IsolationLevel.ReadCommitted, LockWaitSeconds: 30);
        private readonly ServiceProvider provider;
        private readonly ITestOutputHelper output;

        public Host(MigrationDatabase database, ITestOutputHelper output)
        {
            this.output = output;
            // No pool: a connection whose transaction the server has ended is never used by another test.
            var connection = new MySqlConnectionStringBuilder(database.ConnectionString) { Pooling = false, DefaultCommandTimeout = 40 }.ConnectionString;
            var version = ServerVersion.AutoDetect(connection);
            provider = new ServiceCollection()
                .AddSingleton(TimeProvider.System)
                .AddLogging(logging => logging.SetMinimumLevel(LogLevel.Debug).AddProvider(this))
                .AddDbContext<DharmaDbContext>(options => options.UseMySql(connection, version).AddInterceptors(this))
                .AddScoped<ITransactionBoundary, EfTransactionBoundary>()
                .AddScoped<TransactionLockRegistry>()
                .AddScoped<IOrderActionStore, EfOrderActionStore>()
                .AddScoped<IOrderInventoryStore, EfOrderInventoryStore>()
                .AddScoped<IOrderInventory, OrderInventoryService>()
                .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        }

        public ConcurrentQueue<string> Statements { get; } = new();
        public ConcurrentQueue<string> Events { get; } = new();
        public string[] Failures => Events.Select(name => name[(name.LastIndexOf('.') + 1)..]).Where(name => name is "CommandError" or "QueryIterationFailed" or "SaveChangesFailed").ToArray();
        public IEnumerable<string> LockedTables => Statements.Where(sql => sql.Contains(" FOR ", StringComparison.Ordinal)).Select(sql => sql.Split("FROM `")[1].Split('`')[0]);

        public async Task InScopeAsync(Func<Session, Task> action)
        {
            await using var scope = provider.CreateAsyncScope();
            var services = scope.ServiceProvider;
            await action(new Session(services.GetRequiredService<DharmaDbContext>(), services.GetRequiredService<IOrderActionStore>(), services.GetRequiredService<IOrderInventory>(),
                services.GetRequiredService<TransactionLockRegistry>(), services.GetRequiredService<ITransactionBoundary>()));
        }

        public Task RunAsync(Func<Session, Task> action) => InScopeAsync(s => s.Boundary.ExecuteAsync(_ => action(s), Settings));

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Statements.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Statements.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (eventId.Name is not { } name) return;
            Events.Enqueue(name);
            if (name.EndsWith("Savepoint", StringComparison.Ordinal)) output.WriteLine($"EF: {name[(name.LastIndexOf('.') + 1)..]}");
        }

        public void Dispose() { }
        public async ValueTask DisposeAsync() => await provider.DisposeAsync();
    }
}
