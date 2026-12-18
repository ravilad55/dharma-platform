using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Inventory step 2, part 3B.3: write-offs on MySQL. They are Damage and Wastage movements, never adjustments. The other side of every race
/// is a real operation: opening stock, a receipt, an adjustment or another write-off. No API is started.
/// </summary>
public sealed class StockWriteOffMySqlTests(InventoryTransactionFixture shared) : InventoryOperationMySqlTests(shared)
{
    private const string Key = "write-off-1";
    private static readonly StockWriteOffInput Broken = new("damage", 2, "broken");
    private static readonly StockWriteOffInput Wilted = new("wastage", 3, "wilted", "Evening check");

    [Fact]
    public async Task DamageAndWastage_SaveTheirOwnMovements_AndLeaveUnitThresholdAndReservedUnitsAlone()
    {
        var product = await AddConfiguredAsync(12);
        await ExecuteAsync($"UPDATE `inventory_items` SET `ReservedQuantity` = 5, `LowStockThreshold` = 9 WHERE `ProductId` = '{product}'");
        await using var host = new Host(fixture.Database);

        Assert.Equal((10, 5), await host.WriteOffAsync(AsOwner, product, Broken, "a") is var damage ? (damage.OnHand, damage.Reserved) : default);
        Assert.Equal((7, 2), await host.WriteOffAsync(AsOwner, product, Wilted, "b") is var wastage ? (wastage.OnHand, wastage.Available) : default);

        Assert.Equal(new State("7/5 Pack 9 #3", "1:OpeningStock+12,2:Damage+-2,3:Wastage+-3", "Succeeded,Succeeded,Succeeded"), await StateAsync(product));
        Assert.Equal("1:OpeningStock:-+12,2:Damage:broken-2,3:Wastage:wilted-3", await HistoryAsync(product));
        await using var db = fixture.Database.CreateContext();
        var movement = await db.InventoryMovements.AsNoTracking().SingleAsync(row => row.ProductId == product && row.MovementNumber == 3);
        Assert.Equal(("Evening check", 0, 5), (movement.Note, movement.ReservedDelta, movement.ReservedAfter));
        Assert.Equal(InventoryRequestKey.Of(fixture.Seeded.PartnerOwnerId, InventoryOperation.WriteOff, "b"), movement.RequestKey);
        Assert.Equal(InventoryRequestFingerprint.WriteOff(movement.ShopId, product, movement.Type, -movement.OnHandDelta, movement.ReasonCode!, movement.Note), movement.RequestFingerprint);
        var target = product.ToString();
        var audits = await db.AdminAuditEvents.AsNoTracking().Where(audit => audit.TargetId == target && audit.Action == "inventory.stock.write_off").OrderBy(audit => audit.OccurredAtUtc).ToListAsync();
        Assert.Equal(["broken", "wilted"], audits.Select(audit => audit.Reason));
    }

    [Fact]
    public async Task RefusedRequests_ChangeNothing_AndOnlyRefusalsByTheStockAreAudited()
    {
        var (own, foreign, unconfigured) = (await AddConfiguredAsync(10), await AddProductAsync(DharmaShop), await AddProductAsync());
        var stranger = ProductAccess.ShopOwner(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "stranger"), PartnerShop);
        await using var host = new Host(fixture.Database);
        await host.OpenAsync(AsAdmin, foreign, new OpeningStockInput("piece", 1));
        await ReserveAsync(own, 7);

