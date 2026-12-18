using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Inventory step 2, part 3B.4: physical stock counts on MySQL, with the real opening stock, receipt, adjustment and write-off operations as
/// the other side of every race. A count is decided on the balance it waited for, and refused with 412 if that is no longer the version the
/// person counted against, so it never overwrites a change it did not see. No API is started.
/// </summary>
public sealed class StockCountMySqlTests(InventoryTransactionFixture shared) : InventoryOperationMySqlTests(shared)
{
    private const string Key = "count-1";
    private static readonly StockCountInput Less = new(97, "Three missing");
    private static readonly StockCountInput Same = new(100);

    [Theory]
    [InlineData(105)]
    [InlineData(97)]
    public async Task ADifference_SavesCountMovementBalanceAndAudit_Together_AndLeavesUnitThresholdAndReservedUnitsAlone(int counted)
    {
        var product = await AddConfiguredAsync(100);
        await ExecuteAsync($"UPDATE `inventory_items` SET `ReservedQuantity` = 5, `LowStockThreshold` = 9 WHERE `ProductId` = '{product}'");
        await using var host = new Host(fixture.Database);
        var before = await ItemAsync(product);
        var difference = counted - 100;

        var answer = await host.CountAsync(AsOwner, product, new StockCountInput(counted, "Evening count"), EntityVersion.Of(before.UpdatedAtUtc), Key);

        Assert.Equal((counted, 5, counted - 5, difference), (answer.OnHand, answer.Reserved, answer.Available, answer.Count.Difference));
        Assert.Equal(new State($"{counted}/5 Pack 9 #2", $"1:OpeningStock+100,2:Adjustment+{difference}", "Succeeded,Succeeded"), await StateAsync(product));
        Assert.Equal($"1:OpeningStock:-+100,2:Adjustment:stock_count{difference:+0;-0}", await HistoryAsync(product));
        Assert.Equal($"100->{counted}*", await CountsAsync(product));

        await using var db = fixture.Database.CreateContext();
        var count = await db.InventoryStockCounts.AsNoTracking().SingleAsync(row => row.ProductId == product);
        var movement = await db.InventoryMovements.AsNoTracking().SingleAsync(row => row.ProductId == product && row.MovementNumber == 2);
        Assert.Equal((answer.Count.Id, movement.Id, answer.Movements[0].Id), (count.Id, count.MovementId!.Value, movement.Id));
        Assert.Equal((PartnerShop, PartnerShop, 5, 5), (count.ShopId, movement.ShopId, count.ReservedQuantity, movement.ReservedAfter));
        Assert.Equal((InventoryActorType.Partner, fixture.Seeded.PartnerOwnerId, "operation", "Evening count"), (count.ActorType, count.ActorUserId, count.CorrelationId, count.Note));
        Assert.Equal(InventoryRequestKey.Of(fixture.Seeded.PartnerOwnerId, InventoryOperation.StockCount, Key), count.RequestKey);
        Assert.Equal(InventoryRequestFingerprint.StockCount(PartnerShop, product, counted, "Evening count"), count.RequestFingerprint);
        var item = await ItemAsync(product);
        Assert.Equal((before.CreatedAtUtc, before.Unit, movement.OccurredAtUtc, movement.OccurredAtUtc), (item.CreatedAtUtc, item.Unit, item.UpdatedAtUtc, count.ResultVersionUtc));
        Assert.Equal(EntityVersion.Of(item.UpdatedAtUtc), answer.Version);
        Assert.True(item.UpdatedAtUtc > before.UpdatedAtUtc);
        var target = product.ToString();
        Assert.Equal("stock_count", (await db.AdminAuditEvents.AsNoTracking().SingleAsync(audit => audit.TargetId == target && audit.Action == "inventory.stock.count")).Reason);
    }

