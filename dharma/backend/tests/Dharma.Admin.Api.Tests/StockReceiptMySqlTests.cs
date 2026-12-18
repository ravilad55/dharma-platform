using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Inventory step 2, part 3B.2: stock receipts on MySQL. Receipts of one product wait for each other at its inventory record, so none is
/// lost and none is counted twice. No API is started.
/// </summary>
public sealed class StockReceiptMySqlTests(InventoryTransactionFixture shared) : InventoryOperationMySqlTests(shared)
{
    private static readonly StockReceiptInput Input = new(50, "INV-20261216-001", "Diwali restock");

    [Fact]
    public async Task AReceipt_SavesBalanceMovementAndAudit_AndLeavesReservedUnitsAlone()
    {
        var product = await AddConfiguredAsync(12);
        await ExecuteAsync($"UPDATE `inventory_items` SET `ReservedQuantity` = 5, `LowStockThreshold` = 9 WHERE `ProductId` = '{product}'");
        await using var host = new Host(fixture.Database);
        var before = await ItemAsync(product);

        var answer = await host.ReceiveAsync(AsOwner, product, Input);

        var item = await ItemAsync(product);
        await using var db = fixture.Database.CreateContext();
        var movement = await db.InventoryMovements.AsNoTracking().SingleAsync(row => row.ProductId == product && row.MovementNumber == 2);
        Assert.Equal((62, 5, InventoryUnit.Pack, 9, 2, before.CreatedAtUtc), (item.OnHandQuantity, item.ReservedQuantity, item.Unit, item.LowStockThreshold, item.LastMovementNumber, item.CreatedAtUtc));
        Assert.Equal((PartnerShop, InventoryMovementType.Receipt, null, 12, 50, 62, 0, 5), (movement.ShopId, movement.Type, movement.ReasonCode, movement.OnHandBefore, movement.OnHandDelta, movement.OnHandAfter, movement.ReservedDelta, movement.ReservedAfter));
        Assert.Equal((InventoryActorType.Partner, fixture.Seeded.PartnerOwnerId, "operation"), (movement.ActorType, movement.ActorUserId!.Value, movement.CorrelationId));
        Assert.Equal(InventoryRequestKey.Of(fixture.Seeded.PartnerOwnerId, InventoryOperation.Receipt, ReceiptKey), movement.RequestKey);
        // The fingerprint of what MySQL holds is the one that was stored for the request.
        Assert.Equal(InventoryRequestFingerprint.Receipt(movement.ShopId, product, movement.OnHandDelta, movement.ReferenceNumber, movement.Note), movement.RequestFingerprint);
        Assert.Equal(("INV-20261216-001", "Diwali restock"), (movement.ReferenceNumber, movement.Note));
        Assert.True(item.UpdatedAtUtc > before.UpdatedAtUtc);
        Assert.Equal((item.UpdatedAtUtc, EntityVersion.Of(item.UpdatedAtUtc)), (movement.OccurredAtUtc, answer.Version));
        Assert.Equal((movement.Id, 62, 5, 57), (Assert.Single(answer.Movements).Id, answer.OnHand, answer.Reserved, answer.Available));
        Assert.Equal("Succeeded,Succeeded", (await StateAsync(product)).Audits);
    }

    [Fact]
    public async Task ARepetition_GetsTheSameAnswer_AlsoAfterLaterChanges_AndWritesNothing()
    {
        var product = await AddConfiguredAsync(12);
        await using var host = new Host(fixture.Database);
        var first = await host.TryReceiveAsync(AsOwner, product, Input);
        await host.ReceiveAsync(AsOwner, product, Input with { Quantity = 3 }, "receipt-2");
        await ExecuteAsync($"UPDATE `inventory_items` SET `LowStockThreshold` = 9 WHERE `ProductId` = '{product}'");
        var before = await StateAsync(product);

        Assert.Equal(first, await host.TryReceiveAsync(AsOwner, product, Input));
        Assert.Equal(before, await StateAsync(product));
        Assert.Equal("idempotency_conflict 409", await host.TryReceiveAsync(AsOwner, product, Input with { Quantity = 51 }));

        Assert.StartsWith("{", first, StringComparison.Ordinal);
        Assert.Equal(new State("65/0 Pack 9 #3", "1:OpeningStock+12,2:Receipt+50,3:Receipt+3", "Succeeded,Succeeded,Succeeded,Denied:idempotency_conflict"), await StateAsync(product));
    }

