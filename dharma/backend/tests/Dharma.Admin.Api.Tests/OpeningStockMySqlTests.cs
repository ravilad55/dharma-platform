using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Inventory step 2, part 3B.1: opening stock on MySQL. The inventory record does not exist yet, so there is no row to lock. The races
/// are forced at both points where that matters: while the other request is not committed yet, and after both have seen no record.
/// No API is started.
/// </summary>
public sealed class OpeningStockMySqlTests(InventoryTransactionFixture shared) : InventoryOperationMySqlTests(shared)
{
    private const string Key = OpeningKey;
    private static readonly OpeningStockInput Input = new("pack", 25, 5, "First shelf");
    private static readonly StockReceiptInput Delivery = new(2);

    /// <summary>How the second of two requests relates to the first.</summary>
    public enum Second { SameRequest, SameKeyOtherPayload, OtherKey }

    [Fact]
    public async Task OpeningStock_SavesBalanceMovementAndAudit_ThatMatchTheRequest()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        Assert.Equal(new State("none", "", ""), await StateAsync(product)); // a new product is not configured, and nothing opens it by itself

        var answer = await host.OpenAsync(AsOwner, product, Input);

        await using var db = fixture.Database.CreateContext();
        var item = await db.InventoryItems.AsNoTracking().SingleAsync(row => row.ProductId == product);
        var movement = await db.InventoryMovements.AsNoTracking().SingleAsync(row => row.ProductId == product);
        Assert.Equal((25, 0, InventoryUnit.Pack, 5, 1), (item.OnHandQuantity, item.ReservedQuantity, item.Unit, item.LowStockThreshold, item.LastMovementNumber));
        Assert.Equal((PartnerShop, 1, InventoryMovementType.OpeningStock, null, 0, 25, 25), (movement.ShopId, movement.MovementNumber, movement.Type, movement.ReasonCode, movement.OnHandBefore, movement.OnHandDelta, movement.OnHandAfter));
        Assert.Equal((0, 0, "First shelf", InventoryActorType.Partner, fixture.Seeded.PartnerOwnerId, "operation"), (movement.ReservedDelta, movement.ReservedAfter, movement.Note, movement.ActorType, movement.ActorUserId!.Value, movement.CorrelationId));
        Assert.Equal(InventoryRequestKey.Of(fixture.Seeded.PartnerOwnerId, InventoryOperation.OpeningStock, Key), movement.RequestKey);
        // The fingerprint of what MySQL holds, balance and movement together, is the one that was stored for the request.
        Assert.Equal(InventoryRequestFingerprint.OpeningStock(movement.ShopId, item.ProductId, item.Unit, item.OnHandQuantity, item.LowStockThreshold, movement.Note), movement.RequestFingerprint);
        // One time for everything, and the answer carries it as the first version.
        Assert.Equal((item.UpdatedAtUtc, item.UpdatedAtUtc, EntityVersion.Of(item.UpdatedAtUtc)), (item.CreatedAtUtc, movement.OccurredAtUtc, answer.Version));
        Assert.Equal((movement.Id, 25, 0, 25), (Assert.Single(answer.Movements).Id, answer.OnHand, answer.Reserved, answer.Available));
        Assert.Equal("Succeeded", (await StateAsync(product)).Audits);
    }

    [Fact]
    public async Task ARepetition_GetsTheSameAnswer_AlsoAfterLaterChanges_AndWritesNothing()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        var first = Json(await host.OpenAsync(AsOwner, product, Input));
        await host.ReceiveAsync(AsOwner, product, Delivery);
        await ExecuteAsync($"UPDATE `inventory_items` SET `LowStockThreshold` = 9, `Unit` = 'Piece' WHERE `ProductId` = '{product}'");
        await ExecuteAsync($"UPDATE `products` SET `Name` = 'Renamed' WHERE `Id` = '{product}'");
        var before = await StateAsync(product);

        Assert.Equal(first, Json(await host.OpenAsync(AsOwner, product, Input)));

        Assert.Equal(new State("27/0 Piece 9 #2", "1:OpeningStock+25,2:Receipt+2", "Succeeded,Succeeded"), before);
        Assert.Equal(before, await StateAsync(product));
    }

    [Fact]
    public async Task RefusedRequests_LeaveNoInventory()
    {
        var (own, foreign) = (await AddProductAsync(), await AddProductAsync(DharmaShop));
        var stranger = ProductAccess.ShopOwner(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "stranger"), PartnerShop);
        var elsewhere = ProductAccess.ShopOwner(new AuditActor(fixture.Seeded.PartnerOwnerId, Guid.NewGuid(), "elsewhere"), DharmaShop);
        await using var host = new Host(fixture.Database);

        Assert.Equal("product_not_found 404", await host.TryOpenAsync(AsOwner, foreign, Input));
        Assert.Equal("shop_not_found 404", await host.TryOpenAsync(elsewhere, foreign, Input));
        Assert.Equal("shop_not_found 404", await host.TryOpenAsync(stranger, own, Input));
        // An administrator in a partner's shop explains the change. Like the invalid quantity and unit, that is not audited.
        Assert.Equal("inventory_invalid 400", await host.TryOpenAsync(AsAdmin, own, Input with { Note = null }));
        Assert.Equal("inventory_invalid 400", await host.TryOpenAsync(AsOwner, own, Input with { Quantity = 2.5m }));
        Assert.Equal("inventory_invalid 400", await host.TryOpenAsync(AsOwner, own, Input with { Unit = "kg" }));

        Assert.Equal(new State("none", "", "Denied:shop_not_owned,Denied:shop_not_owned"), await StateAsync(foreign));
        Assert.Equal(new State("none", "", "Denied:shop_not_owned"), await StateAsync(own));
        // The administrators' route names no shop: it is the shop of the product.
        Assert.Equal(DharmaShop, (await host.OpenAsync(AsAdmin, foreign, Input with { Note = null })).ShopId);
        Assert.Equal(PartnerShop, (await host.OpenAsync(AsAdmin, own, Input)).ShopId);
    }

    [Fact]
    public async Task AConfiguredProduct_IsNeverOverwritten_AlsoIfItWasOpenedWithZero()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        await host.OpenAsync(AsOwner, product, new OpeningStockInput("piece", 0));

        Assert.Equal("inventory_already_configured 409", await host.TryOpenAsync(AsOwner, product, Input, "second"));
        Assert.Equal("inventory_already_configured 409", await host.TryOpenAsync(AsAdmin, product, Input));

        Assert.Equal(new State("0/0 Piece - #1", "1:OpeningStock+0", "Succeeded,Denied:inventory_already_configured,Denied:inventory_already_configured"), await StateAsync(product));
    }

    /// <summary>
    /// Both requests have seen no record, so no lock keeps them apart. The second one is saved completely just before the first one writes.
    /// MySQL then refuses the first one's record by its primary key, and the next attempt finds what the second one saved.
    /// </summary>
    [Theory]
    [InlineData(Second.SameRequest, "25/0 Pack 5 #1", "Succeeded")]
    [InlineData(Second.SameKeyOtherPayload, "7/0 Pack 5 #1", "Succeeded,Denied:idempotency_conflict")]
    [InlineData(Second.OtherKey, "25/0 Pack 5 #1", "Succeeded,Denied:inventory_already_configured")]
    public async Task TwoOpeningsThatBothSawNoRecord_SaveOne(Second second, string item, string audits)
    {
        var product = await AddProductAsync();
        await using Host slow = new(fixture.Database), fast = new(fixture.Database);
        var winner = string.Empty;
        slow.BeforeInsert = async () => winner = await TryAsync(fast, product, second);

        var loser = await slow.TryOpenAsync(AsOwner, product, Input);

        Assert.StartsWith("{", winner, StringComparison.Ordinal);
        Assert.Equal(AnswerOf(second, winner), loser);
        Assert.IsType<DuplicateKeyException>(Assert.Single(slow.Repeated));
        Assert.Equal((2, 1), (slow.Attempts, fast.Attempts));
        Assert.Equal(new State(item, second == Second.SameKeyOtherPayload ? "1:OpeningStock+7" : "1:OpeningStock+25", audits), await StateAsync(product));
    }

    /// <summary>
    /// The first request has written its record but not committed it. FOR UPDATE finds that record and waits for it, so the second request
    /// looks up its key only when the first one is settled. It needs no second attempt.
    /// </summary>
    [Theory]
    [InlineData(Second.SameRequest, "Succeeded")]
    [InlineData(Second.SameKeyOtherPayload, "Succeeded,Denied:idempotency_conflict")]
    [InlineData(Second.OtherKey, "Succeeded,Denied:inventory_already_configured")]
    public async Task AnOpeningDuringAnUncommittedOne_WaitsForIt(Second second, string audits)
    {
        var product = await AddProductAsync();
        await using Host first = new(fixture.Database), other = new(fixture.Database);
        Task<string>? waiting = null;
        first.Committing = async _ => { waiting = Task.Run(() => TryAsync(other, product, second)); await WaitForLockWaitAsync(); };

        var saved = await first.TryOpenAsync(AsOwner, product, Input);

        Assert.StartsWith("{", saved, StringComparison.Ordinal);
        Assert.Equal(AnswerOf(second, saved), await waiting!);
        Assert.Equal(1, other.Attempts);
        Assert.Equal(new State("25/0 Pack 5 #1", "1:OpeningStock+25", audits), await StateAsync(product));
    }

    /// <summary>The same for another operation, here a receipt: it waits, and adds to the opening stock.</summary>
    [Fact]
    public async Task AReceiptDuringAnUncommittedOpening_AddsToIt_AndOneBeforeItIsRefused()
    {
        var product = await AddProductAsync();
        await using Host opening = new(fixture.Database), receiving = new(fixture.Database);
        Assert.Equal("inventory_not_configured", (await Assert.ThrowsAsync<CatalogAdminException>(() => receiving.ReceiveAsync(AsOwner, product, Delivery))).Code);
        Task<StockChangeDto>? waiting = null;
        opening.Committing = async _ => { waiting = Task.Run(() => receiving.ReceiveAsync(AsOwner, product, Delivery)); await WaitForLockWaitAsync(); };

        Assert.Equal(25, (await opening.OpenAsync(AsOwner, product, Input)).OnHand);

        var receipt = await waiting!;
        Assert.Equal((27, 2), (receipt.OnHand, receipt.Movements[0].Number));
        Assert.Equal(new State("27/0 Pack 5 #2", "1:OpeningStock+25,2:Receipt+2", "Denied:inventory_not_configured,Succeeded,Succeeded"), await StateAsync(product));
    }

    /// <summary>All wait for a record that then disappears again. Whatever MySQL makes of that, exactly one of them opens the stock.</summary>
    [Fact]
    public async Task OpeningsThatWaitedForARolledBackOne_SaveExactlyOne()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        await using var other = await fixture.Database.OpenAsync();
        await using var abandoned = await other.BeginTransactionAsync();
        Execute(other, abandoned, InsertItem(product));

        var running = Enumerable.Range(0, 4).Select(number => Task.Run(() => host.TryOpenAsync(AsOwner, product, Input, $"k{number}"))).ToArray();
        await WaitForLockWaitAsync(waiting: 4);
        await abandoned.RollbackAsync();
        var answers = await Task.WhenAll(running);

        Assert.Single(answers, answer => answer.StartsWith('{'));
        Assert.Equal(3, answers.Count(answer => answer == "inventory_already_configured 409"));
        var state = await StateAsync(product);
        Assert.Equal(("25/0 Pack 5 #1", "1:OpeningStock+25"), (state.Item, state.Movements));
    }

    [Fact]
    public async Task ManySimultaneousOpenings_SaveOne_ForOneKeyAndForManyKeys()
    {
        await using var host = new Host(fixture.Database);
        async Task<string[]> RunAsync(Guid product, Func<int, string> key) =>
            await Task.WhenAll(Enumerable.Range(0, 12).Select(number => Task.Run(() => host.TryOpenAsync(AsOwner, product, Input, key(number)))));

        var one = await AddProductAsync();
        Assert.StartsWith("{", Assert.Single((await RunAsync(one, _ => Key)).Distinct()), StringComparison.Ordinal);
        Assert.Equal(new State("25/0 Pack 5 #1", "1:OpeningStock+25", "Succeeded"), await StateAsync(one));

        var many = await AddProductAsync();
        var answers = await RunAsync(many, number => $"k{number}");
        Assert.Single(answers, answer => answer.StartsWith('{'));
        Assert.Equal(11, answers.Count(answer => answer == "inventory_already_configured 409"));
        var state = await StateAsync(many);
        Assert.Equal(("25/0 Pack 5 #1", "1:OpeningStock+25"), (state.Item, state.Movements));
    }

    /// <summary>The other transaction holds the product's record and then wants the shop, so each waits for the other and MySQL ends ours.</summary>
    [Fact]
    public async Task ADeadlock_IsRepeated_AndTheStockIsOpenedOnce()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        await using var other = await fixture.Database.OpenAsync();
        await using var wrongOrder = await other.BeginTransactionAsync();
        Execute(other, wrongOrder, InsertItem(product));

        var running = Task.Run(() => host.OpenAsync(AsOwner, product, Input));
        await WaitForLockWaitAsync();
        Execute(other, wrongOrder, $"UPDATE `pooja_shops` SET `City` = 'Pune' WHERE `Id` = '{PartnerShop}'");
        await wrongOrder.RollbackAsync();

        Assert.Equal(25, (await running).OnHand);
        Assert.Equal(MySqlErrorCode.LockDeadlock, MySqlCodeOf(Assert.IsType<LockConflictException>(Assert.Single(host.Repeated))));
        Assert.Equal(new State("25/0 Pack 5 #1", "1:OpeningStock+25", "Succeeded"), await StateAsync(product));
    }

    [Fact]
    public async Task ASavedButUnconfirmedOpening_IsRecognised()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        host.Committed = () => { host.Committed = null; throw new IOException("The confirmation was lost."); };

        var answer = await host.OpenAsync(AsOwner, product, Input);

        Assert.IsType<CommitOutcomeUnknownException>(Assert.Single(host.Repeated));
        Assert.Equal(Json(answer), Json(await host.OpenAsync(AsOwner, product, Input)));
        Assert.Equal(new State("25/0 Pack 5 #1", "1:OpeningStock+25", "Succeeded"), await StateAsync(product));
    }

    /// <summary>The connection is cut just before the commit. MySQL rolls back, and the client sees the same kind of error as above.</summary>
    [Fact]
    public async Task AnOpeningWhoseCommitNeverArrived_IsAppliedOnce()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        host.Committing = connection => ExecuteAsync($"KILL {((MySqlConnection)connection).ServerThread}");

        Assert.Equal(25, (await host.OpenAsync(AsOwner, product, Input)).OnHand);

        Assert.IsType<CommitOutcomeUnknownException>(Assert.Single(host.Repeated));
        Assert.Equal(new State("25/0 Pack 5 #1", "1:OpeningStock+25", "Succeeded"), await StateAsync(product));
    }

    [Fact]
    public async Task AnOutcomeThatStaysUnknown_IsAnsweredWith503_AndTheSameKeyGetsTheAnswerLater()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        host.Committed = () => { host.ConnectionsFail = true; throw new IOException("The confirmation was lost."); };

        Assert.Equal("inventory_outcome_unknown 503", await host.TryOpenAsync(AsOwner, product, Input));
        (host.Committed, host.ConnectionsFail) = (null, false);

        Assert.Equal(25, (await host.OpenAsync(AsOwner, product, Input)).OnHand);
        Assert.Equal(new State("25/0 Pack 5 #1", "1:OpeningStock+25", "Succeeded"), await StateAsync(product));
    }

    /// <summary>Without its audit record the product stays unconfigured, and the key stays free.</summary>
    [Fact]
    public async Task ASuccessAuditThatCannotBeSaved_RollsTheOpeningBack()
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        await ExecuteAsync("CREATE TRIGGER `refuse_opening_audit` BEFORE INSERT ON `admin_audit_events` FOR EACH ROW " +
            $"IF NEW.`TargetId` = '{product}' AND NEW.`Outcome` = 'Succeeded' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'audit refused'; END IF");
        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => host.OpenAsync(AsOwner, product, Input));
            Assert.Equal(new State("none", "", "Failed:unexpected_error"), await StateAsync(product));
        }
        finally
        {
            await ExecuteAsync("DROP TRIGGER `refuse_opening_audit`");
        }

        Assert.Equal(25, (await host.OpenAsync(AsOwner, product, Input)).OnHand);
        Assert.Equal(new State("25/0 Pack 5 #1", "1:OpeningStock+25", "Failed:unexpected_error,Succeeded"), await StateAsync(product));
    }

    // ---- Requests

    private Task<string> TryAsync(Host host, Guid product, Second second) =>
        host.TryOpenAsync(AsOwner, product, second == Second.SameKeyOtherPayload ? Input with { Quantity = 7 } : Input, second == Second.OtherKey ? "opening-2" : Key);

    /// <summary>What the request that was not saved gets, given the answer of the one that was.</summary>
    private static string AnswerOf(Second second, string saved) => second switch
    {
        Second.SameRequest => saved,
        Second.SameKeyOtherPayload => "idempotency_conflict 409",
        _ => "inventory_already_configured 409"
    };
}