    /// <summary>T1 and §6.5: recorded, but no movement, no new balance and no new version.</summary>
    [Fact]
    public async Task NoDifference_SavesOnlyACountWithoutAMovement_AndKeepsBalanceAndVersion()
    {
        var product = await AddConfiguredAsync(100);
        await using var host = new Host(fixture.Database);
        var before = await ItemAsync(product);

        var answer = await host.CountAsync(AsOwner, product, Same, EntityVersion.Of(before.UpdatedAtUtc), Key);

        Assert.Empty(answer.Movements);
        Assert.Equal((100, 0, EntityVersion.Of(before.UpdatedAtUtc)), (answer.OnHand, answer.Count.Difference, answer.Version));
        Assert.Equal(new State("100/0 Pack - #1", "1:OpeningStock+100", "Succeeded,Succeeded"), await StateAsync(product));
        Assert.Equal("100->100", await CountsAsync(product));
        var item = await ItemAsync(product);
        Assert.Equal((before.UpdatedAtUtc, before.LastMovementNumber), (item.UpdatedAtUtc, item.LastMovementNumber));

        await using var db = fixture.Database.CreateContext();
        var count = await db.InventoryStockCounts.AsNoTracking().SingleAsync(row => row.ProductId == product);
        Assert.Equal((null, 100, 100, before.UpdatedAtUtc, PartnerShop), (count.MovementId, count.ExpectedQuantity, count.CountedQuantity, count.ResultVersionUtc, count.ShopId));
        var target = product.ToString();
        Assert.Null((await db.AdminAuditEvents.AsNoTracking().SingleAsync(audit => audit.TargetId == target && audit.Action == "inventory.stock.count")).Reason);
    }

    [Fact]
    public async Task RefusedRequests_ChangeNothing_AndOnlyRefusalsByTheStockOrTheVersionAreAudited()
    {
        var (own, foreign, unconfigured) = (await AddConfiguredAsync(10), await AddProductAsync(DharmaShop), await AddProductAsync());
        var stranger = ProductAccess.ShopOwner(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "stranger"), PartnerShop);
        await using var host = new Host(fixture.Database);
        await host.OpenAsync(AsAdmin, foreign, new OpeningStockInput("piece", 1));
        await ReserveAsync(own, 4);
        var version = await VersionAsync(own);

        Assert.Equal("inventory_not_configured 409", await host.TryCountAsync(AsOwner, unconfigured, new StockCountInput(5, "First"), "v1-1", Key));
        // §13.6: the operation refuses a product of another shop, also when the count finds no difference and the database would accept it.
        Assert.Equal("product_not_found 404", await host.TryCountAsync(AsOwner, foreign, new StockCountInput(1), await VersionAsync(foreign), Key));
        Assert.Equal("shop_not_found 404", await host.TryCountAsync(stranger, own, new StockCountInput(10), version, Key));
        // Invalid input: not audited, also when only the locked rows show that the note is missing.
        Assert.Equal("precondition_required 428", await host.TryCountAsync(AsOwner, own, new StockCountInput(10), null, Key));
        Assert.Equal("inventory_invalid 400", await host.TryCountAsync(AsOwner, own, new StockCountInput(2.5m), version, Key));
        Assert.Equal("inventory_invalid 400", await host.TryCountAsync(AsOwner, own, new StockCountInput(1_000_001), version, Key));
        Assert.Equal("inventory_invalid 400", await host.TryCountAsync(AsOwner, own, new StockCountInput(8), version, Key));
        Assert.Equal("inventory_invalid 400", await host.TryCountAsync(AsAdmin, own, new StockCountInput(10), version, Key));
        // Refused by the version or the stock: audited.
        Assert.Equal("version_mismatch 412", await host.TryCountAsync(AsOwner, own, new StockCountInput(10), "v1-1", Key));
        Assert.Equal("quantity_exceeds_stock 409", await host.TryCountAsync(AsOwner, own, new StockCountInput(3, "Three left"), version, Key));

        Assert.Equal(new State("none", "", "Denied:inventory_not_configured"), await StateAsync(unconfigured));
        Assert.Equal(new State("1/0 Piece - #1", "1:OpeningStock+1", "Succeeded,Denied:shop_not_owned"), await StateAsync(foreign));
        Assert.Equal(new State("10/4 Pack - #1", "1:OpeningStock+10", "Succeeded,Denied:shop_not_owned,Denied:version_mismatch,Denied:quantity_exceeds_stock"), await StateAsync(own));
        Assert.Equal((string.Empty, string.Empty, string.Empty), (await CountsAsync(own), await CountsAsync(foreign), await CountsAsync(unconfigured)));