    [Fact]
    public async Task RefusedRequests_ChangeNothing()
    {
        var (own, foreign, unconfigured) = (await AddConfiguredAsync(12), await AddProductAsync(DharmaShop), await AddProductAsync());
        var stranger = ProductAccess.ShopOwner(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "stranger"), PartnerShop);
        await using var host = new Host(fixture.Database);
        await host.OpenAsync(AsAdmin, foreign, new OpeningStockInput("piece", 1));

        Assert.Equal("inventory_not_configured 409", await host.TryReceiveAsync(AsOwner, unconfigured, Input));
        Assert.Equal("product_not_found 404", await host.TryReceiveAsync(AsOwner, foreign, Input));
        Assert.Equal("shop_not_found 404", await host.TryReceiveAsync(stranger, own, Input));
        // Invalid input is not audited, also when only the locked shop shows that the note is missing.
        Assert.Equal("inventory_invalid 400", await host.TryReceiveAsync(AsAdmin, own, Input with { Note = null }));
        Assert.Equal("inventory_invalid 400", await host.TryReceiveAsync(AsOwner, own, Input with { Quantity = 2.5m }));
        Assert.Equal("inventory_invalid 400", await host.TryReceiveAsync(AsOwner, own, Input with { Quantity = 1_000_001 }));

