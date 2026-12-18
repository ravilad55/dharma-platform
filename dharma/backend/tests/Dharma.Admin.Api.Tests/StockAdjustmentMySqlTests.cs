using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Inventory step 2, part 3B.3: stock adjustments on MySQL, with the real opening stock and receipt operations as the other side of every
/// race. Changes of one product wait for each other at its inventory record, and each one is decided on the balance it waited for.
/// No API is started.
/// </summary>
public sealed class StockAdjustmentMySqlTests(InventoryTransactionFixture shared) : InventoryOperationMySqlTests(shared)
{
    private const string Key = "adjust-1";
    private static readonly StockAdjustmentInput Found = new(5, "found", "Behind the shelf");
    private static readonly StockAdjustmentInput Lost = new(-3, "lost");

    [Fact]
    public async Task BothDirections_SaveBalanceMovementAndAudit_AndLeaveUnitThresholdAndReservedUnitsAlone()
    {
        var product = await AddConfiguredAsync(100);
        await ExecuteAsync($"UPDATE `inventory_items` SET `ReservedQuantity` = 5, `LowStockThreshold` = 9 WHERE `ProductId` = '{product}'");
        await using var host = new Host(fixture.Database);
        var before = await ItemAsync(product);

        var up = await host.AdjustAsync(AsOwner, product, Found, "up");
        var down = await host.AdjustAsync(AsOwner, product, Lost, "down");

        Assert.Equal((105, 100), (up.OnHand, up.Available));
        Assert.Equal((102, 5, 97), (down.OnHand, down.Reserved, down.Available));
        Assert.Equal(new State("102/5 Pack 9 #3", "1:OpeningStock+100,2:Adjustment+5,3:Adjustment+-3", "Succeeded,Succeeded,Succeeded"), await StateAsync(product));
        Assert.Equal("1:OpeningStock:-+100,2:Adjustment:found+5,3:Adjustment:lost-3", await HistoryAsync(product));

        await using var db = fixture.Database.CreateContext();
        var movement = await db.InventoryMovements.AsNoTracking().SingleAsync(row => row.ProductId == product && row.MovementNumber == 3);
        Assert.Equal((0, 5, null, InventoryActorType.Partner, "operation"), (movement.ReservedDelta, movement.ReservedAfter, movement.Note, movement.ActorType, movement.CorrelationId));
        Assert.Equal(InventoryRequestKey.Of(fixture.Seeded.PartnerOwnerId, InventoryOperation.Adjustment, "down"), movement.RequestKey);
        Assert.Equal(InventoryRequestFingerprint.Adjustment(movement.ShopId, product, movement.OnHandDelta, movement.ReasonCode!, movement.Note), movement.RequestFingerprint);
        var item = await ItemAsync(product);
        Assert.Equal((before.CreatedAtUtc, movement.OccurredAtUtc, EntityVersion.Of(item.UpdatedAtUtc)), (item.CreatedAtUtc, item.UpdatedAtUtc, down.Version));
        Assert.True(item.UpdatedAtUtc > before.UpdatedAtUtc);
        var target = product.ToString();
        var audits = await db.AdminAuditEvents.AsNoTracking().Where(audit => audit.TargetId == target && audit.Action == "inventory.stock.adjust").OrderBy(audit => audit.OccurredAtUtc).ToListAsync();
        Assert.Equal(["found", "lost"], audits.Select(audit => audit.Reason));
    }

    [Fact]
    public async Task RefusedRequests_ChangeNothing_AndOnlyRefusalsByTheStockAreAudited()
    {
        var (own, foreign, unconfigured) = (await AddConfiguredAsync(10), await AddProductAsync(DharmaShop), await AddProductAsync());
        var stranger = ProductAccess.ShopOwner(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "stranger"), PartnerShop);
        await using var host = new Host(fixture.Database);
        await host.OpenAsync(AsAdmin, foreign, new OpeningStockInput("piece", 1));
        await ReserveAsync(own, 4);