        // The refused key is still free, and the administrators' route takes the shop of the product, also without a difference.
        Assert.Equal((4, 4, 0), await host.CountAsync(AsOwner, own, new StockCountInput(4, "Four left"), version, Key) is var answer ? (answer.OnHand, answer.Reserved, answer.Available) : default);
        var admin = await host.CountAsync(AsAdmin, foreign, new StockCountInput(1), await VersionAsync(foreign), Key);
        Assert.Equal((DharmaShop, 0), (admin.ShopId, admin.Movements.Count));
        Assert.Equal("1->1", await CountsAsync(foreign));
    }

    /// <summary>§6.4 and §6.5, for counts that the operation wrote: the links are checked by the database, and the records cannot be changed.</summary>
    [Fact]
    public async Task CountsOfTheOperation_CannotBeLinkedToAnotherProductOrShop_NorChangedOrDeleted()
    {
        var (product, other) = (await AddConfiguredAsync(100), await AddConfiguredAsync(50));
        await using var host = new Host(fixture.Database);
        var counted = await host.CountAsync(AsOwner, product, Less, await VersionAsync(product), Key);
        // Another key, so that moving the first count to this product could only fail on its movement.
        var agreed = await host.CountAsync(AsOwner, other, new StockCountInput(50), await VersionAsync(other), "count-other");
        await using var connection = await fixture.Database.OpenAsync();
        var otherOpening = await ShopMigrationKit.ScalarAsync(connection, $"SELECT `Id` FROM `inventory_movements` WHERE `ProductId` = '{other}'");
        const string Table = "inventory_stock_counts";
        const string Columns = "`Id`, `ProductId`, `ShopId`, `MovementId`, `ExpectedQuantity`, `CountedQuantity`, `ReservedQuantity`, `ResultVersionUtc`, `Note`, `ActorType`, `ActorUserId`, `RequestKey`, `RequestFingerprint`, `CorrelationId`, `OccurredAtUtc`";

        // A movement of another product, or the right movement in another shop.
        foreach (var wrong in new[]
                 {
                     $"UPDATE `{Table}` SET `MovementId` = '{otherOpening}' WHERE `Id` = '{counted.Count.Id}'",
                     $"UPDATE `{Table}` SET `ShopId` = '{DharmaShop}' WHERE `Id` = '{counted.Count.Id}'",
                     $"UPDATE `{Table}` SET `ProductId` = '{other}' WHERE `Id` = '{counted.Count.Id}'"
                 })
            Assert.Equal(MySqlErrorCode.NoReferencedRow2, MySqlCodeOf(Assert.Throws<MySqlException>(() => Execute(connection, null, wrong))));
        // The same request twice, and one movement for two counts.
        foreach (var (movement, key) in new[] { ("NULL, `CountedQuantity`", "`RequestKey`"), ("`MovementId`, `ExpectedQuantity`", "CONCAT(`RequestKey`, 'x')") })
            Assert.Equal(MySqlErrorCode.DuplicateKeyEntry, MySqlCodeOf(Assert.Throws<MySqlException>(() => Execute(connection, null,
                $"INSERT INTO `{Table}` ({Columns}) SELECT UUID(), `ProductId`, `ShopId`, {movement}, `CountedQuantity`, `ReservedQuantity`, `ResultVersionUtc`, `Note`, `ActorType`, " +
                $"`ActorUserId`, {key}, `RequestFingerprint`, `CorrelationId`, `OccurredAtUtc` FROM `{Table}` WHERE `Id` = '{counted.Count.Id}'"))));
        // A difference without its movement, and a movement without a difference.
        var unlinked = Assert.Throws<MySqlException>(() => Execute(connection, null, $"UPDATE `{Table}` SET `MovementId` = NULL WHERE `Id` = '{counted.Count.Id}'"));
        Assert.Equal((ShopMigrationKit.CheckConstraintViolated, true), (unlinked.Number, unlinked.Message.Contains(InventoryRules.StockCountMovementConstraint, StringComparison.Ordinal)));

        foreach (var id in new[] { counted.Count.Id, agreed.Count.Id })
        {
            await using (var db = fixture.Database.CreateContext())
            {
                (await db.InventoryStockCounts.SingleAsync(row => row.Id == id)).Note = "changed";
                await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            }
            await using (var db = fixture.Database.CreateContext())
            {
                db.InventoryStockCounts.Remove(await db.InventoryStockCounts.SingleAsync(row => row.Id == id));
                await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            }
        }
        Assert.Equal(MySqlErrorCode.RowIsReferenced2, MySqlCodeOf(Assert.Throws<MySqlException>(() =>
            Execute(connection, null, $"DELETE FROM `inventory_movements` WHERE `Id` = '{counted.Movements[0].Id}'"))));

        Assert.Equal(("100->97*", "50->50"), (await CountsAsync(product), await CountsAsync(other)));
        await using (var db = fixture.Database.CreateContext())
            Assert.Equal(["Three missing", null], await db.InventoryStockCounts.AsNoTracking().Where(row => row.ProductId == product || row.ProductId == other)
                .OrderBy(row => row.ExpectedQuantity == 50).Select(row => row.Note).ToListAsync());
    }

    [Theory]
    [InlineData(97)]
    [InlineData(100)]
    public async Task ASuccessAuditThatCannotBeSaved_RollsCountMovementAndBalanceBack(int counted)
    {
        var product = await AddConfiguredAsync(100);
        await using var host = new Host(fixture.Database);
        var input = new StockCountInput(counted, "Evening count");
        await ExecuteAsync("CREATE TRIGGER `refuse_count_audit` BEFORE INSERT ON `admin_audit_events` FOR EACH ROW " +
            $"IF NEW.`TargetId` = '{product}' AND NEW.`Outcome` = 'Succeeded' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'audit refused'; END IF");
        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(async () => await host.CountAsync(AsOwner, product, input, await VersionAsync(product), Key));
            Assert.Equal(new State("100/0 Pack - #1", "1:OpeningStock+100", "Succeeded,Failed:unexpected_error"), await StateAsync(product));
            Assert.Equal(string.Empty, await CountsAsync(product));
        }
        finally
        {
            await ExecuteAsync("DROP TRIGGER `refuse_count_audit`");
        }

        // The key stayed free.
        Assert.Equal(counted, (await host.CountAsync(AsOwner, product, input, await VersionAsync(product), Key)).OnHand);
        Assert.Equal($"100->{counted}{(counted == 100 ? "" : "*")}", await CountsAsync(product));
    }

    /// <summary>The refusal is the answer, also when its Denied record cannot be written.</summary>
    [Fact]
    public async Task ARefusalWhoseDeniedAuditFails_IsStillTheAnswer_AndChangesNothing()
    {
        var product = await AddConfiguredAsync(10);
        await ReserveAsync(product, 4);
        await using var host = new Host(fixture.Database);
        await ExecuteAsync("CREATE TRIGGER `refuse_count_denial` BEFORE INSERT ON `admin_audit_events` FOR EACH ROW " +
            $"IF NEW.`TargetId` = '{product}' AND NEW.`Outcome` = 'Denied' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'audit refused'; END IF");
        try
        {
            Assert.Equal("quantity_exceeds_stock 409", await host.TryCountAsync(AsOwner, product, new StockCountInput(3, "Three left"), await VersionAsync(product), Key));
            Assert.Equal("version_mismatch 412", await host.TryCountAsync(AsOwner, product, new StockCountInput(5, "Five left"), "v1-1", Key));
        }
        finally
        {
            await ExecuteAsync("DROP TRIGGER `refuse_count_denial`");
        }

        Assert.Equal(new State("10/4 Pack - #1", "1:OpeningStock+10", "Succeeded"), await StateAsync(product));
        Assert.Equal(string.Empty, await CountsAsync(product));
    }

    /// <summary>
    /// T12 and §13.2: the key is looked up among the counts before If-Match is compared, so a repetition gets its first answer after later
    /// receipts, adjustments and write-offs, with the version it had then, and writes nothing.
    /// </summary>
    [Theory]
    [InlineData(97, "Three missing", "100->97*")]
    [InlineData(100, null, "100->100")]
    public async Task ARepetition_GetsTheSameAnswer_AlsoAfterLaterChanges_AndAChangedPayloadIsAConflict(int counted, string? note, string counts)
    {
        var product = await AddConfiguredAsync(100);
        await using var host = new Host(fixture.Database);
        var (input, version) = (new StockCountInput(counted, note), await VersionAsync(product));
        var first = await host.TryCountAsync(AsOwner, product, input, version, Key);
        await host.ReceiveAsync(AsOwner, product, new StockReceiptInput(50));
        await host.AdjustAsync(AsOwner, product, new StockAdjustmentInput(5, "found"), "adjust");
        await host.WriteOffAsync(AsOwner, product, new StockWriteOffInput("damage", 2, "broken"), "write-off");
        var before = await StateAsync(product);

        Assert.Equal(first, await host.TryCountAsync(AsOwner, product, input, version, Key));
        Assert.Equal(first, await host.TryCountAsync(AsOwner, product, input, await VersionAsync(product), Key));
        Assert.Equal(before, await StateAsync(product));
        Assert.Equal("idempotency_conflict 409", await host.TryCountAsync(AsOwner, product, input with { CountedQuantity = counted + 1 }, version, Key));
        Assert.Equal("idempotency_conflict 409", await host.TryCountAsync(AsOwner, product, input with { Note = "Other note" }, version, Key));

        var history = counted == 100 ? "1:OpeningStock+100,2:Receipt+50,3:Adjustment+5,4:Damage+-2" : "1:OpeningStock+100,2:Adjustment+-3,3:Receipt+50,4:Adjustment+5,5:Damage+-2";
        Assert.Equal(new State($"{counted + 53}/0 Pack - #{(counted == 100 ? 4 : 5)}", history,
            "Succeeded,Succeeded,Succeeded,Succeeded,Succeeded,Denied:idempotency_conflict,Denied:idempotency_conflict"), await StateAsync(product));
        Assert.Equal(counts, await CountsAsync(product));
    }

    /// <summary>Simultaneous duplicates wait for each other at the inventory record; the first saves, every other one returns its result.</summary>
    [Theory]
    [InlineData(97, "Three missing", "1:OpeningStock+100,2:Adjustment+-3", "100->97*")]
    [InlineData(100, null, "1:OpeningStock+100", "100->100")]
    public async Task SimultaneousDuplicates_SaveOneCountAndAtMostOneMovement(int counted, string? note, string movements, string counts)
    {
        var product = await AddConfiguredAsync(100);
        await using var host = new Host(fixture.Database);
        var version = await VersionAsync(product);

        var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => host.TryCountAsync(AsOwner, product, new StockCountInput(counted, note), version, Key))));

        Assert.StartsWith("{", Assert.Single(answers.Distinct()), StringComparison.Ordinal);
        Assert.Equal(new State($"{counted}/0 Pack - #{movements.Split(',').Length}", movements, "Succeeded,Succeeded"), await StateAsync(product));
        Assert.Equal(counts, await CountsAsync(product));
    }

    /// <summary>
    /// Different keys with the same version: the first count with a difference changes the version, so every other one is refused with 412
    /// instead of overwriting it. Counts that agree with the system change nothing, so they are all recorded.
    /// </summary>
    [Fact]
    public async Task SimultaneousCountsAgainstTheSameVersion_NeverOverwriteEachOther()
    {
        await using var host = new Host(fixture.Database);
        var differing = await AddConfiguredAsync(100);
        var version = await VersionAsync(differing);

        // 80 to 91: every count differs from the 100 on hand. A count of 100 would agree with the stock, change no version and be recorded
        // as well (doc 28 §19.8), so it must not be among them.
        var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(number =>
            Task.Run(() => host.TryCountAsync(AsOwner, differing, new StockCountInput(80 + number, "Recount"), version, $"k{number}"))));

        var winner = Assert.Single(answers, answer => answer.StartsWith('{'));
        Assert.Equal(11, answers.Count(answer => answer == "version_mismatch 412"));
        var state = await StateAsync(differing);
        var onHand = int.Parse(state.Item.Split('/')[0], System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains($"\"OnHand\":{onHand},", winner, StringComparison.Ordinal);
        Assert.Equal(($"{onHand}/0 Pack - #2", 11), (state.Item, state.Audits.Split(',').Count(audit => audit == "Denied:version_mismatch")));
        Assert.Equal($"100->{onHand}*", await CountsAsync(differing));

        var agreeing = await AddConfiguredAsync(100);
        version = await VersionAsync(agreeing);
        answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(number => Task.Run(() => host.TryCountAsync(AsOwner, agreeing, Same, version, $"k{number}"))));
        Assert.All(answers, answer => Assert.StartsWith("{", answer, StringComparison.Ordinal));
        Assert.Equal((version, "100/0 Pack - #1"), (await VersionAsync(agreeing), (await StateAsync(agreeing)).Item));
        Assert.Equal(string.Join(',', Enumerable.Repeat("100->100", 6)), await CountsAsync(agreeing));
    }

    /// <summary>
    /// The count is written but not committed when another change of the same product arrives, or the other way round. A change that waits
    /// for the count is applied to the counted stock. A count that waits for a change was made against a version that no longer exists, so
    /// it is refused with 412 and the change stays: nothing is lost either way.
    /// </summary>
    [Theory]
    [InlineData("receipt", true, 147)]
    [InlineData("receipt", false, 150)]
    [InlineData("increase", true, 102)]
    [InlineData("increase", false, 105)]
    [InlineData("decrease", true, 94)]
    [InlineData("decrease", false, 97)]
    [InlineData("write-off", true, 95)]
    [InlineData("write-off", false, 98)]
    [InlineData("count", true, 97)]
    [InlineData("count", false, 90)]
    public async Task ACountAndAnotherChangeAtTheSameTime_NeverLoseEachOther(string other, bool countFirst, int onHand)
    {
        var product = await AddConfiguredAsync(100);
        var version = await VersionAsync(product); // what the person counted against
        await using Host first = new(fixture.Database), second = new(fixture.Database);
        Task<string> Count(Host host) => host.TryCountAsync(AsOwner, product, Less, version, Key);
        Task<string> Other(Host host) => other switch
        {
            "receipt" => host.TryReceiveAsync(AsOwner, product, new StockReceiptInput(50)),
            "increase" => host.TryAdjustAsync(AsOwner, product, new StockAdjustmentInput(5, "found"), "adjust"),
            "decrease" => host.TryAdjustAsync(AsOwner, product, new StockAdjustmentInput(-3, "lost"), "adjust"),
            "write-off" => host.TryWriteOffAsync(AsOwner, product, new StockWriteOffInput("damage", 2, "broken"), "write-off"),
            _ => host.TryCountAsync(AsOwner, product, new StockCountInput(90, "Recount"), version, "count-2")
        };
        Task<string>? waiting = null;
        first.Committing = async _ => { waiting = Task.Run(() => countFirst ? Other(second) : Count(second)); await WaitForLockWaitAsync(); };

        Assert.StartsWith("{", await (countFirst ? Count(first) : Other(first)), StringComparison.Ordinal);
        var later = await waiting!;

        var countWaited = !countFirst || other == "count";
        if (countWaited) Assert.Equal("version_mismatch 412", later);
        else Assert.StartsWith("{", later, StringComparison.Ordinal);
        Assert.Equal(1, second.Attempts);
        var state = await StateAsync(product);
        Assert.Equal($"{onHand}/0 Pack - #{(countWaited ? 2 : 3)}", state.Item);
        Assert.Equal(countWaited ? "Succeeded,Succeeded,Denied:version_mismatch" : "Succeeded,Succeeded,Succeeded", state.Audits);
        await HistoryAsync(product);
        // The count that waited for another operation's change is not recorded; one of two counts always is.
        Assert.Equal((other, countFirst) switch { ("count", false) => "100->90*", (_, false) => "", _ => "100->97*" }, await CountsAsync(product));
    }

    /// <summary>The other transaction holds the product's record and then wants the shop, so each waits for the other and MySQL ends ours.</summary>
    [Theory]
    [InlineData(97, "1:OpeningStock+100,2:Adjustment+-3")]
    [InlineData(100, "1:OpeningStock+100")]
    public async Task ADeadlock_IsRepeated_AndTheCountIsRecordedOnce(int counted, string movements)
    {
        var product = await AddConfiguredAsync(100);
        await using var host = new Host(fixture.Database);
        var version = await VersionAsync(product);
        await using var other = await fixture.Database.OpenAsync();
        await using var wrongOrder = await other.BeginTransactionAsync();
        Execute(other, wrongOrder, $"UPDATE `inventory_items` SET `LowStockThreshold` = 9 WHERE `ProductId` = '{product}'");

        var running = Task.Run(() => host.CountAsync(AsOwner, product, new StockCountInput(counted, "Evening count"), version, Key));
        await WaitForLockWaitAsync();
        Execute(other, wrongOrder, $"UPDATE `pooja_shops` SET `City` = 'Pune' WHERE `Id` = '{PartnerShop}'");
        await wrongOrder.RollbackAsync();

        Assert.Equal(counted, (await running).OnHand);
        Assert.Equal(MySqlErrorCode.LockDeadlock, MySqlCodeOf(Assert.IsType<LockConflictException>(Assert.Single(host.Repeated))));
        Assert.Equal(new State($"{counted}/0 Pack - #{movements.Split(',').Length}", movements, "Succeeded,Succeeded"), await StateAsync(product));
        Assert.Single((await CountsAsync(product)).Split(','));
    }

    /// <summary>
    /// §19.2: an unconfirmed commit is settled by looking up the key under the row lock. If the first commit was saved, the count with a
    /// difference has changed the version since, and the repetition still gets the first answer instead of 412.
    /// </summary>
    [Theory]
    [InlineData(true, 97)]
    [InlineData(false, 97)]
    [InlineData(true, 100)]
    [InlineData(false, 100)]
    public async Task AnUnconfirmedCommit_IsSettled_AndTheCountIsRecordedOnce(bool saved, int counted)
    {
        var product = await AddConfiguredAsync(100);
        await using var host = new Host(fixture.Database);
        var (input, version) = (new StockCountInput(counted, "Evening count"), await VersionAsync(product));
        if (saved) host.Committed = () => { host.Committed = null; throw new IOException("The confirmation was lost."); };
        else host.Committing = connection => ExecuteAsync($"KILL {((MySqlConnection)connection).ServerThread}");

        var answer = await host.CountAsync(AsOwner, product, input, version, Key);

        Assert.IsType<CommitOutcomeUnknownException>(Assert.Single(host.Repeated));
        Assert.Equal(Json(answer), await host.TryCountAsync(AsOwner, product, input, version, Key));
        Assert.Equal(counted, answer.OnHand);
        Assert.Equal("Succeeded,Succeeded", (await StateAsync(product)).Audits);
        Assert.Equal($"100->{counted}{(counted == 100 ? "" : "*")}", await CountsAsync(product));
    }

    /// <summary>
    /// The counts of a product in the order they were recorded, as expected->counted, with * for a linked movement. Checks what the database
    /// cannot (§6.5): the shop of every count is the product's, and a linked movement is the stock_count adjustment of exactly this count.
    /// </summary>
    private async Task<string> CountsAsync(Guid product)
    {
        await using var db = fixture.Database.CreateContext();
        var shop = await db.Products.AsNoTracking().Where(row => row.Id == product).Select(row => row.PoojaShopId).SingleAsync();
        var counts = await db.InventoryStockCounts.AsNoTracking().Where(row => row.ProductId == product).OrderBy(row => row.OccurredAtUtc).ThenBy(row => row.ResultVersionUtc).ToListAsync();
        var movements = await db.InventoryMovements.AsNoTracking().Where(row => row.ProductId == product).ToListAsync();
        foreach (var count in counts)
        {
            Assert.Equal(shop, count.ShopId);
            Assert.True(count.ReservedQuantity <= count.CountedQuantity && count.ReservedQuantity <= count.ExpectedQuantity);
            Assert.True(count.ActorType is InventoryActorType.Admin or InventoryActorType.Partner && count.ActorUserId != Guid.Empty);
            if (count.MovementId is not { } id)
            {
                Assert.Equal(count.ExpectedQuantity, count.CountedQuantity);
                continue;
            }
            var movement = movements.Single(row => row.Id == id);
            Assert.Equal((InventoryMovementType.Adjustment, InventoryReasons.StockCount, shop), (movement.Type, movement.ReasonCode, movement.ShopId));
            Assert.Equal((count.ExpectedQuantity, count.CountedQuantity, count.ReservedQuantity, count.ResultVersionUtc, count.OccurredAtUtc),
                (movement.OnHandBefore, movement.OnHandAfter, movement.ReservedAfter, movement.OccurredAtUtc, movement.OccurredAtUtc));
            Assert.Equal((count.RequestKey, count.RequestFingerprint, count.ActorUserId, count.Note), (movement.RequestKey, movement.RequestFingerprint, movement.ActorUserId!.Value, movement.Note));
        }
        // Only a count writes stock_count, and each of its movements belongs to exactly one count.
        Assert.Equal(movements.Count(row => row.ReasonCode == InventoryReasons.StockCount), counts.Count(count => count.MovementId is not null));
        return string.Join(',', counts.Select(count => $"{count.ExpectedQuantity}->{count.CountedQuantity}{(count.MovementId is null ? "" : "*")}"));
    }
}