        Assert.Equal(new State("none", "", "Denied:inventory_not_configured"), await StateAsync(unconfigured));
        Assert.Equal(new State("1/0 Piece - #1", "1:OpeningStock+1", "Succeeded,Denied:shop_not_owned"), await StateAsync(foreign));
        Assert.Equal(new State("12/0 Pack - #1", "1:OpeningStock+12", "Succeeded,Denied:shop_not_owned"), await StateAsync(own));
        // The administrators' route names no shop: it is the shop of the product.
        Assert.Equal((DharmaShop, 51), await host.ReceiveAsync(AsAdmin, foreign, Input with { Note = null }) is var answer ? (answer.ShopId, answer.OnHand) : default);
    }

    /// <summary>The second request starts while the first is written but not committed. It waits, and then sees the first one's result.</summary>
    [Theory]
    [InlineData("same request", "62/0 Pack - #2", "Succeeded,Succeeded")]
    [InlineData("other payload", "62/0 Pack - #2", "Succeeded,Succeeded,Denied:idempotency_conflict")]
    [InlineData("other key", "112/0 Pack - #3", "Succeeded,Succeeded,Succeeded")]
    public async Task AReceiptDuringAnUncommittedOne_WaitsForIt(string second, string item, string audits)
    {
        var product = await AddConfiguredAsync(12);
        await using Host first = new(fixture.Database), other = new(fixture.Database);
        Task<string>? waiting = null;
        first.Committing = async _ =>
        {
            waiting = Task.Run(() => other.TryReceiveAsync(AsOwner, product, second == "other payload" ? Input with { Quantity = 7 } : Input, second == "other key" ? "receipt-2" : ReceiptKey));
            await WaitForLockWaitAsync();
        };

        var saved = await first.TryReceiveAsync(AsOwner, product, Input);
        var answer = await waiting!;

        Assert.StartsWith("{", saved, StringComparison.Ordinal);
        if (second == "same request") Assert.Equal(saved, answer);
        else if (second == "other payload") Assert.Equal("idempotency_conflict 409", answer);
        else Assert.Contains("\"OnHandBefore\":62,\"OnHandDelta\":50,\"OnHandAfter\":112", answer, StringComparison.Ordinal);
        Assert.Equal(1, other.Attempts);
        var state = await StateAsync(product);
        Assert.Equal((item, audits), (state.Item, state.Audits));
    }

    [Fact]
    public async Task ManySimultaneousReceipts_AreAllAdded_ButOneKeyOnlyOnce()
    {
        await using var host = new Host(fixture.Database);
        async Task<string[]> RunAsync(Guid product, Func<int, string> key) =>
            await Task.WhenAll(Enumerable.Range(0, 12).Select(number => Task.Run(() => host.TryReceiveAsync(AsOwner, product, Input, key(number)))));

        var one = await AddConfiguredAsync(12);
        Assert.StartsWith("{", Assert.Single((await RunAsync(one, _ => ReceiptKey)).Distinct()), StringComparison.Ordinal);
        Assert.Equal(new State("62/0 Pack - #2", "1:OpeningStock+12,2:Receipt+50", "Succeeded,Succeeded"), await StateAsync(one));

        var many = await AddConfiguredAsync(12);
        Assert.All(await RunAsync(many, number => $"k{number}"), answer => Assert.StartsWith("{", answer, StringComparison.Ordinal));
        Assert.Equal("612/0 Pack - #13", (await StateAsync(many)).Item);

        // Room for exactly one of them: the limit is checked against the locked balance.
        var full = await AddConfiguredAsync(InventoryRules.MaxQuantity - 50);
        var answers = await RunAsync(full, number => $"k{number}");
        Assert.Single(answers, answer => answer.StartsWith('{'));
        Assert.Equal(11, answers.Count(answer => answer == "inventory_invalid 400"));
        Assert.Equal(new State("1000000/0 Pack - #2", "1:OpeningStock+999950,2:Receipt+50", ""), await StateAsync(full) with { Audits = "" });
        Assert.Equal(11, (await StateAsync(full)).Audits.Split(',').Count(audit => audit == "Denied:inventory_invalid"));
    }

    /// <summary>
    /// A valid quantity that the current stock has no room for: one Denied record and no other trace. If that record cannot be written
    /// either, the person still gets the same answer.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AReceiptAboveTheMaximum_ChangesNothing_AndIsAnsweredAlsoIfItsAuditFails(bool auditWorks)
    {
        var product = await AddConfiguredAsync(12);
        await using var host = new Host(fixture.Database);
        var before = await ItemAsync(product);
        if (!auditWorks)
            await ExecuteAsync("CREATE TRIGGER `refuse_denied_audit` BEFORE INSERT ON `admin_audit_events` FOR EACH ROW " +
                $"IF NEW.`TargetId` = '{product}' AND NEW.`Outcome` = 'Denied' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'audit refused'; END IF");
        try
        {
            var error = await Assert.ThrowsAsync<CatalogAdminException>(() => host.ReceiveAsync(AsOwner, product, Input with { Quantity = 999_989 }));

            Assert.Equal(("inventory_invalid", 400), (error.Code, error.Status));
            Assert.Equal(["At most 1000000 units can be on hand, and 12 already are."], error.Errors!["quantity"]);
        }
        finally
        {
            if (!auditWorks) await ExecuteAsync("DROP TRIGGER `refuse_denied_audit`");
        }

        Assert.Equal(1, host.Attempts);
        Assert.Equal(new State("12/0 Pack - #1", "1:OpeningStock+12", auditWorks ? "Succeeded,Denied:inventory_invalid" : "Succeeded"), await StateAsync(product));
        Assert.Equal(before.UpdatedAtUtc, (await ItemAsync(product)).UpdatedAtUtc);
        // The refused key is still free.
        Assert.Equal(62, (await host.ReceiveAsync(AsOwner, product, Input)).OnHand);
    }

    /// <summary>The other transaction holds the product's record and then wants the shop, so each waits for the other and MySQL ends ours.</summary>
    [Fact]
    public async Task ADeadlock_IsRepeated_AndTheGoodsAreAddedOnce()
    {
        var product = await AddConfiguredAsync(12);
        await using var host = new Host(fixture.Database);
        await using var other = await fixture.Database.OpenAsync();
        await using var wrongOrder = await other.BeginTransactionAsync();
        Execute(other, wrongOrder, $"UPDATE `inventory_items` SET `LowStockThreshold` = 9 WHERE `ProductId` = '{product}'");

        var running = Task.Run(() => host.ReceiveAsync(AsOwner, product, Input));
        await WaitForLockWaitAsync();
        Execute(other, wrongOrder, $"UPDATE `pooja_shops` SET `City` = 'Pune' WHERE `Id` = '{PartnerShop}'");
        await wrongOrder.RollbackAsync();

        Assert.Equal(62, (await running).OnHand);
        Assert.Equal(MySqlErrorCode.LockDeadlock, MySqlCodeOf(Assert.IsType<LockConflictException>(Assert.Single(host.Repeated))));
        Assert.Equal(new State("62/0 Pack - #2", "1:OpeningStock+12,2:Receipt+50", "Succeeded,Succeeded"), await StateAsync(product));
    }

    /// <summary>The commit was saved but not confirmed, or never arrived. The client cannot tell them apart; the goods are added once either way.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnconfirmedCommit_IsSettled_AndTheGoodsAreAddedOnce(bool saved)
    {
        var product = await AddConfiguredAsync(12);
        await using var host = new Host(fixture.Database);
        if (saved) host.Committed = () => { host.Committed = null; throw new IOException("The confirmation was lost."); };
        else host.Committing = connection => ExecuteAsync($"KILL {((MySqlConnection)connection).ServerThread}");

        var answer = await host.ReceiveAsync(AsOwner, product, Input);

        Assert.IsType<CommitOutcomeUnknownException>(Assert.Single(host.Repeated));
        Assert.Equal(Json(answer), await host.TryReceiveAsync(AsOwner, product, Input));
        Assert.Equal(new State("62/0 Pack - #2", "1:OpeningStock+12,2:Receipt+50", "Succeeded,Succeeded"), await StateAsync(product));
    }

    [Fact]
    public async Task AnOutcomeThatStaysUnknown_IsAnsweredWith503_AndTheSameKeyGetsTheAnswerLater()
    {
        var product = await AddConfiguredAsync(12);
        await using var host = new Host(fixture.Database);
        host.Committed = () => { host.ConnectionsFail = true; throw new IOException("The confirmation was lost."); };

        Assert.Equal("inventory_outcome_unknown 503", await host.TryReceiveAsync(AsOwner, product, Input));
        (host.Committed, host.ConnectionsFail) = (null, false);

        Assert.Equal(62, (await host.ReceiveAsync(AsOwner, product, Input)).OnHand);
        Assert.Equal(new State("62/0 Pack - #2", "1:OpeningStock+12,2:Receipt+50", "Succeeded,Succeeded"), await StateAsync(product));
    }

    /// <summary>Without its audit record the stock stays as it was, and the key stays free.</summary>
    [Fact]
    public async Task ASuccessAuditThatCannotBeSaved_RollsTheReceiptBack()
    {
        var product = await AddConfiguredAsync(12);
        await using var host = new Host(fixture.Database);
        await ExecuteAsync("CREATE TRIGGER `refuse_receipt_audit` BEFORE INSERT ON `admin_audit_events` FOR EACH ROW " +
            $"IF NEW.`TargetId` = '{product}' AND NEW.`Outcome` = 'Succeeded' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'audit refused'; END IF");
        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => host.ReceiveAsync(AsOwner, product, Input));
            Assert.Equal(new State("12/0 Pack - #1", "1:OpeningStock+12", "Succeeded,Failed:unexpected_error"), await StateAsync(product));
        }
        finally
        {
            await ExecuteAsync("DROP TRIGGER `refuse_receipt_audit`");
        }

        Assert.Equal(62, (await host.ReceiveAsync(AsOwner, product, Input)).OnHand);
    }

    /// <summary>A product with opening stock, entered with the real operation.</summary>
    private async Task<Guid> AddConfiguredAsync(int quantity)
    {
        var product = await AddProductAsync();
        await using var host = new Host(fixture.Database);
        await host.OpenAsync(AsOwner, product, new OpeningStockInput("pack", quantity));
        return product;
    }

    private async Task<InventoryItemRecord> ItemAsync(Guid product)
    {
        await using var db = fixture.Database.CreateContext();
        return await db.InventoryItems.AsNoTracking().SingleAsync(row => row.ProductId == product);
    }
}
