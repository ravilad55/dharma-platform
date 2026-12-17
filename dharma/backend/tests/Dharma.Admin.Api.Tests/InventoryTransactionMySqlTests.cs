using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using Dharma.Infrastructure.Auditing;
using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace Dharma.Admin.Api.Tests;

/// <summary>One migrated dharma_it_invtx_* database on the isolated test server (port 3307). Dropped at the end.</summary>
public sealed class InventoryTransactionFixture : IAsyncLifetime
{
    internal MigrationDatabase Database { get; } = MigrationDatabase.CreateNew("invtx");
    internal PreMigrationSeed Seeded { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await Database.MigrateToAsync(ShopMigrationKit.PreviousMigration);
        Seeded = await PreMigrationData.SeedAsync(Database, withSeedShop: true);
        await Database.MigrateToAsync(null);
    }

    public async Task DisposeAsync() => await Database.DisposeAsync();
}

/// <summary>
/// Inventory step 2, part 3A: the transaction with real locks, deadlocks, timeouts, triggers and cut connections. The operations
/// themselves do not exist yet, so a minimal receipt, opening and count stand in for them. No API is started.
/// </summary>
public sealed class InventoryTransactionMySqlTests(InventoryTransactionFixture fixture) : IClassFixture<InventoryTransactionFixture>
{
    private const int Start = 10;

    [Fact]
    public async Task TheTransaction_IsReadCommitted_AndLocksTheShopSharedThenTheInventoryRowExclusively()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        List<string[]> locks = [], transactions = [];

        await host.RunAsync(Receipt(product), transaction =>
        {
            // Seen from outside, while the transaction is open.
            using var observer = fixture.Database.OpenAsync().GetAwaiter().GetResult();
            locks = ShopMigrationKit.RowsAsync(observer,
                "SELECT `OBJECT_NAME`, `LOCK_TYPE`, `LOCK_MODE` FROM performance_schema.data_locks WHERE `OBJECT_SCHEMA` = DATABASE() ORDER BY `OBJECT_NAME` DESC, `LOCK_TYPE` DESC").GetAwaiter().GetResult();
            transactions = ShopMigrationKit.RowsAsync(observer,
                "SELECT DISTINCT t.`trx_isolation_level` FROM information_schema.INNODB_TRX t JOIN performance_schema.data_locks l ON l.`ENGINE_TRANSACTION_ID` = t.`trx_id` WHERE l.`OBJECT_SCHEMA` = DATABASE()").GetAwaiter().GetResult();
            Receive(transaction);
        });

        Assert.Equal([["READ COMMITTED"]], transactions);
        // Exactly one row each, without gaps, so neighbouring products are not blocked.
        Assert.Equal([["pooja_shops", "TABLE", "IS"], ["pooja_shops", "RECORD", "S,REC_NOT_GAP"], ["inventory_items", "TABLE", "IX"], ["inventory_items", "RECORD", "X,REC_NOT_GAP"]], locks);