        Assert.Equal("inventory_not_configured 409", await host.TryWriteOffAsync(AsOwner, unconfigured, Broken, Key));
        Assert.Equal("product_not_found 404", await host.TryWriteOffAsync(AsOwner, foreign, Broken, Key));
        Assert.Equal("shop_not_found 404", await host.TryWriteOffAsync(stranger, own, Broken, Key));
        // Invalid input: not audited, also when only the locked shop shows that the note is missing.
        Assert.Equal("inventory_invalid 400", await host.TryWriteOffAsync(AsOwner, own, Broken with { Reason = "wilted" }, Key));
        Assert.Equal("inventory_invalid 400", await host.TryWriteOffAsync(AsOwner, own, Broken with { Type = "adjustment" }, Key));
        Assert.Equal("inventory_invalid 400", await host.TryWriteOffAsync(AsAdmin, own, Broken, Key));
        // Refused by the stock: audited.
        Assert.Equal("quantity_exceeds_stock 409", await host.TryWriteOffAsync(AsOwner, own, Broken with { Quantity = 4 }, Key));
        Assert.Equal("quantity_exceeds_stock 409", await host.TryWriteOffAsync(AsOwner, own, Broken with { Quantity = 11 }, Key));

        Assert.Equal(new State("none", "", "Denied:inventory_not_configured"), await StateAsync(unconfigured));
        Assert.Equal(new State("1/0 Piece - #1", "1:OpeningStock+1", "Succeeded,Denied:shop_not_owned"), await StateAsync(foreign));
        Assert.Equal(new State("10/7 Pack - #1", "1:OpeningStock+10", "Succeeded,Denied:shop_not_owned,Denied:quantity_exceeds_stock,Denied:quantity_exceeds_stock"), await StateAsync(own));
        // The refused key is still free, and the administrators' route takes the shop of the product.
        Assert.Equal((7, 7, 0), await host.WriteOffAsync(AsOwner, own, Broken with { Quantity = 3 }, Key) is var answer ? (answer.OnHand, answer.Reserved, answer.Available) : default);
        Assert.Equal((DharmaShop, 0), await host.WriteOffAsync(AsAdmin, foreign, Broken with { Quantity = 1 }, Key) is var admin ? (admin.ShopId, admin.OnHand) : default);
    }

    [Fact]
    public async Task SimultaneousWriteOffs_StopAtZero_AndOneKeyIsAppliedOnlyOnce()
    {
        await using var host = new Host(fixture.Database);

        var product = await AddConfiguredAsync(10);
        var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(number => Task.Run(() => host.TryWriteOffAsync(AsOwner, product, Broken with { Quantity = 1 }, $"k{number}"))));
        Assert.Equal((10, 2), (answers.Count(answer => answer.StartsWith('{')), answers.Count(answer => answer == "quantity_exceeds_stock 409")));
        Assert.Equal("0/0 Pack - #11", (await StateAsync(product)).Item);
        await HistoryAsync(product);

        var one = await AddConfiguredAsync(10);
        var same = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => host.TryWriteOffAsync(AsOwner, one, Broken, Key))));
        Assert.StartsWith("{", Assert.Single(same.Distinct()), StringComparison.Ordinal);
        Assert.Equal(new State("8/0 Pack - #2", "1:OpeningStock+10,2:Damage+-2", "Succeeded,Succeeded"), await StateAsync(one));
    }

    /// <summary>Receipts, adjustments and write-offs of one product at the same time: every one is applied once, and the ledger explains the balance.</summary>
    [Fact]
    public async Task MixedOperationsAtTheSameTime_AreAllApplied_WithoutLostUpdates()
    {
        var product = await AddConfiguredAsync(100);
        await using var host = new Host(fixture.Database);

        var answers = await Task.WhenAll(Enumerable.Range(0, 15).Select(number => Task.Run(() => (number % 3) switch
        {
            0 => host.TryReceiveAsync(AsOwner, product, new StockReceiptInput(4), $"r{number}"),
            1 => host.TryAdjustAsync(AsOwner, product, new StockAdjustmentInput(-1, "lost"), $"a{number}"),
            _ => host.TryWriteOffAsync(AsOwner, product, Broken, $"w{number}")
        })));

        Assert.All(answers, answer => Assert.StartsWith("{", answer, StringComparison.Ordinal));
        Assert.Equal("105/0 Pack - #16", (await StateAsync(product)).Item); // 100 + 5 × 4 − 5 × 1 − 5 × 2
        await HistoryAsync(product);
    }

    /// <summary>A write-off is decided on the balance it waited for: after a receipt it may use the new units, after an adjustment it may not.</summary>
    [Theory]
    [InlineData("receipt", "{", "45/0 Pack - #3", "1:OpeningStock:-+2,2:Receipt:-+50,3:Damage:broken-7")]
    [InlineData("adjustment", "quantity_exceeds_stock 409", "0/0 Pack - #2", "1:OpeningStock:-+2,2:Adjustment:lost-2")]
    public async Task AWriteOffWaitingForAnotherChange_IsDecidedOnTheBalanceAfterIt(string other, string expected, string item, string history)
    {
        var product = await AddConfiguredAsync(2);
        await using Host first = new(fixture.Database), writingOff = new(fixture.Database);
        Task<string>? waiting = null;
        first.Committing = async _ => { waiting = Task.Run(() => writingOff.TryWriteOffAsync(AsOwner, product, Broken with { Quantity = 7 }, Key)); await WaitForLockWaitAsync(); };

        if (other == "receipt") await first.ReceiveAsync(AsOwner, product, new StockReceiptInput(50));
        else await first.AdjustAsync(AsOwner, product, new StockAdjustmentInput(-2, "lost"), "adjust");

        Assert.StartsWith(expected, await waiting!, StringComparison.Ordinal);
        Assert.Equal(1, writingOff.Attempts);
        Assert.Equal((item, history), ((await StateAsync(product)).Item, await HistoryAsync(product)));
    }

    [Fact]
    public async Task AWriteOffDuringAnUncommittedOpening_AppliesToIt_AndOneBeforeItIsRefused()
    {
        var product = await AddProductAsync();
        await using Host opening = new(fixture.Database), writingOff = new(fixture.Database);
        Assert.Equal("inventory_not_configured 409", await writingOff.TryWriteOffAsync(AsOwner, product, Broken, Key));
        Task<string>? waiting = null;
        opening.Committing = async _ => { waiting = Task.Run(() => writingOff.TryWriteOffAsync(AsOwner, product, Broken, Key)); await WaitForLockWaitAsync(); };

        await opening.OpenAsync(AsOwner, product, new OpeningStockInput("pack", 25));

        Assert.StartsWith("{", await waiting!, StringComparison.Ordinal);
        Assert.Equal(new State("23/0 Pack - #2", "1:OpeningStock+25,2:Damage+-2", "Denied:inventory_not_configured,Succeeded,Succeeded"), await StateAsync(product));
    }

    [Fact]
    public async Task ARepetition_GetsTheSameAnswer_AlsoAfterLaterChanges_AndAChangedPayloadIsAConflict()
    {
        var product = await AddConfiguredAsync(12);
        await using var host = new Host(fixture.Database);
        var first = await host.TryWriteOffAsync(AsOwner, product, Broken, Key);
        await host.ReceiveAsync(AsOwner, product, new StockReceiptInput(50));
        var before = await StateAsync(product);

        Assert.Equal(first, await host.TryWriteOffAsync(AsOwner, product, Broken, Key));
        Assert.Equal(before, await StateAsync(product));
        Assert.Equal("idempotency_conflict 409", await host.TryWriteOffAsync(AsOwner, product, new StockWriteOffInput("wastage", 2, "spoiled"), Key));

        Assert.Equal(new State("60/0 Pack - #3", "1:OpeningStock+12,2:Damage+-2,3:Receipt+50", "Succeeded,Succeeded,Succeeded,Denied:idempotency_conflict"), await StateAsync(product));
    }

    [Fact]
    public async Task ADeadlock_IsRepeated_AndTheWriteOffIsAppliedOnce()
    {
        var product = await AddConfiguredAsync(12);
        await using var host = new Host(fixture.Database);
        await using var other = await fixture.Database.OpenAsync();
        await using var wrongOrder = await other.BeginTransactionAsync();
        Execute(other, wrongOrder, $"UPDATE `inventory_items` SET `LowStockThreshold` = 9 WHERE `ProductId` = '{product}'");

        var running = Task.Run(() => host.WriteOffAsync(AsOwner, product, Broken, Key));
        await WaitForLockWaitAsync();
        Execute(other, wrongOrder, $"UPDATE `pooja_shops` SET `City` = 'Pune' WHERE `Id` = '{PartnerShop}'");
        await wrongOrder.RollbackAsync();

        Assert.Equal(10, (await running).OnHand);
        Assert.Equal(MySqlErrorCode.LockDeadlock, MySqlCodeOf(Assert.IsType<LockConflictException>(Assert.Single(host.Repeated))));
        Assert.Equal(new State("10/0 Pack - #2", "1:OpeningStock+12,2:Damage+-2", "Succeeded,Succeeded"), await StateAsync(product));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnconfirmedCommit_IsSettled_AndTheWriteOffIsAppliedOnce(bool saved)
    {
        var product = await AddConfiguredAsync(12);
        await using var host = new Host(fixture.Database);
        if (saved) host.Committed = () => { host.Committed = null; throw new IOException("The confirmation was lost."); };
        else host.Committing = connection => ExecuteAsync($"KILL {((MySqlConnection)connection).ServerThread}");

        var answer = await host.WriteOffAsync(AsOwner, product, Broken, Key);

        Assert.IsType<CommitOutcomeUnknownException>(Assert.Single(host.Repeated));
        Assert.Equal(Json(answer), await host.TryWriteOffAsync(AsOwner, product, Broken, Key));
        Assert.Equal(new State("10/0 Pack - #2", "1:OpeningStock+12,2:Damage+-2", "Succeeded,Succeeded"), await StateAsync(product));
    }

    [Fact]
    public async Task ASuccessAuditThatCannotBeSaved_RollsTheWriteOffBack()
    {
        var product = await AddConfiguredAsync(12);
        await using var host = new Host(fixture.Database);
        await ExecuteAsync("CREATE TRIGGER `refuse_write_off_audit` BEFORE INSERT ON `admin_audit_events` FOR EACH ROW " +
            $"IF NEW.`TargetId` = '{product}' AND NEW.`Outcome` = 'Succeeded' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'audit refused'; END IF");
        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => host.WriteOffAsync(AsOwner, product, Broken, Key));
            Assert.Equal(new State("12/0 Pack - #1", "1:OpeningStock+12", "Succeeded,Failed:unexpected_error"), await StateAsync(product));
        }
        finally
        {
            await ExecuteAsync("DROP TRIGGER `refuse_write_off_audit`");
        }

        Assert.Equal(10, (await host.WriteOffAsync(AsOwner, product, Broken, Key)).OnHand);
    }

    /// <summary>The refusal is the answer, also when its Denied record cannot be written.</summary>
    [Fact]
    public async Task ARefusalWhoseDeniedAuditFails_IsStillTheAnswer_AndChangesNothing()
    {
        var product = await AddConfiguredAsync(10);
        await ReserveAsync(product, 9);
        await using var host = new Host(fixture.Database);
        await ExecuteAsync("CREATE TRIGGER `refuse_write_off_denial` BEFORE INSERT ON `admin_audit_events` FOR EACH ROW " +
            $"IF NEW.`TargetId` = '{product}' AND NEW.`Outcome` = 'Denied' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'audit refused'; END IF");
        try
        {
            Assert.Equal("quantity_exceeds_stock 409", await host.TryWriteOffAsync(AsOwner, product, Broken, Key));
        }
        finally
        {
            await ExecuteAsync("DROP TRIGGER `refuse_write_off_denial`");
        }

        Assert.Equal(new State("10/9 Pack - #1", "1:OpeningStock+10", "Succeeded"), await StateAsync(product));
    }
}