        Assert.Equal("inventory_not_configured 409", await host.TryAdjustAsync(AsOwner, unconfigured, Found, Key));
        Assert.Equal("product_not_found 404", await host.TryAdjustAsync(AsOwner, foreign, Found, Key));
        Assert.Equal("shop_not_found 404", await host.TryAdjustAsync(stranger, own, Found, Key));
        // Invalid input: not audited, also when only the locked shop shows that the note is missing.
        Assert.Equal("inventory_invalid 400", await host.TryAdjustAsync(AsOwner, own, new StockAdjustmentInput(5, "lost"), Key));
        Assert.Equal("inventory_invalid 400", await host.TryAdjustAsync(AsOwner, own, new StockAdjustmentInput(1, "other"), Key));
        Assert.Equal("inventory_invalid 400", await host.TryAdjustAsync(AsAdmin, own, Found with { Note = null }, Key));
        Assert.Equal("inventory_invalid 400", await host.TryAdjustAsync(AsOwner, own, new StockAdjustmentInput(1_000_001, "found"), Key));
        // Refused by the stock: audited.
        Assert.Equal("quantity_exceeds_stock 409", await host.TryAdjustAsync(AsOwner, own, new StockAdjustmentInput(-7, "lost"), Key));
        Assert.Equal("quantity_exceeds_stock 409", await host.TryAdjustAsync(AsOwner, own, new StockAdjustmentInput(-11, "lost"), Key));
        Assert.Equal("inventory_invalid 400", await host.TryAdjustAsync(AsOwner, own, new StockAdjustmentInput(999_991, "found"), Key));