        // The same order in the statements, and the inventory row is not read before its lock.
        string[] expected = ["innodb_lock_wait_timeout", "`pooja_shops`", "`products`", "`inventory_items`", "`inventory_movements`"];
        Assert.Equal(expected, host.Statements.Take(5).Select((sql, index) => sql.Contains(expected[index], StringComparison.Ordinal) ? expected[index] : sql));
        Assert.EndsWith("FOR SHARE", host.Statements[1].TrimEnd(), StringComparison.Ordinal);
        Assert.EndsWith("FOR UPDATE", host.Statements[3].TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSettings_DoNotLeakToTheNextUserOfThePooledConnection()
    {
        var product = await AddProductAsync();
        var single = new MySqlConnectionStringBuilder(fixture.Database.ConnectionString) { MaximumPoolSize = 1 }.ConnectionString;
        await using var host = new Host(fixture.Database, single);
        const string settings = "SELECT CAST(CONNECTION_ID() AS CHAR), CAST(@@session.innodb_lock_wait_timeout AS CHAR), @@session.transaction_isolation";

        await host.RunAsync(Receipt(product), Receive);

        // Opened through EF: Pomelo adds options to the connection string, so another string would use another pool.
        await using var scope = host.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<DharmaDbContext>().Database;
        await database.OpenConnectionAsync();
        var next = Assert.Single(await ShopMigrationKit.RowsAsync((MySqlConnection)database.GetDbConnection(), settings));
        // The same connection on the server, with its defaults again.
        Assert.Equal([Assert.Single(host.Connections).ToString(System.Globalization.CultureInfo.InvariantCulture), "50", "REPEATABLE-READ"], next);
    }

    [Fact]
    public async Task TheStore_RefusesToWorkWithoutItsTransaction_OrWithARecordLoadedBeforeTheLock()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IInventoryStore>();
        var boundary = scope.ServiceProvider.GetRequiredService<ITransactionBoundary>();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.LockShopAsync(fixture.Seeded.PartnerShopId, default));
        // MySQL's default level, as every other caller of the boundary uses it.
        await Assert.ThrowsAsync<InvalidOperationException>(() => boundary.ExecuteAsync(ct => store.LockInventoryAsync(product, ct)));
        await db.InventoryItems.SingleAsync(item => item.ProductId == product);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            boundary.ExecuteAsync(ct => store.LockInventoryAsync(product, ct), InventoryTransactionRunner.Settings));
        Assert.Contains("before it is locked", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASuccess_SavesBalanceMovementAndAuditTogether_AndARepetitionReturnsTheSameAndWritesNothing()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);

        var first = await host.RunAsync(Receipt(product), Receive);
        await host.RunAsync(Receipt(product, key: "later"), Receive);
        var before = await StateAsync(product);
        var repeated = await host.RunAsync(Receipt(product), NeverDecided);

        Assert.Equal((Start + 2, 0, false), (first.OnHand, first.Reserved, first.IsReplay));
        // Read back from MySQL, every value is the one that was returned first, also the time to the microsecond.
        Assert.Equal(first with { IsReplay = true }, repeated);
        Assert.Equal(new State(Start + 4, 3, Movements: 2, Counts: 0, "Succeeded,Succeeded"), before);
        Assert.Equal(before, await StateAsync(product));
    }

    [Fact]
    public async Task Counts_AreFoundAgain_WithAndWithoutADifference()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);

        foreach (var (counted, key) in new[] { (Start, "same"), (Start - 3, "less") })
        {
            var first = await host.RunAsync(CountOf(product, counted, key), transaction => Count(transaction, counted));
            Assert.Equal(first with { IsReplay = true }, await host.RunAsync(CountOf(product, counted, key), NeverDecided));
            Assert.Equal((counted, counted == Start), (first.OnHand, first.Recording.Movement is null));
        }

        Assert.Equal(new State(Start - 3, 2, Movements: 1, Counts: 2, "Succeeded,Succeeded"), await StateAsync(product));
    }

    [Fact]
    public async Task TheSameKeyWithAnotherPayload_IsAConflict_AndChangesNothing()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        await host.RunAsync(Receipt(product), Receive);

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => host.RunAsync(Receipt(product, quantity: 3), Receive));

        Assert.Equal(("idempotency_conflict", 409), (error.Code, error.Status));
        Assert.Equal(new State(Start + 2, 2, Movements: 1, Counts: 0, "Succeeded,Denied:idempotency_conflict"), await StateAsync(product));
    }

    [Fact]
    public async Task SimultaneousDuplicates_WriteOneMovement_AndAllGetTheSameResult()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => host.RunAsync(Receipt(product), Receive))));

        Assert.Single(results, result => !result.IsReplay);
        Assert.Single(results.Select(result => result with { IsReplay = false }).Distinct());
        Assert.Equal(new State(Start + 2, 2, Movements: 1, Counts: 0, "Succeeded"), await StateAsync(product));
    }

    /// <summary>The inventory record does not exist yet, so there is no row to lock: here the unique keys decide.</summary>
    [Fact]
    public async Task SimultaneousOpenings_CreateOneRecord_ForTheSameKeyAndForDifferentKeys()
    {
        await using var host = new Host(fixture.Database);

        var sameKey = await AddProductAsync(configured: false);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => host.RunAsync(Opening(sameKey, "one"), Open))));
        Assert.Single(results, result => !result.IsReplay);
        Assert.Single(results.Select(result => result with { IsReplay = false }).Distinct());
        Assert.Equal(new State(5, 1, Movements: 1, Counts: 0, "Succeeded"), await StateAsync(sameKey));

        var differentKeys = await AddProductAsync(configured: false);
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(number => Task.Run(async () =>
        {
            try { return (await host.RunAsync(Opening(differentKeys, $"k{number}"), Open)).IsReplay ? "replay" : "opened"; }
            catch (CatalogAdminException refusal) { return refusal.Code; }
        })));
        Assert.Equal(7, answers.Count(answer => answer == "inventory_already_configured"));
        Assert.Single(answers, "opened");
        Assert.Equal((5, 1, 1), (await StateAsync(differentKeys)) is var state ? (state.OnHand, state.LastMovementNumber, state.Movements) : default);
    }

    /// <summary>
    /// Forces the race that the test above only makes likely: a second opening inserts while the first is not committed yet. MySQL then
    /// reports a duplicate key, and the next attempt finds the record.
    /// </summary>
    [Fact]
    public async Task ADuplicateKeyFromMySql_IsRepeated_AndTheNextAttemptSeesTheOtherRequest()
    {
        var product = await AddProductAsync(configured: false);
        await using var host = new Host(fixture.Database);
        await using var other = await fixture.Database.OpenAsync();
        MySqlTransaction? open = null;
        Task? release = null;
        var decisions = 0;

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => host.RunAsync(Opening(product, "second"), transaction =>
        {
            if (++decisions == 1)
            {
                Assert.Null(transaction.Inventory);
                open = other.BeginTransaction();
                Execute(other, open, $"INSERT INTO `inventory_items` (`ProductId`, `OnHandQuantity`, `ReservedQuantity`, `Unit`, `LastMovementNumber`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{product}', 7, 0, 'Pack', 0, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))");
                release = Task.Run(async () => { await WaitForLockWaitAsync(); await open.CommitAsync(); });
            }
            Open(transaction);
        }));
        await release!;

        Assert.Equal("inventory_already_configured", error.Code);
        Assert.Equal(2, decisions);
        Assert.IsType<DuplicateKeyException>(Assert.Single(host.Repeated));
        Assert.Equal(new State(7, 0, Movements: 0, Counts: 0, "Denied:inventory_already_configured"), await StateAsync(product));
        host.AssertFreshContexts(2);
    }

    [Fact]
    public async Task SimultaneousDifferentReceipts_AreAllApplied_OneAfterTheOther()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(number => Task.Run(() => host.RunAsync(Receipt(product, key: $"k{number}"), Receive))));

        Assert.Equal(Enumerable.Range(2, 10), results.Select(result => result.Recording.Movement!.Number).Order());
        // Every movement starts where the one before ended, and every version is new.
        Assert.All(results, result => Assert.Equal(Start + 2 * (result.Recording.Movement!.Number - 1), result.OnHand));
        Assert.Equal(10, results.Select(result => result.VersionUtc).Distinct().Count());
        var state = await StateAsync(product);
        Assert.Equal((Start + 20, 11, 10), (state.OnHand, state.LastMovementNumber, state.Movements));
    }

    /// <summary>A real deadlock: the other transaction takes the rows in the wrong order and has written more, so MySQL ends ours.</summary>
    [Fact]
    public async Task ADeadlock_IsRepeatedWithAFreshContext_AndAppliedOnce()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        await using var other = await fixture.Database.OpenAsync();
        await using var wrongOrder = await other.BeginTransactionAsync();
        Execute(other, wrongOrder, $"UPDATE `inventory_items` SET `OnHandQuantity` = `OnHandQuantity` + 100 WHERE `ProductId` = '{product}'");

        var running = Task.Run(() => host.RunAsync(Receipt(product), Receive));
        await WaitForLockWaitAsync();
        Execute(other, wrongOrder, $"UPDATE `pooja_shops` SET `City` = 'Pune' WHERE `Id` = '{fixture.Seeded.PartnerShopId}'");
        await wrongOrder.CommitAsync();
        var result = await running;

        Assert.Equal(MySqlErrorCode.LockDeadlock, MySqlCodeOf(Assert.IsType<LockConflictException>(Assert.Single(host.Repeated))));
        // The repetition calculated from the number that the other transaction had saved.
        Assert.Equal((Start + 102, false), (result.OnHand, result.IsReplay));
        Assert.Equal(new State(Start + 102, 2, Movements: 1, Counts: 0, "Succeeded"), await StateAsync(product));
        host.AssertFreshContexts(2);
    }

    [Fact]
    public async Task ALockTimeout_IsRepeated_AndTheOperationSucceedsOnceTheRowIsFree()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        await using var holder = await HoldInventoryAsync(product);
        host.OnRepeat = holder.Release;

        var result = await host.RunAsync(Receipt(product), Receive);

        Assert.Equal(MySqlErrorCode.LockWaitTimeout, MySqlCodeOf(Assert.IsType<LockConflictException>(Assert.Single(host.Repeated))));
        Assert.Equal(Start + 2, result.OnHand);
        host.AssertFreshContexts(2);
    }

    [Fact]
    public async Task ARowThatStaysLocked_IsAnsweredAsBusyAfterThreeShortWaits_AndNothingIsSaved()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        CatalogAdminException error;
        var watch = Stopwatch.StartNew();
        await using (await HoldInventoryAsync(product))
            error = await Assert.ThrowsAsync<CatalogAdminException>(() => host.RunAsync(Receipt(product), Receive));

        Assert.Equal(("inventory_busy", 409), (error.Code, error.Status));
        // Three waits of 5 seconds. With MySQL's default of 50 seconds one wait alone would take longer than this limit.
        Assert.InRange(watch.Elapsed.TotalSeconds, 14, 45);
        host.AssertFreshContexts(3);
        Assert.Equal(new State(Start, 1, Movements: 0, Counts: 0, "Failed:inventory_busy"), await StateAsync(product));
    }

    /// <summary>
    /// The change was saved, its confirmation was lost, and the repetition meets a locked row. The answer must not deny what was saved,
    /// and must ask for the same key: a new one would add the stock a second time.
    /// </summary>
    [Fact]
    public async Task ABusyAnswerAfterALostConfirmation_AsksForTheSameKey_WhichThenReturnsTheOriginalResult()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        host.Committed = _ => throw new IOException("The confirmation was lost.");
        host.OnRepeat = () => host.ConnectionsFail = true;
        Assert.Equal("inventory_outcome_unknown", (await Assert.ThrowsAsync<CatalogAdminException>(() => host.RunAsync(Receipt(product), Receive))).Code);
        (host.Committed, host.OnRepeat, host.ConnectionsFail) = (null, null, false);

        CatalogAdminException busy;
        await using (await HoldInventoryAsync(product))
            busy = await Assert.ThrowsAsync<CatalogAdminException>(() => host.RunAsync(Receipt(product), Receive));
        var repeated = await host.RunAsync(Receipt(product), NeverDecided);

        Assert.Equal(("inventory_busy", 409), (busy.Code, busy.Status));
        Assert.Equal("This stock is being changed by someone else right now. Send the same request again with the same Idempotency-Key.", busy.Message);
        Assert.Equal((true, Start + 2), (repeated.IsReplay, repeated.OnHand));
        Assert.Equal(new State(Start + 2, 2, Movements: 1, Counts: 0, "Succeeded,Failed:inventory_busy"), await StateAsync(product));
    }

    [Fact]
    public async Task AMovementThatDoesNotFitTheOperation_IsRefusedBeforeAnythingIsWritten()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.RunAsync(Receipt(product), transaction =>
            transaction.Record(InventoryStock.WriteOff(transaction.Balance, InventoryMovementType.Damage, 1, InventoryReasons.Damaged).Change)));

        Assert.DoesNotContain(host.Statements, sql => sql.Contains("INSERT INTO `inventory_movements`", StringComparison.Ordinal));
        Assert.Equal(new State(Start, 1, Movements: 0, Counts: 0, "Failed:unexpected_error"), await StateAsync(product));
    }

    /// <summary>
    /// Other projects cannot call the store at all. This is what stops a call that reaches it anyway: inside a correct transaction, with
    /// the locks taken, and with every way in which the rows could disagree.
    /// </summary>
    [Fact]
    public async Task TheStore_SavesNoStockThatItsRecordsDoNotExplain()
    {
        var (product, neighbour) = (await AddProductAsync(), await AddProductAsync());
        var (shop, otherShop) = (fixture.Seeded.PartnerShopId, Guid.Parse(ShopMigrationKit.SeedShopId));
        await using var host = new Host(fixture.Database);
        var now = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddMinutes(1));
        var movement = new InventoryMovementEntry(Guid.NewGuid(), product, shop, 2, InventoryMovementType.Adjustment, InventoryReasons.StockCount, Start, 12, 0, null, null,
            InventoryActorType.Partner, fixture.Seeded.PartnerOwnerId, "client:direct", "f", "c", now);
        var balance = new InventoryBalanceUpdate(product, new StockBalance(12, 0), 2, now, null);
        var count = new InventoryStockCountEntry(Guid.NewGuid(), product, shop, movement.Id, Start, 12, 0, now, null,
            InventoryActorType.Partner, fixture.Seeded.PartnerOwnerId, "client:direct", "f", "c", now);

        async Task StageAsync(InventoryBalanceUpdate? newBalance, InventoryMovementEntry? newMovement, InventoryStockCountEntry? newCount,
            bool lockShop = true, bool lockInventory = true, bool audit = true, bool inEarlierTransaction = false)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IInventoryStore>();
            var boundary = scope.ServiceProvider.GetRequiredService<ITransactionBoundary>();
            async Task LockAsync(CancellationToken ct)
            {
                if (lockShop) await store.LockShopAsync(shop, ct);
                if (lockInventory) await store.LockInventoryAsync(product, ct);
            }
            if (inEarlierTransaction) await boundary.ExecuteAsync(LockAsync, InventoryTransactionRunner.Settings);
            await boundary.ExecuteAsync(async ct =>
            {
                if (!inEarlierTransaction) await LockAsync(ct);
                if (audit) scope.ServiceProvider.GetRequiredService<IAdminAuditTrail>().Stage(AdminAuditEntry.Create(
                    AuditActor.SystemOperator(), "inventory.stock.count", "inventory", product.ToString(), AdminAuditOutcome.Succeeded, now));
                store.Stage(newBalance, new InventoryRecording(newMovement, newCount));
            }, InventoryTransactionRunner.Settings);
        }

        var unchanged = await StateAsync(product);
        async Task RefusedAsync(string reason, Func<Task> stage)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(stage);
            Assert.Contains(reason, error.Message, StringComparison.Ordinal);
            Assert.Equal(unchanged, await StateAsync(product));
        }

        // The call from the review: a balance of 99 without any movement.
        await RefusedAsync("recorded as", () => StageAsync(balance with { Balance = new StockBalance(99, 0) }, null, null));
        await RefusedAsync("exactly when", () => StageAsync(balance, null, count with { MovementId = null, CountedQuantity = Start }));
        await RefusedAsync("exactly when", () => StageAsync(null, movement, null));
        await RefusedAsync("not the one", () => StageAsync(balance with { Balance = new StockBalance(99, 0) }, movement, null));
        await RefusedAsync("not the one", () => StageAsync(balance with { ProductId = neighbour }, movement, null));
        await RefusedAsync("not the one", () => StageAsync(balance with { VersionUtc = now.AddSeconds(1) }, movement, null));
        await RefusedAsync("does not continue", () => StageAsync(balance, movement with { OnHandBefore = 11 }, null));
        await RefusedAsync("does not continue", () => StageAsync(balance, movement with { Reserved = 1 }, null));
        await RefusedAsync("does not continue", () => StageAsync(balance, movement with { Number = 3 }, null));
        await RefusedAsync("The unit is set", () => StageAsync(balance with { Configuration = new InventoryConfiguration(InventoryUnit.Pack, null) }, movement, null));
        // A count and its movement: the same product, shop, quantity and id.
        await RefusedAsync("another count", () => StageAsync(balance, movement, count with { ProductId = neighbour }));
        await RefusedAsync("another count", () => StageAsync(balance, movement, count with { ShopId = otherShop }));
        await RefusedAsync("another count", () => StageAsync(balance, movement, count with { MovementId = Guid.NewGuid() }));
        await RefusedAsync("does not fit", () => StageAsync(balance, movement, count with { CountedQuantity = 11 }));
        await RefusedAsync("does not fit", () => StageAsync(balance, movement, count with { ExpectedQuantity = 11 }));
        // Locks, also those of an earlier transaction, and the shop without a difference, which the database does not check.
        await RefusedAsync("must be locked", () => StageAsync(balance, movement, null, lockShop: false));
        await RefusedAsync("must be locked", () => StageAsync(balance, movement, null, lockInventory: false));
        await RefusedAsync("must be locked", () => StageAsync(balance, movement, null, inEarlierTransaction: true));
        await RefusedAsync("must be locked", () => StageAsync(null, null, count with { ShopId = otherShop, MovementId = null, CountedQuantity = Start }));
        await RefusedAsync("audit record", () => StageAsync(balance, movement, count, audit: false));

        // The same rows, all fitting together, are saved. So it was each single deviation that was refused.
        await StageAsync(balance, movement, count);
        Assert.Equal(new State(12, 2, Movements: 1, Counts: 1, "Succeeded"), await StateAsync(product));
    }

    [Fact]
    public async Task ASuccessAuditThatCannotBeSaved_RollsEverythingBack_AndTheKeyStaysFree()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);

        await using (await RefuseAuditAsync(product, "Succeeded"))
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => host.RunAsync(Receipt(product), Receive));
            Assert.Equal(new State(Start, 1, Movements: 0, Counts: 0, "Failed:unexpected_error"), await StateAsync(product));
            host.AssertFreshContexts(1);
        }

        Assert.False((await host.RunAsync(Receipt(product), Receive)).IsReplay);
    }

    [Fact]
    public async Task ARefusal_LeavesOnlyItsDeniedRecord_AndIsTheAnswerEvenIfThatCannotBeWritten()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        static void Refuse(InventoryTransaction transaction)
        {
            Receive(transaction);
            throw new CatalogAdminException("quantity_exceeds_stock", 409, "Too many.", audited: true);
        }

        var refusal = await Assert.ThrowsAsync<CatalogAdminException>(() => host.RunAsync(Receipt(product), Refuse));
        var audited = new State(Start, 1, Movements: 0, Counts: 0, "Denied:quantity_exceeds_stock");
        Assert.Equal(("quantity_exceeds_stock", audited), (refusal.Code, await StateAsync(product)));

        await using (await RefuseAuditAsync(product, "Denied"))
            refusal = await Assert.ThrowsAsync<CatalogAdminException>(() => host.RunAsync(Receipt(product), Refuse));

        Assert.Equal(("quantity_exceeds_stock", audited), (refusal.Code, await StateAsync(product)));
        Assert.Contains(3103, host.LoggedEvents);
        Assert.Empty(host.Repeated);
    }

    /// <summary>MySQL has saved the change, but the confirmation never arrives.</summary>
    [Fact]
    public async Task ASavedButUnconfirmedCommit_IsRecognised_AndNotAppliedAgain()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        host.Committed = attempt => { if (attempt == 1) throw new IOException("The confirmation was lost."); };

        var result = await host.RunAsync(Receipt(product), Receive);

        Assert.True(result.IsReplay);
        Assert.IsType<CommitOutcomeUnknownException>(Assert.Single(host.Repeated));
        Assert.Equal(new State(Start + 2, 2, Movements: 1, Counts: 0, "Succeeded"), await StateAsync(product));
        host.AssertFreshContexts(2);
    }

    /// <summary>The connection is cut just before the commit, so MySQL rolls back. The client sees the same kind of error.</summary>
    [Fact]
    public async Task ACommitOnABrokenConnection_IsEstablishedAsNotSaved_AndAppliedOnce()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        host.Committing = (attempt, connection) => { if (attempt == 1) Kill(connection); };

        var result = await host.RunAsync(Receipt(product), Receive);

        Assert.False(result.IsReplay);
        Assert.NotNull(MySqlCodeOf(Assert.IsType<CommitOutcomeUnknownException>(Assert.Single(host.Repeated))));
        Assert.Equal(new State(Start + 2, 2, Movements: 1, Counts: 0, "Succeeded"), await StateAsync(product));
        host.AssertFreshContexts(2);
    }

    [Fact]
    public async Task AnOutcomeThatStaysUnknown_IsAnsweredWith503_AndTheSameKeySettlesItLater()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        host.Committed = _ => throw new IOException("The confirmation was lost.");
        host.OnRepeat = () => host.ConnectionsFail = true;

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => host.RunAsync(Receipt(product), Receive));

        Assert.Equal(("inventory_outcome_unknown", 503), (error.Code, error.Status));
        Assert.Equal(2, host.Repeated.Count);
        var saved = new State(Start + 2, 2, Movements: 1, Counts: 0, "Succeeded");
        Assert.Equal(saved, await StateAsync(product));

        (host.Committed, host.OnRepeat, host.ConnectionsFail) = (null, null, false);
        Assert.True((await host.RunAsync(Receipt(product), NeverDecided)).IsReplay);
        Assert.Equal(saved, await StateAsync(product));
    }

    [Fact]
    public async Task ARequestCancelledDuringTheCommit_IsStillSaved_AndOneCancelledBeforeIsNot()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        using var during = new CancellationTokenSource();
        host.Committing = (_, _) => during.Cancel();
        Assert.False((await host.RunAsync(Receipt(product), Receive, during.Token)).IsReplay);
        // The commit itself went through; it was not cancelled and then repaired by a repetition.
        Assert.Empty(host.Repeated);
        host.Committing = null;

        using var before = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            host.RunAsync(Receipt(product, key: "cancelled"), transaction => { Receive(transaction); before.Cancel(); }, before.Token));

        Assert.Equal(new State(Start + 2, 2, Movements: 1, Counts: 0, "Succeeded"), await StateAsync(product));
    }

    /// <summary>The operation waits for a transfer that is being saved, and then sees the new owner.</summary>
    [Fact]
    public async Task AnOwnerWhoLosesTheShopMeanwhile_IsRefused()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        await using var other = await fixture.Database.OpenAsync();
        var shop = fixture.Seeded.PartnerShopId;
        await using (var transfer = await other.BeginTransactionAsync())
        {
            Execute(other, transfer, $"UPDATE `pooja_shops` SET `OperatedBy` = 'Dharma', `OwnerUserId` = NULL WHERE `Id` = '{shop}'");
            var running = Task.Run(() => host.RunAsync(Receipt(product), Receive));
            await WaitForLockWaitAsync();
            await transfer.CommitAsync();
            try
            {
                var error = await Assert.ThrowsAsync<CatalogAdminException>(() => running);
                Assert.Equal(("shop_not_found", 404), (error.Code, error.Status));
                // An administrator can still work there.
                Assert.Equal(Start + 2, (await host.RunAsync(Receipt(product, actor: InventoryActorType.Admin), Receive)).OnHand);
            }
            finally
            {
                Execute(other, null, $"UPDATE `pooja_shops` SET `OperatedBy` = 'Partner', `OwnerUserId` = '{fixture.Seeded.PartnerOwnerId}' WHERE `Id` = '{shop}'");
            }
        }

        Assert.Equal(new State(Start + 2, 2, Movements: 1, Counts: 0, "Denied:shop_not_owned,Succeeded"), await StateAsync(product));
    }

    [Fact]
    public async Task AProductOfAnotherShop_IsNotFound_AndNothingIsWritten()
    {
        var foreign = await AddProductAsync(shop: Guid.Parse(ShopMigrationKit.SeedShopId));
        await using var host = new Host(fixture.Database);

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => host.RunAsync(Receipt(foreign), Receive));

        Assert.Equal(("product_not_found", 404), (error.Code, error.Status));
        Assert.Equal(new State(Start, 1, Movements: 0, Counts: 0, "Denied:shop_not_owned"), await StateAsync(foreign));
    }

    /// <summary>The locks, the timeout setting and the writes need no more than the grants script gives the application.</summary>
    [Fact]
    public async Task TheRuntimeDatabaseUser_HasTheNecessaryPrivileges()
    {
        var product = await AddProductAsync(configured: false);
        var user = $"dharma_rt_{Guid.NewGuid():N}"[..30];
        // Test-only credential for a throwaway user on the isolated server; it is never logged.
        var password = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        await using var root = await GrantsScript.OpenRootAsync(fixture.Database.ConnectionString);
        try
        {
            await GrantsScript.InstallAsync(root);
            Execute(root, null, $"CREATE USER '{user}'@'%' IDENTIFIED BY '{password}'");
            Execute(root, null, $"CALL dharma_grant_runtime_privileges('{fixture.Database.Name}', '{user}', '%')");
            await using var host = new Host(fixture.Database, new MySqlConnectionStringBuilder(fixture.Database.ConnectionString) { UserID = user, Password = password }.ConnectionString);

            await host.RunAsync(Opening(product, "open"), Open);
            await host.RunAsync(Receipt(product), Receive);
            await host.RunAsync(CountOf(product, 6, "count"), transaction => Count(transaction, 6));

            Assert.Equal(new State(6, 3, Movements: 3, Counts: 1, "Succeeded,Succeeded,Succeeded"), await StateAsync(product));
        }
        finally
        {
            Execute(root, null, $"DROP USER IF EXISTS '{user}'@'%'");
        }
    }

    // ---- The stand-ins for the operations of the next parts

    private static void Receive(InventoryTransaction transaction) => transaction.Record(InventoryStock.Receive(transaction.Balance, 2).Change);

    private static void Open(InventoryTransaction transaction)
    {
        var decision = InventoryStock.Open(transaction.Balance, 5);
        if (!decision.IsAccepted) throw new CatalogAdminException("inventory_already_configured", 409, "Already configured.", audited: true);
        transaction.Record(decision.Change, new InventoryConfiguration(InventoryUnit.Pack, null));
    }

    private static void Count(InventoryTransaction transaction, int counted) =>
        transaction.Record(InventoryStock.Count(transaction.Balance, counted).Change, countedQuantity: counted);

    private static void NeverDecided(InventoryTransaction transaction) => Assert.Fail("A repeated request must not be decided again.");

    private InventoryCommand Receipt(Guid product, int quantity = 2, string key = "receipt", InventoryActorType actor = InventoryActorType.Partner) =>
        Command(product, InventoryOperation.Receipt, InventoryRequestFingerprint.Receipt(fixture.Seeded.PartnerShopId, product, quantity, null, null), key, actor);

    private InventoryCommand Opening(Guid product, string key) =>
        Command(product, InventoryOperation.OpeningStock, InventoryRequestFingerprint.OpeningStock(fixture.Seeded.PartnerShopId, product, InventoryUnit.Pack, 5, null, null), key);

    private InventoryCommand CountOf(Guid product, int counted, string key) =>
        Command(product, InventoryOperation.StockCount, InventoryRequestFingerprint.StockCount(fixture.Seeded.PartnerShopId, product, counted, null), key);

    private InventoryCommand Command(Guid product, InventoryOperation operation, string fingerprint, string key, InventoryActorType actor = InventoryActorType.Partner) =>
        new(new AuditActor(actor == InventoryActorType.Partner ? fixture.Seeded.PartnerOwnerId : Guid.NewGuid(), Guid.NewGuid(), "invtx"), actor,
            fixture.Seeded.PartnerShopId, product, operation, key, fingerprint);

    // ---- Database helpers

    /// <summary>A product of its own for every test, with 10 on hand unless it is not configured.</summary>
    private async Task<Guid> AddProductAsync(bool configured = true, Guid? shop = null)
    {
        await using var db = fixture.Database.CreateContext();
        var template = await db.Products.AsNoTracking().SingleAsync(product => product.Id == fixture.Seeded.PartnerProductId);
        var (id, now) = (Guid.NewGuid(), EntityVersion.Truncate(DateTimeOffset.UtcNow));
        db.Products.Add(new ProductRecord
        {
            Id = id, PoojaShopId = shop ?? fixture.Seeded.PartnerShopId, CategoryId = template.CategoryId, Name = "Inventory test", Price = 1, Currency = template.Currency,
            Sku = $"SKU-{id:N}", ApprovalStatus = template.ApprovalStatus, CreatedAtUtc = now, UpdatedAtUtc = now
        });
        if (configured)
            db.InventoryItems.Add(new InventoryItemRecord { ProductId = id, Unit = InventoryUnit.Pack, OnHandQuantity = Start, LastMovementNumber = 1, CreatedAtUtc = now, UpdatedAtUtc = now });
        await db.SaveChangesAsync();
        return id;
    }

    /// <summary>Everything that the tests expect to change together. Audits in the order they were written.</summary>
    private sealed record State(int OnHand, int LastMovementNumber, int Movements, int Counts, string Audits);

    private async Task<State> StateAsync(Guid product)
    {
        await using var db = fixture.Database.CreateContext();
        var item = await db.InventoryItems.AsNoTracking().SingleAsync(row => row.ProductId == product);
        var target = product.ToString();
        var audits = await db.AdminAuditEvents.AsNoTracking().Where(audit => audit.TargetId == target).OrderBy(audit => audit.OccurredAtUtc).ToListAsync();
        return new State(item.OnHandQuantity, item.LastMovementNumber,
            await db.InventoryMovements.CountAsync(row => row.ProductId == product),
            await db.InventoryStockCounts.CountAsync(row => row.ProductId == product),
            string.Join(',', audits.Select(audit => audit.Reason is null || audit.Outcome == AdminAuditOutcome.Succeeded ? $"{audit.Outcome}" : $"{audit.Outcome}:{audit.Reason}")));
    }

    private static void Execute(MySqlConnection connection, MySqlTransaction? transaction, string sql)
    {
        using var command = new MySqlCommand(sql, connection, transaction);
        command.ExecuteNonQuery();
    }

    /// <summary>Cuts a connection on the server, as a network failure or a restart would.</summary>
    private void Kill(DbConnection connection)
    {
        using var killer = fixture.Database.OpenAsync().GetAwaiter().GetResult();
        Execute(killer, null, $"KILL {((MySqlConnection)connection).ServerThread}");
    }

    /// <summary>Waits until a transaction of this database really waits for a lock, instead of guessing a delay.</summary>
    private async Task WaitForLockWaitAsync()
    {
        await using var connection = await fixture.Database.OpenAsync();
        for (var watch = Stopwatch.StartNew(); watch.Elapsed < TimeSpan.FromSeconds(30); await Task.Delay(20))
            if (await ShopMigrationKit.ScalarAsync(connection, "SELECT COUNT(*) FROM performance_schema.data_locks WHERE `OBJECT_SCHEMA` = DATABASE() AND `LOCK_STATUS` = 'WAITING'") != "0") return;
        throw new TimeoutException("No transaction waited for a lock.");
    }

    private async Task<Holder> HoldInventoryAsync(Guid product)
    {
        var connection = await fixture.Database.OpenAsync();
        var transaction = await connection.BeginTransactionAsync();
        Execute(connection, transaction, $"SELECT 1 FROM `inventory_items` WHERE `ProductId` = '{product}' FOR UPDATE");
        return new Holder(connection, transaction);
    }

    private sealed class Holder(MySqlConnection connection, MySqlTransaction transaction) : IAsyncDisposable
    {
        public void Release() => transaction.Rollback();
        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }

    /// <summary>Makes MySQL refuse one kind of audit record for one product, until the result is disposed.</summary>
    private async Task<Trigger> RefuseAuditAsync(Guid product, string outcome)
    {
        var connection = await fixture.Database.OpenAsync();
        Execute(connection, null, "CREATE TRIGGER `refuse_audit` BEFORE INSERT ON `admin_audit_events` FOR EACH ROW " +
            $"IF NEW.`TargetId` = '{product}' AND NEW.`Outcome` = '{outcome}' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'audit refused'; END IF");
        return new Trigger(connection);
    }

    private sealed class Trigger(MySqlConnection connection) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Execute(connection, null, "DROP TRIGGER `refuse_audit`");
            await connection.DisposeAsync();
        }
    }

    private static MySqlErrorCode? MySqlCodeOf(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
            if (current is MySqlException error) return error.ErrorCode;
        return null;
    }

    /// <summary>
    /// The real runner, boundary, store and audit trail in a container of their own, without any API. Records the SQL, the contexts
    /// and the repetitions, and can fail a connection or a commit.
    /// </summary>
    private sealed class Host : IAsyncDisposable, ILogger<InventoryTransactionRunner>
    {
        private readonly ServiceProvider provider;
        private int commits;

        public Host(MigrationDatabase database, string? connectionString = null)
        {
            // A pool of its own, so that an ended connection of one test is never reused by another.
            ConnectionString = new MySqlConnectionStringBuilder(connectionString ?? database.ConnectionString) { ApplicationName = Guid.NewGuid().ToString("N") }.ConnectionString;
            var version = ServerVersion.AutoDetect(ConnectionString);
            var services = new ServiceCollection();
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<ILogger<InventoryTransactionRunner>>(this);
            services.AddDbContext<DharmaDbContext>(options => options.UseMySql(ConnectionString, version)
                .AddInterceptors(new StatementLog(this), new Transactions(this), new ConnectionLog(this)));
            services.AddScoped<ITransactionBoundary, EfTransactionBoundary>();
            services.AddScoped<IInventoryStore, EfInventoryStore>();
            services.AddScoped<IAdminAuditTrail, EfAdminAuditTrail>();
            services.AddScoped<InventoryTransactionRunner>();
            provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        }

        public string ConnectionString { get; }
        public IServiceProvider Services => provider;
        public List<string> Statements { get; } = [];
        public ConcurrentQueue<Guid> Contexts { get; } = new();
        public ConcurrentQueue<int> Connections { get; } = new();
        public ConcurrentQueue<Exception> Repeated { get; } = new();
        public ConcurrentQueue<int> LoggedEvents { get; } = new();
        public Action<int, DbConnection>? Committing { get; set; }
        public Action<int>? Committed { get; set; }
        public Action? OnRepeat { get; set; }
        public bool ConnectionsFail { get; set; }

        public async Task<InventoryResult> RunAsync(InventoryCommand command, Action<InventoryTransaction> decide, CancellationToken cancellationToken = default)
        {
            await using var scope = provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<InventoryTransactionRunner>().RunAsync(command, decide, cancellationToken);
        }

        /// <summary>One transaction per attempt, each in a context of its own.</summary>
        public void AssertFreshContexts(int attempts)
        {
            Assert.Equal(attempts, Contexts.Count);
            Assert.Equal(attempts, Contexts.Distinct().Count());
        }

        public async ValueTask DisposeAsync()
        {
            ConnectionsFail = false;
            await using (var scope = provider.CreateAsyncScope())
                await MySqlConnection.ClearPoolAsync((MySqlConnection)scope.ServiceProvider.GetRequiredService<DharmaDbContext>().Database.GetDbConnection());
            await provider.DisposeAsync();
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            LoggedEvents.Enqueue(eventId.Id);
            if (eventId.Id != 3101) return;
            Repeated.Enqueue(exception!);
            OnRepeat?.Invoke();
        }

        private sealed class StatementLog(Host host) : DbCommandInterceptor
        {
            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                lock (host.Statements) host.Statements.Add(command.CommandText);
                return ValueTask.FromResult(result);
            }

            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                lock (host.Statements) host.Statements.Add(command.CommandText);
                return ValueTask.FromResult(result);
            }
        }

        private sealed class Transactions(Host host) : DbTransactionInterceptor
        {
            public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
            {
                // Audit records are written with MySQL's default level; only the inventory transactions count as attempts.
                if (result.IsolationLevel != System.Data.IsolationLevel.ReadCommitted) return ValueTask.FromResult(result);
                host.Contexts.Enqueue(eventData.Context!.ContextId.InstanceId);
                host.Connections.Enqueue(((MySqlConnection)connection).ServerThread);
                return ValueTask.FromResult(result);
            }

            public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
            {
                host.Committing?.Invoke(++host.commits, transaction.Connection!);
                return ValueTask.FromResult(result);
            }

            public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
            {
                host.Committed?.Invoke(++host.commits);
                return Task.CompletedTask;
            }
        }

        private sealed class ConnectionLog(Host host) : DbConnectionInterceptor
        {
            public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
                host.ConnectionsFail ? throw new IOException("The server cannot be reached.") : ValueTask.FromResult(result);
        }
    }
}
