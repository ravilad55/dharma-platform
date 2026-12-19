using System.Diagnostics;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Application;
using Dharma.Order.Domain;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using StaffHost = Dharma.Admin.Api.Tests.OrderActionMySqlTests.Host;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Phase 6 stage B, step B4 (28-stage-b-reservation-design.md §8.4, §8.5, §9): the expiry service with the real stores, transactions and stock on
/// the isolated MySQL server. In the races one side is stopped at a known point, just before its commit or before its first lock, until MySQL
/// reports that the other waits or the other has finished; nothing depends on a guessed time.
/// </summary>
public sealed class ReservationExpiryMySqlTests(OrderActionFixture fixture) : IClassFixture<OrderActionFixture>, IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Now.AddHours(1);
    private static readonly OrderCancellationInput OutOfStock = new("out_of_stock", null);
    private static readonly string[] RacingActions = ["confirm", "staff", "customer"];
    private static OrderActionAccess AsAdmin => OrderActionAccess.Administrator(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "admin-corr"));
    private OrderActionAccess AsCustomer => OrderActionAccess.Customer(new AuditActor(fixture.Customer, Guid.NewGuid(), "customer-corr"));

    /// <summary>A run looks at every order. What earlier tests left pending is confirmed, with its stock still held.</summary>
    public Task InitializeAsync() => SqlAsync("UPDATE `orders` SET `Status` = 2, `ReservationExpiresAtUtc` = NULL WHERE `Status` = 1");

    /// <summary>After every test, orders and stock of the whole database agree.</summary>
    public async Task DisposeAsync()
    {
        await StockReconciliation.AssertAsync(fixture.Database);
        await StockReconciliation.AssertOrdersAsync(fixture.Database);
    }

    // ---------------------------------------------------------------- deadline

    [Theory]
    [InlineData(-3_600_000_000L)]
    [InlineData(-1L)]
    [InlineData(0L)]
    [InlineData(1L)]
    public async Task AnOrder_IsClosedFromTheExactMomentOfItsDeadline(long microsecondsAfter)
    {
        var order = await NewOrderAsync(Now);
        var before = await StateAsync(order);
        var moment = Now.AddTicks(microsecondsAfter * 10);
        await using var host = new ExpiryHost(fixture.Database, moment);

        var run = await host.RunAsync();

        if (microsecondsAfter < 0)
        {
            Assert.Equal((0, 0, 0), (run.Candidates, run.Closed, run.Skipped));
            Assert.Equal(before, await StateAsync(order));
            return;
        }
        Assert.Equal((1, 1, 0, true), (run.Candidates, run.Closed, run.Skipped, run.Completed));
        Assert.Null(run.OldestOverdueAtUtc);
        await AssertClosedOnceAsync(order, correlationId: run.CorrelationId);
        Assert.Equal(moment, (await OrderAsync(order)).UpdatedAtUtc);
    }

    /// <summary>The check under the lock decides, not the list: the clock is set back a microsecond after the list was read.</summary>
    [Fact]
    public async Task ACandidateWhoseDeadlineIsStillAheadUnderTheLock_IsSkipped()
    {
        var order = await NewOrderAsync(Now);
        var before = await StateAsync(order);
        await using var host = new ExpiryHost(fixture.Database, Now);
        host.Starting = () => { host.Clock.Now = Now.AddTicks(-10); return Task.CompletedTask; };
        var run = await host.RunAsync();
        Assert.Equal((1, 0, 1), (run.Candidates, run.Closed, run.Skipped));
        Assert.Equal(before, await StateAsync(order));
    }

    [Fact]
    public async Task OrdersWithoutADeadline_AreNeverSelected()
    {
        var legacy = await NewOrderAsync(null, held: false);
        var inInactiveShop = await NewOrderAsync(null, await NewShopAsync(active: false), held: false);
        var before = (await StateAsync(legacy), await StateAsync(inInactiveShop));
        await using var host = new ExpiryHost(fixture.Database, Now.AddYears(10));
        Assert.Equal(0, (await host.RunAsync()).Candidates);
        Assert.Equal(before, (await StateAsync(legacy), await StateAsync(inInactiveShop)));
    }

    [Fact]
    public async Task ADeadlineWithoutAReservation_IsReportedAndLeftAsItIs()
    {
        var order = await NewOrderAsync(null, held: false);
        await SqlAsync($"UPDATE `orders` SET `ReservationExpiresAtUtc` = '2026-12-19 09:00:00' WHERE `Id` = '{order.Id}'");
        var before = await StateAsync(order);
        await using var host = new ExpiryHost(fixture.Database, Now);
        var run = await host.RunAsync();
        Assert.Equal((1, 0, 1, 0), (run.Candidates, run.Closed, run.Skipped, run.Failed.Count));
        Assert.Contains(order.Id.ToString(), Assert.Single(host.Logged(3216)).Message, StringComparison.Ordinal);
        Assert.Equal(Now.AddHours(-1), run.OldestOverdueAtUtc);
        Assert.Equal(before, await StateAsync(order));
    }

    // ---------------------------------------------------------------- inactive shop

    [Fact]
    public async Task APendingOrderOfAnInactiveShop_IsClosed_AndTheShopIsTheReason()
    {
        var order = await NewOrderAsync(Later, await NewShopAsync(active: false));
        await using var host = new ExpiryHost(fixture.Database, Now);
        var run = await host.RunAsync();
        Assert.Equal((1, 1), (run.Candidates, run.Closed));
        await AssertClosedOnceAsync(order, "shop-inactive", run.CorrelationId);
        Assert.Equal(0, (await host.RunAsync()).Candidates);
    }

    /// <summary>Passed before the run, or between reading the list and the lock.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IfTheDeadlineHasPassedToo_TheDeadlineIsTheReason(bool meanwhile)
    {
        var order = await NewOrderAsync(Later, await NewShopAsync(active: false));
        await using var host = new ExpiryHost(fixture.Database, meanwhile ? Now : Later);
        if (meanwhile) host.Starting = () => { host.Clock.Now = Later; return Task.CompletedTask; };
        var run = await host.RunAsync();
        Assert.Equal((1, 1), (run.Candidates, run.Closed));
        await AssertClosedOnceAsync(order);
    }

    [Theory]
    [InlineData(OrderStatus.Confirmed)]
    [InlineData(OrderStatus.Processing)]
    [InlineData(OrderStatus.ReadyForDelivery)]
    public async Task OrdersThatWereConfirmed_AreNeverTouched(OrderStatus status)
    {
        var order = await NewOrderAsync(null, await NewShopAsync(active: false), status);
        var before = await StateAsync(order);
        await using var host = new ExpiryHost(fixture.Database, Now.AddYears(10));
        Assert.Equal(0, (await host.RunAsync()).Candidates);
        Assert.Equal(before, await StateAsync(order));
    }

    [Fact]
    public async Task AShopReactivatedAfterTheListWasRead_KeepsItsOrder()
    {
        var shop = await NewShopAsync(active: false);
        var order = await NewOrderAsync(Later, shop);
        var before = await StateAsync(order);
        await using var host = new ExpiryHost(fixture.Database, Now);
        host.Starting = () => SetActiveAsync(shop, true);
        var run = await host.RunAsync();
        Assert.Equal((1, 0, 1, 0), (run.Candidates, run.Closed, run.Skipped, run.Locked.Count));
        Assert.Equal(before, await StateAsync(order));
    }

    /// <summary>The reactivation came first and has not committed: the worker waits for the shop and then finds it active.</summary>
    [Fact]
    public async Task AReactivationInProgress_IsWaitedFor_AndTheOrderStays()
    {
        var shop = await NewShopAsync(active: false);
        var order = await NewOrderAsync(Later, shop);
        var before = await StateAsync(order);
        await using var host = new ExpiryHost(fixture.Database, Now);
        await using var reactivation = await fixture.Database.OpenAsync();
        await using var transaction = await reactivation.BeginTransactionAsync();
        await RunAsync(reactivation, transaction, $"UPDATE `pooja_shops` SET `IsActive` = 1 WHERE `Id` = '{shop}'");
        var running = Task.Run(() => host.RunAsync());
        await WaitForLockWaitAsync("pooja_shops");
        await transaction.CommitAsync();
        var run = await running;
        Assert.Equal((1, 0, 1), (run.Candidates, run.Closed, run.Skipped));
        Assert.Equal(before, await StateAsync(order));
    }

    /// <summary>The worker came first: the reactivation waits for its commit, so the shop was inactive for as long as the cancellation took.</summary>
    [Fact]
    public async Task AReactivationDuringTheCancellation_WaitsForIt()
    {
        var shop = await NewShopAsync(active: false);
        var order = await NewOrderAsync(Later, shop);
        await using var host = new ExpiryHost(fixture.Database, Now);
        Task? reactivation = null;
        host.Committing = async _ =>
        {
            reactivation = Task.Run(() => SetActiveAsync(shop, true));
            await WaitForLockWaitAsync("pooja_shops");
            Assert.Equal(OrderStatus.Pending, (await OrderAsync(order)).Status);
        };
        var run = await host.RunAsync();
        await reactivation!;
        await AssertClosedOnceAsync(order, "shop-inactive", run.CorrelationId);
    }

    /// <summary>Reactivated, confirmed and deactivated again between the list and the lock: the confirmed order stays, though its shop is inactive.</summary>
    [Fact]
    public async Task AnOrderOfAnInactiveShopThatWasConfirmedMeanwhile_Stays()
    {
        var shop = await NewShopAsync(active: false);
        var order = await NewOrderAsync(Later, shop);
        await using var host = new ExpiryHost(fixture.Database, Now);
        await using var staff = new StaffHost(fixture.Database, new TestClock(Now));
        host.Starting = async () =>
        {
            await SetActiveAsync(shop, true);
            Assert.StartsWith("{", await staff.TryAsync(s => ActAsync(s, "confirm", order)), StringComparison.Ordinal);
            await SetActiveAsync(shop, false);
        };
        var run = await host.RunAsync();
        Assert.Equal((1, 0, 1), (run.Candidates, run.Closed, run.Skipped));
        var row = await OrderAsync(order);
        Assert.Equal((OrderStatus.Confirmed, 2L), (row.Status, row.Version));
        Assert.Empty(await SettledAsync(order));
    }

    [Fact]
    public async Task AConfirmationThatWaitsForTheWorker_FindsTheOrderOfTheInactiveShopCancelled()
    {
        var order = await NewOrderAsync(Later, await NewShopAsync(active: false));
        await using var staff = new StaffHost(fixture.Database, new TestClock(Now));
        var answer = await WorkerFirstAsync(() => staff.TryAsync(s => ActAsync(s, "confirm", order)));
        // It has not expired, so this is the ordinary answer for a stale version. With the current version the status decides.
        Assert.Equal("version_mismatch 412", answer);
        Assert.Equal("order_state_conflict 409", await staff.TryAsync(s => s.ConfirmAsync(AsAdmin, order.Id, "o2", "k-2")));
        await AssertClosedOnceAsync(order, "shop-inactive");
    }

    // ---------------------------------------------------------------- against other actions

    [Theory]
    [InlineData("confirm", "order_expired 409")]
    [InlineData("staff", "{")]
    [InlineData("customer", "{")]
    public async Task AnActionThatWaitsForTheWorker_FindsTheOrderExpired(string action, string expected)
    {
        var order = await NewOrderAsync(Now);
        await using var staff = new StaffHost(fixture.Database, new TestClock(Now));
        var answer = await WorkerFirstAsync(() => staff.TryAsync(s => ActAsync(s, action, order)));
        Assert.StartsWith(expected, answer, StringComparison.Ordinal);
        // A cancellation finds nothing left to do, and only its key is recorded.
        if (action != "confirm") Assert.Contains("\"Changed\":false", answer, StringComparison.Ordinal);
        await AssertClosedOnceAsync(order, otherActions: action == "confirm" ? 0 : 1);
    }

    /// <summary>The worker does not wait for an order that someone holds, and later finds it settled.</summary>
    [Theory]
    [InlineData("confirm")]
    [InlineData("staff")]
    [InlineData("customer")]
    public async Task TheWorker_PassesAnOrderThatAnotherActionHolds(string action)
    {
        var order = await NewOrderAsync(Now);
        await using var staff = new StaffHost(fixture.Database, new TestClock(Now));
        await using var host = new ExpiryHost(fixture.Database, Now);
        ReservationExpiryRun? during = null;
        staff.Committing = async _ => during = await host.RunAsync();
        var answer = await staff.TryAsync(s => ActAsync(s, action, order));

        Assert.Equal((1, 0, 1), (during!.Candidates, during.Closed, during.Skipped));
        Assert.Equal([order.Id], during.Locked);
        Assert.Equal(Now, during.OldestOverdueAtUtc);
        Assert.Equal(0, (await host.RunAsync()).Candidates);
        var row = await OrderAsync(order);
        Assert.Equal((OrderStatus.Cancelled, 2L), (row.Status, row.Version));
        Assert.Equal(2, (await SettledAsync(order)).Count);
        if (action == "confirm")
        {
            // The late confirmation recorded exactly what the worker would have recorded.
            Assert.Equal("order_expired 409", answer);
            await AssertClosedOnceAsync(order);
        }
        else Assert.Contains("\"Changed\":true", answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AConfirmationInTime_Wins_AlsoIfTheDeadlinePassesBeforeItsCommit()
    {
        var order = await NewOrderAsync(Now);
        await using var staff = new StaffHost(fixture.Database, new TestClock(Now.AddTicks(-10)));
        await using var host = new ExpiryHost(fixture.Database, Now);
        staff.Committing = async _ => Assert.Equal([order.Id], (await host.RunAsync()).Locked);
        Assert.StartsWith("{", await staff.TryAsync(s => ActAsync(s, "confirm", order)), StringComparison.Ordinal);
        Assert.Equal(0, (await host.RunAsync()).Candidates);
        Assert.Equal(OrderStatus.Confirmed, (await OrderAsync(order)).Status);
        Assert.Empty(await SettledAsync(order));
    }

    // ---------------------------------------------------------------- several workers

    [Fact]
    public async Task TwoWorkers_TheSecondPassesTheOrderThatTheFirstHolds()
    {
        var order = await NewOrderAsync(Now);
        await using var one = new ExpiryHost(fixture.Database, Now);
        await using var two = new ExpiryHost(fixture.Database, Now);
        ReservationExpiryRun? second = null;
        one.Committing = async _ => second = await two.RunAsync();
        var first = await one.RunAsync();
        Assert.Equal((1, 0), (first.Closed, second!.Closed));
        Assert.Equal([order.Id], second.Locked);
        await AssertClosedOnceAsync(order, correlationId: first.CorrelationId);
    }

    /// <summary>Correctness does not depend on SKIP LOCKED: the first has finished before the second, with an old list, reaches its first lock.</summary>
    [Fact]
    public async Task TwoWorkersWithTheSameList_OneAfterTheOther_CloseTheOrderOnce()
    {
        var order = await NewOrderAsync(Now);
        await using var one = new ExpiryHost(fixture.Database, Now);
        await using var two = new ExpiryHost(fixture.Database, Now);
        ReservationExpiryRun? first = null;
        two.Starting = async () => first = await one.RunAsync();
        var second = await two.RunAsync();
        Assert.Equal((1, 1, 0, 1, 0), (first!.Closed, second.Candidates, second.Closed, second.Skipped, second.Locked.Count));
        await AssertClosedOnceAsync(order, correlationId: first.CorrelationId);
    }

    [Fact]
    public async Task FourWorkersAtOnce_OnOrdersWithTheSameProducts_CloseEachOrderOnce()
    {
        var products = await NewProductsAsync(fixture.Shop, onHand: 500);
        var orders = new List<TestOrder>();
        for (var i = 0; i < 40; i++) orders.Add(await NewOrderAsync(Now.AddMinutes(-i), products: products));
        var hosts = Enumerable.Range(0, 4).Select(_ => new ExpiryHost(fixture.Database, Now)).ToList();
        try
        {
            // All four have read the same list before any of them closes the first order.
            var arrived = 0;
            var all = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            foreach (var host in hosts)
                host.Starting = () =>
                {
                    if (Interlocked.Increment(ref arrived) == hosts.Count) all.SetResult();
                    return all.Task.WaitAsync(TimeSpan.FromSeconds(60));
                };
            var runs = await Task.WhenAll(hosts.Select(host => Task.Run(() => host.RunAsync(new ReservationExpiryLimits(7, 500)))));
            Assert.All(runs, run => Assert.Equal((true, 0), (run.Completed, run.Failed.Count)));
            Assert.Equal(40, runs.Sum(run => run.Closed));
        }
        finally
        {
            foreach (var host in hosts) await host.DisposeAsync();
        }
        foreach (var order in orders) await AssertClosedOnceAsync(order);
        Assert.Equal([(500, 0), (500, 0)], await BalancesAsync(products));
    }

    /// <summary>Two workers, confirmations and cancellations for the same orders and products at once. Whatever wins, everything agrees in the end.</summary>
    [Fact]
    public async Task WorkersAndEveryActionAtOnce_LeaveOrdersAndStockInAgreement()
    {
        var products = await NewProductsAsync(fixture.Shop, onHand: 500);
        var orders = new List<TestOrder>();
        for (var i = 0; i < 24; i++) orders.Add(await NewOrderAsync(i % 2 == 0 ? Now : Later, products: products));
        await using var staff = new StaffHost(fixture.Database, new TestClock(Now));
        await using var one = new ExpiryHost(fixture.Database, Now);
        await using var two = new ExpiryHost(fixture.Database, Now);

        var actions = orders.SelectMany(order => RacingActions.Select(action => Task.Run(() => staff.TryAsync(s => ActAsync(s, action, order))))).ToList();
        var runs = await Task.WhenAll(Task.Run(() => one.RunAsync()), Task.Run(() => two.RunAsync()));
        var answers = await Task.WhenAll(actions);

        Assert.All(runs, run => Assert.Equal((true, 0), (run.Completed, run.Failed.Count)));
        Assert.DoesNotContain(answers, answer => answer.StartsWith("order_outcome_unknown", StringComparison.Ordinal));
        // Anything the workers had to pass is closed now, and nothing twice.
        await one.RunAsync();
        for (var i = 0; i < orders.Count; i++)
        {
            var row = await OrderAsync(orders[i]);
            Assert.Equal(2L, row.Version);
            if (i % 2 == 0) Assert.Equal(OrderStatus.Cancelled, row.Status);
            Assert.Equal(row.Status == OrderStatus.Cancelled ? 2 : 0, (await SettledAsync(orders[i])).Count);
        }
    }

    // ---------------------------------------------------------------- locks

    [Fact]
    public async Task ALockedOrder_IsPassedWithoutWaiting_AndClosedByTheNextRun()
    {
        var (held, free) = (await NewOrderAsync(Now.AddMinutes(-2)), await NewOrderAsync(Now.AddMinutes(-1)));
        await using var host = new ExpiryHost(fixture.Database, Now);
        await using (var blocker = await fixture.Database.OpenAsync())
        await using (var transaction = await blocker.BeginTransactionAsync())
        {
            await RunAsync(blocker, transaction, $"SELECT `Id` FROM `orders` WHERE `Id` = '{held.Id}' FOR UPDATE");
            // The lock is held until after the run, so a run that waited for it could only fail.
            var run = await host.RunAsync();
            Assert.Equal((2, 1, 1, 0), (run.Candidates, run.Closed, run.Skipped, run.Failed.Count));
            Assert.Equal([held.Id], run.Locked);
            Assert.Empty(host.Logged(3215));
            await transaction.RollbackAsync();
        }
        await AssertClosedOnceAsync(free);
        Assert.Equal(1, (await host.RunAsync()).Closed);
        await AssertClosedOnceAsync(held);
    }

    [Fact]
    public async Task TheTransaction_LocksTheShopThenTheOrderThenTheProductsInOrder_AndNothingElse()
    {
        var order = await NewOrderAsync(Now);
        var neighbour = await NewOrderAsync(Later);
        await using var host = new ExpiryHost(fixture.Database, Now);
        List<string[]> locks = [], levels = [];
        host.Committing = async _ =>
        {
            await using var observer = await fixture.Database.OpenAsync();
            locks = await ShopMigrationKit.RowsAsync(observer,
                "SELECT `OBJECT_NAME`, `LOCK_MODE`, IFNULL(`LOCK_DATA`, '') FROM performance_schema.data_locks WHERE `OBJECT_SCHEMA` = DATABASE() AND `LOCK_TYPE` = 'RECORD' AND `INDEX_NAME` = 'PRIMARY' AND `OBJECT_NAME` IN ('pooja_shops', 'orders', 'inventory_items')");
            levels = await ShopMigrationKit.RowsAsync(observer,
                "SELECT DISTINCT t.`trx_isolation_level` FROM information_schema.INNODB_TRX t JOIN performance_schema.data_locks l ON l.`ENGINE_TRANSACTION_ID` = t.`trx_id` WHERE l.`OBJECT_SCHEMA` = DATABASE()");
        };
        Assert.Equal(1, (await host.RunAsync()).Closed);

        Assert.Equal([["READ COMMITTED"]], levels);
        Assert.Contains(locks, l => l[0] == "pooja_shops" && l[1] == "S,REC_NOT_GAP" && l[2].Contains(fixture.Shop.ToString(), StringComparison.Ordinal));
        Assert.DoesNotContain(locks, l => l[0] == "pooja_shops" && l[1].StartsWith('X'));
        Assert.Contains(locks, l => l[0] == "orders" && l[1] == "X,REC_NOT_GAP" && l[2].Contains(order.Id.ToString(), StringComparison.Ordinal));
        Assert.DoesNotContain(locks, l => l[2].Contains(neighbour.Id.ToString(), StringComparison.Ordinal));
        Assert.Equal(2, locks.Count(l => l[0] == "inventory_items" && l[1] == "X,REC_NOT_GAP"));

        var locking = host.Statements.Where(sql => sql.Contains("FOR SHARE", StringComparison.Ordinal) || sql.Contains("FOR UPDATE", StringComparison.Ordinal)).ToList();
        Assert.Equal(["`pooja_shops`", "`orders`", "`inventory_items`", "`inventory_items`"], locking.Select(sql => sql.Split("FROM ")[1].Split(' ', '\n', '\r')[0]));
        Assert.Equal([false, true, false, false], locking.Select(sql => sql.TrimEnd().EndsWith("SKIP LOCKED", StringComparison.Ordinal)));
        // Reserved in the opposite order.
        Assert.Equal(order.Products, host.LockedProducts);
        // The list is read before, without a lock.
        Assert.StartsWith("SELECT", host.Statements[0], StringComparison.Ordinal);
        Assert.DoesNotContain("FOR ", host.Statements[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALockTimeout_IsRepeated_AndTheOrderClosedOnceTheLockIsFree()
    {
        var order = await NewOrderAsync(Now);
        await using var host = new ExpiryHost(fixture.Database, Now);
        await using var blocker = await fixture.Database.OpenAsync();
        await using var transaction = await blocker.BeginTransactionAsync();
        await RunAsync(blocker, transaction, $"SELECT * FROM `inventory_items` WHERE `ProductId` = '{order.Products[1]}' FOR UPDATE");
        var running = Task.Run(() => host.RunAsync());
        await host.WaitForLogAsync(3215);
        await transaction.RollbackAsync();
        var run = await running;
        Assert.Equal((1, 0), (run.Closed, run.Failed.Count));
        Assert.Equal(1205, ErrorNumber(Assert.IsType<LockConflictException>(Assert.Single(host.Logged(3215)).Exception)));
        await AssertClosedOnceAsync(order);
    }

    /// <summary>A real deadlock. The other transaction has changed more rows, so MySQL gives up the worker's.</summary>
    [Fact]
    public async Task ADeadlock_IsRepeated_AndTheOrderClosedOnce()
    {
        var order = await NewOrderAsync(Now);
        await using var host = new ExpiryHost(fixture.Database, Now);
        await using var other = await fixture.Database.OpenAsync();
        await using var transaction = await other.BeginTransactionAsync();
        await RunAsync(other, transaction, "UPDATE `products` SET `Name` = CONCAT(`Name`, ' x')");
        await RunAsync(other, transaction, $"UPDATE `inventory_items` SET `OnHandQuantity` = `OnHandQuantity` + 1 WHERE `ProductId` = '{order.Products[1]}'");
        var running = Task.Run(() => host.RunAsync());
        await WaitForLockWaitAsync("inventory_items");
        // The worker holds the first product and waits for the second. This closes the circle.
        await RunAsync(other, transaction, $"UPDATE `inventory_items` SET `OnHandQuantity` = `OnHandQuantity` + 1 WHERE `ProductId` = '{order.Products[0]}'");
        await host.WaitForLogAsync(3215);
        await transaction.RollbackAsync();
        var run = await running;
        Assert.Equal((1, 0), (run.Closed, run.Failed.Count));
        Assert.Equal(1213, ErrorNumber(Assert.IsType<LockConflictException>(host.Logged(3215)[0].Exception)));
        await AssertClosedOnceAsync(order);
    }

    // ---------------------------------------------------------------- failures

    /// <summary>The connection breaks after MySQL has carried out the commit, or before it has received it.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task AnUnconfirmedCommit_IsSettledWithinTheRun_AndAppliedOnce(bool saved, bool shopInactive)
    {
        var shop = await NewShopAsync(active: !shopInactive);
        var deadline = shopInactive ? Later : Now;
        var (order, next) = (await NewOrderAsync(deadline, shop), await NewOrderAsync(deadline, shop));
        await using var host = new ExpiryHost(fixture.Database, Now);
        if (saved) host.Committed = () => { host.Committed = null; throw new IOException("The confirmation was lost."); };
        else host.Committing = connection => SqlAsync($"KILL {((MySqlConnection)connection).ServerThread}");
        var run = await host.RunAsync();
        Assert.Equal((2, 2, 0, 0), (run.Candidates, run.Closed, run.Skipped, run.Failed.Count));
        Assert.IsType<CommitOutcomeUnknownException>(Assert.Single(host.Logged(3215)).Exception);
        foreach (var closed in new[] { order, next }) await AssertClosedOnceAsync(closed, shopInactive ? "shop-inactive" : "expire", run.CorrelationId);
        // Only the attempt that settles the outcome waits for the lock: whoever holds it may be the lost transaction itself.
        Assert.Equal([true, false, true], host.Statements.Where(sql => sql.Contains("`orders`", StringComparison.Ordinal) && sql.Contains("FOR UPDATE", StringComparison.Ordinal))
            .Select(sql => sql.Contains("SKIP LOCKED", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task AnOutcomeThatStaysUnknown_IsAFailure_AndTheNextRunDoesNotRepeatIt()
    {
        var order = await NewOrderAsync(Now);
        await using var host = new ExpiryHost(fixture.Database, Now);
        host.Committed = () => { host.Committed = null; host.ConnectionsFail = true; throw new IOException("The confirmation was lost."); };
        var run = await host.RunAsync();
        Assert.Equal((false, 0), (run.Completed, run.Closed));
        Assert.Equal([order.Id], run.Failed);
        host.ConnectionsFail = false;
        var next = await host.RunAsync();
        Assert.Equal((true, 0), (next.Completed, next.Candidates));
        await AssertClosedOnceAsync(order, correlationId: run.CorrelationId);
    }

    [Fact]
    public async Task AnUnreachableDatabase_EndsTheRunWithoutAnException_AndTheNextOneDoesTheWork()
    {
        var (first, second) = (await NewOrderAsync(Now.AddMinutes(-2)), await NewOrderAsync(Now.AddMinutes(-1)));
        await using var host = new ExpiryHost(fixture.Database, Now) { ConnectionsFail = true };
        var nothing = await host.RunAsync();
        Assert.Equal((false, 0), (nothing.Completed, nothing.Candidates));
        Assert.IsType<IOException>(nothing.Error);
        Assert.Single(host.Logged(3212));

        // It comes back and is lost again after the first order.
        host.ConnectionsFail = false;
        host.Committed = () => host.ConnectionsFail = true;
        var half = await host.RunAsync();
        Assert.Equal((false, 1), (half.Completed, half.Closed));
        Assert.Equal([second.Id], half.Failed);
        await AssertClosedOnceAsync(first, correlationId: half.CorrelationId);
        Assert.Equal(OrderStatus.Pending, (await OrderAsync(second)).Status);

        host.ConnectionsFail = false;
        host.Committed = null;
        var rest = await host.RunAsync();
        Assert.Equal((1, 1, true), (rest.Candidates, rest.Closed, rest.Completed));
        await AssertClosedOnceAsync(second);
    }

    /// <summary>The stock ledger refuses an entry of the first order in the list, every time. Nothing of that order is saved, and all others are closed.</summary>
    [Fact]
    public async Task AnOrderThatAlwaysFails_ChangesNothing_AndDoesNotBlockTheOthers()
    {
        var broken = await NewOrderAsync(Now.AddMinutes(-10));
        await TakeSettleKeyAsync(broken);
        var others = new List<TestOrder>();
        for (var i = 0; i < 3; i++) others.Add(await NewOrderAsync(Now.AddMinutes(-5)));
        var before = await StateAsync(broken);
        await using var host = new ExpiryHost(fixture.Database, Now);

        for (var i = 0; i < 5; i++)
        {
            var run = await host.RunAsync(new ReservationExpiryLimits(1, 500));
            Assert.Equal((true, i == 0 ? 3 : 0), (run.Completed, run.Closed));
            Assert.Equal([broken.Id], run.Failed);
            Assert.Equal(Now.AddMinutes(-10), run.OldestOverdueAtUtc);
        }

        Assert.Equal(before, await StateAsync(broken));
        foreach (var other in others) await AssertClosedOnceAsync(other);
        // One error per run, after at most three attempts.
        var failures = host.Logged(3214);
        Assert.Equal((5, 10), (failures.Count, host.Logged(3215).Count));
        Assert.All(failures, entry =>
        {
            Assert.Equal(LogLevel.Error, entry.Level);
            Assert.Contains(broken.Id.ToString(), entry.Message, StringComparison.Ordinal);
            Assert.Contains(ReservationExpiryService.CorrelationPrefix, entry.Message, StringComparison.Ordinal);
            Assert.IsType<DuplicateKeyException>(entry.Exception);
        });
    }

    [Fact]
    public async Task ContradictoryStockRecords_AreAFailure_AndNothingIsRepaired()
    {
        var order = await NewOrderAsync(Now);
        await SqlAsync($"UPDATE `inventory_items` SET `ReservedQuantity` = 0 WHERE `ProductId` = '{order.Products[1]}'");
        var before = await StateAsync(order);
        await using var host = new ExpiryHost(fixture.Database, Now);
        Assert.Equal([order.Id], (await host.RunAsync()).Failed);
        Assert.IsType<OrderStockCorruptException>(Assert.Single(host.Logged(3214)).Exception);
        Assert.Empty(host.Logged(3215));
        Assert.Equal(before, await StateAsync(order));
        await SqlAsync($"UPDATE `inventory_items` SET `ReservedQuantity` = 3 WHERE `ProductId` = '{order.Products[1]}'");
    }

    /// <summary>Both queries could find it. It must not be tried, or counted as failing, twice in a run.</summary>
    [Fact]
    public async Task AnOverdueOrderOfAnInactiveShop_IsTriedOncePerRun()
    {
        var order = await NewOrderAsync(Now, await NewShopAsync(active: false));
        await TakeSettleKeyAsync(order);
        await using var host = new ExpiryHost(fixture.Database, Now);
        var run = await host.RunAsync();
        Assert.Equal(1, run.Candidates);
        Assert.Equal([order.Id], run.Failed);
    }

    // ---------------------------------------------------------------- shutdown and restart

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AShutdownDuringABatch_LeavesNoOrderHalfDone_AndTheNextProcessGoesOn(bool insideTheNextTransaction)
    {
        var orders = new List<TestOrder>();
        for (var i = 0; i < 3; i++) orders.Add(await NewOrderAsync(Now.AddMinutes(i - 5)));
        using var shutdown = new CancellationTokenSource();
        await using (var host = new ExpiryHost(fixture.Database, Now))
        {
            if (insideTheNextTransaction) host.Committed = () => host.Starting = () => { shutdown.Cancel(); return Task.CompletedTask; };
            else host.Committed = shutdown.Cancel;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.RunAsync(cancellationToken: shutdown.Token));
            Assert.Single(host.Logged(3213));
            Assert.Empty(host.Logged(3214));
        }
        await AssertClosedOnceAsync(orders[0]);
        foreach (var order in orders.Skip(1)) Assert.Equal(OrderStatus.Pending, (await OrderAsync(order)).Status);

        await using var restarted = new ExpiryHost(fixture.Database, Now);
        var run = await restarted.RunAsync();
        Assert.Equal((2, 2), (run.Candidates, run.Closed));
        foreach (var order in orders) await AssertClosedOnceAsync(order);
    }

    [Fact]
    public async Task ARestartBetweenTwoRuns_ReleasesNothingTwice()
    {
        var order = await NewOrderAsync(Now);
        await using (var host = new ExpiryHost(fixture.Database, Now)) Assert.Equal(1, (await host.RunAsync()).Closed);
        var after = await StateAsync(order);
        await using (var host = new ExpiryHost(fixture.Database, Now.AddDays(1))) Assert.Equal(0, (await host.RunAsync()).Candidates);
        Assert.Equal(after, await StateAsync(order));
        await AssertClosedOnceAsync(order);
    }

    // ---------------------------------------------------------------- lists, log, account

    /// <summary>Pages of two, at most five for each list. Most deadlines are equal, so the id decides.</summary>
    [Fact]
    public async Task TheLists_AreReadInPages_InOrder_UpToTheLimit()
    {
        var due = new List<TestOrder> { await NewOrderAsync(Now.AddMinutes(-1)) };
        for (var i = 0; i < 6; i++) due.Add(await NewOrderAsync(Now));
        var shop = await NewShopAsync(active: false);
        var inactive = new List<TestOrder>();
        for (var i = 0; i < 6; i++) inactive.Add(await NewOrderAsync(Later, shop));
        var limits = new ReservationExpiryLimits(2, 5);
        await using var host = new ExpiryHost(fixture.Database, Now);

        var run = await host.RunAsync(limits);

        Assert.Equal((10, 10), (run.Candidates, run.Closed));
        Assert.Equal(Now, run.OldestOverdueAtUtc);
        foreach (var (orders, cause) in new[] { (due.Take(1).Concat(due.Skip(1).OrderBy(order => order.Id.ToString(), StringComparer.Ordinal)), "expire"), (inactive.OrderBy(order => order.Id.ToString(), StringComparer.Ordinal), "shop-inactive") })
        {
            foreach (var order in orders.Take(5)) await AssertClosedOnceAsync(order, cause);
            foreach (var order in orders.Skip(5)) Assert.Equal(OrderStatus.Pending, (await OrderAsync(order)).Status);
        }
        var rest = await host.RunAsync(limits);
        Assert.Equal((3, 3), (rest.Candidates, rest.Closed));
        Assert.Null(rest.OldestOverdueAtUtc);
    }

    [Fact]
    public async Task ARun_LogsOneCorrelationIdWithItsCounts_AndNothingAboutTheCustomer()
    {
        var closed = await NewOrderAsync(Now);
        await TakeSettleKeyAsync(await NewOrderAsync(Now));
        await using var host = new ExpiryHost(fixture.Database, Now);
        var run = await host.RunAsync();
        Assert.Equal($"Reservation expiry finished: 2 candidates, 1 closed, 0 skipped, 1 failed. Correlation id: {run.CorrelationId}.", Assert.Single(host.Logged(3211)).Message);
        Assert.All(host.Entries, entry => Assert.Contains(run.CorrelationId, entry.Message, StringComparison.Ordinal));
        var text = string.Join('\n', host.Entries.Select(entry => $"{entry.Message} {entry.Exception}"));
        Assert.DoesNotContain(fixture.Customer.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("+9196", text, StringComparison.Ordinal);
        await AssertClosedOnceAsync(closed, correlationId: run.CorrelationId);
        Assert.NotEqual(run.CorrelationId, (await host.RunAsync()).CorrelationId);
    }

    [Fact]
    public async Task TheRuntimeAccount_HasEveryPrivilegeTheWorkerNeeds()
    {
        await using var root = await GrantsScript.OpenRootAsync(new MySqlConnectionStringBuilder(fixture.Database.ConnectionString) { Pooling = false }.ConnectionString);
        await GrantsScript.InstallAsync(root);
        await using var runtime = await ReservationMigrationMySqlTests.RuntimeUser.CreateAsync(root, fixture.Database);
        await runtime.GrantAsync();
        var (due, inactive) = (await NewOrderAsync(Now), await NewOrderAsync(Later, await NewShopAsync(active: false)));
        await using (var host = new ExpiryHost(fixture.Database, Now, runtime.ConnectionString)) Assert.Equal(2, (await host.RunAsync()).Closed);
        await AssertClosedOnceAsync(due);
        await AssertClosedOnceAsync(inactive, "shop-inactive");
    }

    // ---------------------------------------------------------------- helpers

    private sealed record TestOrder(Guid Id, Guid Shop, Guid[] Products);

    private Task<OrderActionDto> ActAsync(IOrderActionService service, string action, TestOrder order) => action switch
    {
        "confirm" => service.ConfirmAsync(AsAdmin, order.Id, "o1", "k-1"),
        "staff" => service.CancelAsync(AsAdmin, order.Id, OutOfStock, "o1", "k-1"),
        _ => service.CancelByCustomerAsync(AsCustomer, order.Id, "k-1")
    };

    /// <summary>The worker holds its locks just before the commit until the other action waits for the order.</summary>
    private async Task<string> WorkerFirstAsync(Func<Task<string>> other)
    {
        await using var host = new ExpiryHost(fixture.Database, Now);
        Task<string>? waiting = null;
        host.Committing = async _ =>
        {
            waiting = Task.Run(other);
            await WaitForLockWaitAsync("orders");
        };
        Assert.Equal(1, (await host.RunAsync()).Closed);
        return await waiting!;
    }

    private async Task WaitForLockWaitAsync(string table)
    {
        await using var connection = await fixture.Database.OpenAsync();
        for (var watch = Stopwatch.StartNew(); watch.Elapsed < TimeSpan.FromSeconds(20); await Task.Delay(20))
            if (await ShopMigrationKit.ScalarAsync(connection, $"SELECT COUNT(*) FROM performance_schema.data_locks WHERE `OBJECT_SCHEMA` = DATABASE() AND `OBJECT_NAME` = '{table}' AND `LOCK_STATUS` = 'WAITING'") != "0") return;
        throw new TimeoutException($"Nothing waited for {table}.");
    }

    private static int ErrorNumber(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
            if (current is MySqlException error) return error.Number;
        return 0;
    }

    private static async Task RunAsync(MySqlConnection connection, MySqlTransaction transaction, string sql)
    {
        await using var command = new MySqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync();
    }

    private async Task SqlAsync(string sql)
    {
        await using var connection = await fixture.Database.OpenAsync();
        await ReservationWorld.RunAsync(connection, sql);
    }

    private Task SetActiveAsync(Guid shop, bool active) => SqlAsync($"UPDATE `pooja_shops` SET `IsActive` = {(active ? 1 : 0)} WHERE `Id` = '{shop}'");

    private async Task<Guid> NewShopAsync(bool active)
    {
        var shop = Guid.NewGuid();
        var created = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddMinutes(-5));
        await using var db = fixture.Database.CreateContext();
        db.PoojaShops.Add(new PoojaShopRecord { Id = shop, OperatedBy = ShopOperatedBy.Dharma, Name = "Expiry shop", IsActive = active, CreatedAtUtc = created, UpdatedAtUtc = created });
        await db.SaveChangesAsync();
        return shop;
    }

    /// <summary>In ascending order, as they are locked.</summary>
    private async Task<Guid[]> NewProductsAsync(Guid shop, int onHand = 10)
    {
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() }.Order().ToArray();
        await using var db = fixture.Database.CreateContext();
        var category = await db.ProductCategories.Select(row => row.Id).FirstAsync();
        var opened = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddMinutes(-10));
        foreach (var id in ids)
            db.Products.Add(new ProductRecord
            {
                Id = id, PoojaShopId = shop, CategoryId = category, Name = "Diya", Sku = $"SKU-{id:N}", Price = 100m, Currency = "INR", IsActive = true, IsAvailable = true,
                ApprovalStatus = ProductApprovalStatus.Approved, CreatedAtUtc = opened, UpdatedAtUtc = opened
            });
        await db.SaveChangesAsync();
        foreach (var id in ids)
        {
            db.InventoryItems.Add(new InventoryItemRecord { ProductId = id, OnHandQuantity = onHand, Unit = InventoryUnit.Piece, LastMovementNumber = 1, CreatedAtUtc = opened, UpdatedAtUtc = opened });
            db.InventoryMovements.Add(new InventoryMovementRecord
            {
                Id = Guid.NewGuid(), ProductId = id, ShopId = shop, MovementNumber = 1, Type = InventoryMovementType.OpeningStock, OnHandDelta = onHand, OnHandAfter = onHand, ActorType = InventoryActorType.Admin,
                ActorUserId = Guid.NewGuid(), RequestKey = "client:opening", RequestLine = 1, RequestFingerprint = "f", CorrelationId = "seed", OccurredAtUtc = opened
            });
        }
        await db.SaveChangesAsync();
        return ids;
    }

    /// <summary>Two lines, 2 and 3 units. <paramref name="held"/>: with reserved stock, as checkout will do in stage C.</summary>
    private async Task<TestOrder> NewOrderAsync(DateTimeOffset? deadline, Guid? shop = null, OrderStatus status = OrderStatus.Pending, bool held = true, Guid[]? products = null)
    {
        var order = new TestOrder(Guid.NewGuid(), shop ?? fixture.Shop, products ?? await NewProductsAsync(shop ?? fixture.Shop));
        await using var db = fixture.Database.CreateContext();
        var created = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        db.Orders.Add(new OrderRecord
        {
            Id = order.Id, OrderNumber = $"OE-{order.Id:N}"[..32], CustomerId = fixture.Customer, ShopId = order.Shop, Status = status, Currency = "INR", Subtotal = 500m, TotalAmount = 500m,
            CreatedAtUtc = created, UpdatedAtUtc = created, Version = 1
        });
        await db.SaveChangesAsync();
        // Against the order of the locks.
        foreach (var (product, quantity) in new[] { (order.Products[1], 3), (order.Products[0], 2) })
            db.OrderItems.Add(new OrderItemRecord { Id = Guid.NewGuid(), OrderId = order.Id, ProductId = product, ProductNameSnapshot = "Diya", SkuSnapshot = "SKU", Quantity = quantity, UnitPrice = 100m, LineTotal = 100m * quantity });
        db.OrderStatusHistory.Add(new OrderStatusHistoryRecord { Id = Guid.NewGuid(), OrderId = order.Id, ToStatus = OrderStatus.Pending, Actor = "customer", CreatedAtUtc = created });
        await db.SaveChangesAsync();
        if (held) await OrderStockSeed.HoldAsync(db, order.Id, deadline);
        return order;
    }

    /// <summary>The request key of the settlement is taken on the second product, as no service would do. Every attempt to release the order fails.</summary>
    private async Task TakeSettleKeyAsync(TestOrder order)
    {
        await using var db = fixture.Database.CreateContext();
        var item = await db.InventoryItems.SingleAsync(row => row.ProductId == order.Products[1]);
        item.OnHandQuantity++;
        item.LastMovementNumber++;
        db.InventoryMovements.Add(new InventoryMovementRecord
        {
            Id = Guid.NewGuid(), ProductId = order.Products[1], ShopId = order.Shop, MovementNumber = item.LastMovementNumber, Type = InventoryMovementType.Receipt, OnHandBefore = 10, OnHandDelta = 1, OnHandAfter = 11,
            ReservedAfter = item.ReservedQuantity, ActorType = InventoryActorType.System, RequestKey = InventoryOrderRequest.SettleKey(order.Id), RequestLine = 1, RequestFingerprint = "f", CorrelationId = "raw", OccurredAtUtc = Now
        });
        await db.SaveChangesAsync();
    }

    private async Task<OrderRecord> OrderAsync(TestOrder order)
    {
        await using var db = fixture.Database.CreateContext();
        return await db.Orders.AsNoTracking().SingleAsync(row => row.Id == order.Id);
    }

    private async Task<List<InventoryMovementRecord>> SettledAsync(TestOrder order)
    {
        await using var db = fixture.Database.CreateContext();
        return await db.InventoryMovements.AsNoTracking().Where(row => row.OrderId == order.Id && row.Type != InventoryMovementType.Reserved).OrderBy(row => row.OrderQuantity).ToListAsync();
    }

    private async Task<List<(int OnHand, int Reserved)>> BalancesAsync(Guid[] products)
    {
        await using var db = fixture.Database.CreateContext();
        return (await db.InventoryItems.AsNoTracking().Where(row => products.Contains(row.ProductId)).ToListAsync()).Select(row => (row.OnHandQuantity, row.ReservedQuantity)).ToList();
    }

    /// <summary>Everything stored about the order and the stock of its products.</summary>
    private async Task<string> StateAsync(TestOrder order)
    {
        await using var connection = await fixture.Database.OpenAsync();
        var list = string.Join(", ", order.Products.Select(product => $"'{product}'"));
        var rows = new List<string>();
        foreach (var sql in new[]
                 {
                     $"SELECT * FROM `orders` WHERE `Id` = '{order.Id}'",
                     $"SELECT * FROM `order_status_history` WHERE `OrderId` = '{order.Id}' ORDER BY `Id`",
                     $"SELECT * FROM `order_action_requests` WHERE `OrderId` = '{order.Id}' ORDER BY `Id`",
                     $"SELECT * FROM `inventory_items` WHERE `ProductId` IN ({list}) ORDER BY `ProductId`",
                     $"SELECT * FROM `inventory_movements` WHERE `ProductId` IN ({list}) ORDER BY `Id`",
                     $"SELECT * FROM `inventory_reservations` WHERE `OrderId` = '{order.Id}' ORDER BY `OrderItemId`"
                 })
            rows.AddRange((await ShopMigrationKit.RowsAsync(connection, sql)).Select(row => string.Join('|', row)));
        return string.Join('\n', rows);
    }

    /// <summary>One new version, history row and action, and one ledger entry per line, all by the system and with the same correlation id.</summary>
    private async Task AssertClosedOnceAsync(TestOrder order, string cause = "expire", string? correlationId = null, int otherActions = 0)
    {
        var (reason, ledgerReason) = cause == "expire" ? ("reservation_expired", "reservation_expired") : ("shop_inactive", "order_cancelled");
        var row = await OrderAsync(order);
        Assert.Equal((OrderStatus.Cancelled, 2L), (row.Status, row.Version));
        Assert.Null(row.ReservationExpiresAtUtc);
        await using var db = fixture.Database.CreateContext();
        var history = await db.OrderStatusHistory.AsNoTracking().Where(entry => entry.OrderId == order.Id).OrderBy(entry => entry.CreatedAtUtc).ToListAsync();
        Assert.Equal(2, history.Count);
        Assert.Equal((OrderStatus.Pending, OrderStatus.Cancelled, "system", reason), (history[1].FromStatus, history[1].ToStatus, history[1].Actor, history[1].Reason));
        var actions = await db.OrderActionRequests.AsNoTracking().Where(entry => entry.OrderId == order.Id).ToListAsync();
        Assert.Equal(1 + otherActions, actions.Count);
        var action = Assert.Single(actions, entry => entry.Operation == "expire");
        Assert.Equal(($"system:{cause}", "System", reason, 2L), (action.RequestKey, action.ActorType, action.ReasonCode, action.ResultVersion));
        Assert.Null(action.ActorUserId);
        Assert.Equal(history[1].Id, action.StatusHistoryId);
        if (correlationId is not null) Assert.Equal(correlationId, action.CorrelationId);
        var settled = await SettledAsync(order);
        Assert.Equal([(order.Products[0], -2, 0), (order.Products[1], -3, 0)], settled.Select(entry => (entry.ProductId, entry.ReservedDelta, entry.OnHandDelta)));
        Assert.All(settled, entry =>
        {
            Assert.Equal((InventoryMovementType.Released, InventoryActorType.System, ledgerReason, $"order:{order.Id:N}:settle"), (entry.Type, entry.ActorType, entry.ReasonCode, entry.RequestKey));
            Assert.Equal((action.CorrelationId, row.UpdatedAtUtc), (entry.CorrelationId, entry.OccurredAtUtc));
            Assert.Null(entry.ActorUserId);
        });
        // The system's change is not audited. A refused confirmation is.
        var target = order.Id.ToString();
        Assert.All(await db.AdminAuditEvents.AsNoTracking().Where(entry => entry.TargetId == target).ToListAsync(), entry => Assert.Equal(AdminAuditOutcome.Denied, entry.Outcome));
    }
}