        Assert.Equal(new State("none", "", "Denied:inventory_not_configured"), await StateAsync(unconfigured));
        Assert.Equal(new State("1/0 Piece - #1", "1:OpeningStock+1", "Succeeded,Denied:shop_not_owned"), await StateAsync(foreign));
        Assert.Equal(new State("10/4 Pack - #1", "1:OpeningStock+10",
            "Succeeded,Denied:shop_not_owned,Denied:quantity_exceeds_stock,Denied:quantity_exceeds_stock,Denied:inventory_invalid"), await StateAsync(own));
        // The refused key is still free, and the administrators' route takes the shop of the product.
        Assert.Equal((4, 4), await host.AdjustAsync(AsOwner, own, new StockAdjustmentInput(-6, "lost"), Key) is var answer ? (answer.OnHand, answer.Reserved) : default);
        Assert.Equal((DharmaShop, 6), await host.AdjustAsync(AsAdmin, foreign, Found with { Note = null }, Key) is var admin ? (admin.ShopId, admin.OnHand) : default);
    }

    [Fact]
    public async Task SimultaneousAdjustmentsInBothDirections_AreAllApplied_AndOneKeyOnlyOnce()
    {
        await using var host = new Host(fixture.Database);
        static StockAdjustmentInput Alternating(int number) => number % 2 == 0 ? new StockAdjustmentInput(3, "found") : new StockAdjustmentInput(-2, "lost");

        var many = await AddConfiguredAsync(100);
        var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(number => Task.Run(() => host.TryAdjustAsync(AsOwner, many, Alternating(number), $"k{number}"))));
        Assert.All(answers, answer => Assert.StartsWith("{", answer, StringComparison.Ordinal));
        Assert.Equal("106/0 Pack - #13", (await StateAsync(many)).Item); // 100 + 6 × 3 − 6 × 2
        await HistoryAsync(many);

        var one = await AddConfiguredAsync(100);
        var same = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => host.TryAdjustAsync(AsOwner, one, Lost, Key))));
        Assert.StartsWith("{", Assert.Single(same.Distinct()), StringComparison.Ordinal);
        Assert.Equal(new State("97/0 Pack - #2", "1:OpeningStock+100,2:Adjustment+-3", "Succeeded,Succeeded"), await StateAsync(one));
    }

    /// <summary>Each decrease is decided on the balance it waited for, so together they stop exactly at the reserved units, or at 0.</summary>
    [Theory]
    [InlineData(4, 6)]
    [InlineData(0, 10)]
    public async Task SimultaneousDecreases_StopAtTheReservedUnits_AndNeverGoBelowZero(int reserved, int applied)
    {
        var product = await AddConfiguredAsync(10);
        await ReserveAsync(product, reserved);
        await using var host = new Host(fixture.Database);

        var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(number => Task.Run(() => host.TryAdjustAsync(AsOwner, product, new StockAdjustmentInput(-1, "lost"), $"k{number}"))));

        Assert.Equal(applied, answers.Count(answer => answer.StartsWith('{')));
        Assert.Equal(12 - applied, answers.Count(answer => answer == "quantity_exceeds_stock 409"));
        var state = await StateAsync(product);
        Assert.Equal($"{reserved}/{reserved} Pack - #{applied + 1}", state.Item);
        Assert.Equal(12 - applied, state.Audits.Split(',').Count(audit => audit == "Denied:quantity_exceeds_stock"));
        await HistoryAsync(product);
    }

    /// <summary>
    /// The adjustment is written but not committed when a receipt arrives, and the other way round. The later one waits, and both are
    /// applied, in the order of their locks.
    /// </summary>
    [Theory]
    [InlineData(true, "1:OpeningStock:-+100,2:Adjustment:lost-3,3:Receipt:-+50")]
    [InlineData(false, "1:OpeningStock:-+100,2:Receipt:-+50,3:Adjustment:lost-3")]
    public async Task AnAdjustmentAndAReceiptAtTheSameTime_AreBothApplied(bool adjustmentFirst, string history)
    {
        var product = await AddConfiguredAsync(100);
        await using Host first = new(fixture.Database), second = new(fixture.Database);
        Task<string>? waiting = null;
        Task<string> Receive(Host host) => host.TryReceiveAsync(AsOwner, product, new StockReceiptInput(50));
        Task<string> Adjust(Host host) => host.TryAdjustAsync(AsOwner, product, Lost, Key);
        first.Committing = async _ => { waiting = Task.Run(() => adjustmentFirst ? Receive(second) : Adjust(second)); await WaitForLockWaitAsync(); };

        Assert.StartsWith("{", await (adjustmentFirst ? Adjust(first) : Receive(first)), StringComparison.Ordinal);
        Assert.StartsWith("{", await waiting!, StringComparison.Ordinal);

        Assert.Equal(1, second.Attempts);
        Assert.Equal(("147/0 Pack - #3", history), ((await StateAsync(product)).Item, await HistoryAsync(product)));
    }

    [Fact]
    public async Task ADecreaseWaitingForAnUncommittedReceipt_IsDecidedOnTheBalanceAfterIt()
    {
        var product = await AddConfiguredAsync(2);
        await using Host receiving = new(fixture.Database), adjusting = new(fixture.Database);
        Task<string>? waiting = null;
        receiving.Committing = async _ =>
        {
            waiting = Task.Run(() => adjusting.TryAdjustAsync(AsOwner, product, new StockAdjustmentInput(-10, "returned_to_supplier"), Key));
            await WaitForLockWaitAsync();
        };

        await receiving.ReceiveAsync(AsOwner, product, new StockReceiptInput(50));

        Assert.StartsWith("{", await waiting!, StringComparison.Ordinal);
        Assert.Equal(("42/0 Pack - #3", "1:OpeningStock:-+2,2:Receipt:-+50,3:Adjustment:returned_to_supplier-10"), ((await StateAsync(product)).Item, await HistoryAsync(product)));
    }

    /// <summary>An adjustment never creates opening stock. One that waits for an uncommitted opening adjusts the stock that was opened.</summary>
    [Fact]
    public async Task AnAdjustmentDuringAnUncommittedOpening_AdjustsIt_AndOneBeforeItIsRefused()
    {
        var product = await AddProductAsync();
        await using Host opening = new(fixture.Database), adjusting = new(fixture.Database);
        Assert.Equal("inventory_not_configured 409", await adjusting.TryAdjustAsync(AsOwner, product, Lost, Key));
        Task<string>? waiting = null;
        opening.Committing = async _ => { waiting = Task.Run(() => adjusting.TryAdjustAsync(AsOwner, product, Lost, Key)); await WaitForLockWaitAsync(); };

        Assert.Equal(25, (await opening.OpenAsync(AsOwner, product, new OpeningStockInput("pack", 25))).OnHand);

        Assert.StartsWith("{", await waiting!, StringComparison.Ordinal);
        Assert.Equal(new State("22/0 Pack - #2", "1:OpeningStock+25,2:Adjustment+-3", "Denied:inventory_not_configured,Succeeded,Succeeded"), await StateAsync(product));
    }

    [Fact]
    public async Task ARepetition_GetsTheSameAnswer_AlsoAfterLaterChanges_AndAChangedPayloadIsAConflict()
    {
        var product = await AddConfiguredAsync(100);
        await using var host = new Host(fixture.Database);
        var first = await host.TryAdjustAsync(AsOwner, product, Lost, Key);
        await host.ReceiveAsync(AsOwner, product, new StockReceiptInput(50));
        var before = await StateAsync(product);

        Assert.Equal(first, await host.TryAdjustAsync(AsOwner, product, Lost, Key));
        Assert.Equal(before, await StateAsync(product));
        Assert.Equal("idempotency_conflict 409", await host.TryAdjustAsync(AsOwner, product, Lost with { Reason = "returned_to_supplier" }, Key));
        Assert.Equal("idempotency_conflict 409", await host.TryAdjustAsync(AsOwner, product, Lost with { QuantityChange = 3, Reason = "found" }, Key));

        Assert.Equal(new State("147/0 Pack - #3", "1:OpeningStock+100,2:Adjustment+-3,3:Receipt+50",
            "Succeeded,Succeeded,Succeeded,Denied:idempotency_conflict,Denied:idempotency_conflict"), await StateAsync(product));
    }

    /// <summary>The other transaction holds the product's record and then wants the shop, so each waits for the other and MySQL ends ours.</summary>
    [Fact]
    public async Task ADeadlock_IsRepeated_AndTheAdjustmentIsAppliedOnce()
    {
        var product = await AddConfiguredAsync(100);
        await using var host = new Host(fixture.Database);
        await using var other = await fixture.Database.OpenAsync();
        await using var wrongOrder = await other.BeginTransactionAsync();
        Execute(other, wrongOrder, $"UPDATE `inventory_items` SET `LowStockThreshold` = 9 WHERE `ProductId` = '{product}'");

        var running = Task.Run(() => host.AdjustAsync(AsOwner, product, Lost, Key));
        await WaitForLockWaitAsync();
        Execute(other, wrongOrder, $"UPDATE `pooja_shops` SET `City` = 'Pune' WHERE `Id` = '{PartnerShop}'");
        await wrongOrder.RollbackAsync();

        Assert.Equal(97, (await running).OnHand);
        Assert.Equal(MySqlErrorCode.LockDeadlock, MySqlCodeOf(Assert.IsType<LockConflictException>(Assert.Single(host.Repeated))));
        Assert.Equal(new State("97/0 Pack - #2", "1:OpeningStock+100,2:Adjustment+-3", "Succeeded,Succeeded"), await StateAsync(product));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnconfirmedCommit_IsSettled_AndTheAdjustmentIsAppliedOnce(bool saved)
    {
        var product = await AddConfiguredAsync(100);
        await using var host = new Host(fixture.Database);
        if (saved) host.Committed = () => { host.Committed = null; throw new IOException("The confirmation was lost."); };
        else host.Committing = connection => ExecuteAsync($"KILL {((MySqlConnection)connection).ServerThread}");

        var answer = await host.AdjustAsync(AsOwner, product, Lost, Key);

        Assert.IsType<CommitOutcomeUnknownException>(Assert.Single(host.Repeated));
        Assert.Equal(Json(answer), await host.TryAdjustAsync(AsOwner, product, Lost, Key));
        Assert.Equal(new State("97/0 Pack - #2", "1:OpeningStock+100,2:Adjustment+-3", "Succeeded,Succeeded"), await StateAsync(product));
    }

    [Fact]
    public async Task ASuccessAuditThatCannotBeSaved_RollsTheAdjustmentBack()
    {
        var product = await AddConfiguredAsync(100);
        await using var host = new Host(fixture.Database);
        await ExecuteAsync("CREATE TRIGGER `refuse_adjustment_audit` BEFORE INSERT ON `admin_audit_events` FOR EACH ROW " +
            $"IF NEW.`TargetId` = '{product}' AND NEW.`Outcome` = 'Succeeded' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'audit refused'; END IF");
        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => host.AdjustAsync(AsOwner, product, Lost, Key));
            Assert.Equal(new State("100/0 Pack - #1", "1:OpeningStock+100", "Succeeded,Failed:unexpected_error"), await StateAsync(product));
        }
        finally
        {
            await ExecuteAsync("DROP TRIGGER `refuse_adjustment_audit`");
        }

        Assert.Equal(97, (await host.AdjustAsync(AsOwner, product, Lost, Key)).OnHand);
    }

    /// <summary>The refusal is the answer, also when its Denied record cannot be written.</summary>
    [Fact]
    public async Task ARefusalWhoseDeniedAuditFails_IsStillTheAnswer_AndChangesNothing()
    {
        var product = await AddConfiguredAsync(10);
        await using var host = new Host(fixture.Database);
        await ExecuteAsync("CREATE TRIGGER `refuse_adjustment_denial` BEFORE INSERT ON `admin_audit_events` FOR EACH ROW " +
            $"IF NEW.`TargetId` = '{product}' AND NEW.`Outcome` = 'Denied' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'audit refused'; END IF");
        try
        {
            Assert.Equal("quantity_exceeds_stock 409", await host.TryAdjustAsync(AsOwner, product, new StockAdjustmentInput(-11, "lost"), Key));
        }
        finally
        {
            await ExecuteAsync("DROP TRIGGER `refuse_adjustment_denial`");
        }

        Assert.Equal(new State("10/0 Pack - #1", "1:OpeningStock+10", "Succeeded"), await StateAsync(product));
    }
}
