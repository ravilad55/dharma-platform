using System.Globalization;
using System.Text.Json;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Dharma.Tests.Catalog;

namespace Dharma.Unit.Tests;

/// <summary>
/// Inventory step 2, part 3B.3: what a stock adjustment accepts, refuses, records and answers. The runner is the real one; locks, races and
/// lost commits are tested on MySQL in StockAdjustmentMySqlTests.
/// </summary>
public sealed class StockAdjustmentTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly StockAdjustmentInput Found = new(5, "found", "Behind the shelf");
    private static readonly StockAdjustmentInput Lost = new(-3, "lost", "Missing after the fair");
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private readonly FakeInventoryDatabase database = new();
    private readonly InMemoryCatalogAdminStore products = new();
    private readonly Guid shop = Guid.NewGuid();
    private readonly Guid product;

    public StockAdjustmentTests()
    {
        product = products.AddProduct(shop, "Ganesh Pooja Mart", products.AddCategory("Kits"), "Diya set", "DIYA-1").Id;
        database.ProductShop = shop;
        database.Shop = new LockedShop(shop, Owner, ShopOperatedBy.Partner, true);
    }

    private ProductAccess AsOwner => ProductAccess.ShopOwner(new AuditActor(Owner, Guid.NewGuid(), "corr-owner"), shop);
    private static ProductAccess AsAdmin => ProductAccess.Administrator(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "corr-admin"));

    [Theory]
    [InlineData(5, "found", 105)]
    [InlineData(-3, "lost", 97)]
    [InlineData(2, "entry_error", 102)]
    [InlineData(-2, "returned_to_supplier", 98)]
    [InlineData(-100, "other", 0)]
    public async Task AnAdjustment_ChangesTheBalance_WithOneAdjustmentMovementAndOneAudit(int change, string reason, int onHand)
    {
        await OpenAsync(100);

        var answer = await AdjustAsync(AsOwner, new StockAdjustmentInput(change, reason, "Checked twice"));

        var (balance, recording) = database.Saved[^1];
        Assert.Equal((product, onHand, 0, 2, null), (balance!.ProductId, balance.Balance.OnHand, balance.Balance.Reserved, balance.LastMovementNumber, balance.Configuration));
        var movement = recording.Movement!;
        Assert.Equal((InventoryMovementType.Adjustment, reason, 100, change, onHand, null), (movement.Type, movement.ReasonCode, movement.OnHandBefore, movement.OnHandDelta, movement.OnHandAfter, movement.ReferenceNumber));
        Assert.Equal(("Checked twice", InventoryActorType.Partner, Owner, shop), (movement.Note, movement.ActorType, movement.ActorUserId!.Value, movement.ShopId));
        Assert.Equal(InventoryRequestFingerprint.Adjustment(shop, product, change, reason, "Checked twice"), movement.RequestFingerprint);
        Assert.True(balance.VersionUtc > database.Saved[0].Balance!.VersionUtc);

        var audit = database.Audits[^1];
        Assert.Equal(("inventory.stock.adjust", AdminAuditOutcome.Succeeded, reason), (audit.Action, audit.Outcome, audit.Reason));
        Assert.Equal(("100", onHand.ToString(CultureInfo.InvariantCulture), "2"), (audit.Before!["onHand"], audit.After!["onHand"], audit.After["movementNumber"]));
        Assert.Equal((onHand, 0, onHand, "adjustment", reason), (answer.OnHand, answer.Reserved, answer.Available, answer.Movements[0].Type, answer.Movements[0].Reason));
    }

    /// <summary>The whole answer, as a client sees it (§10.3).</summary>
    [Fact]
    public async Task TheAnswer_HoldsOnlyRecordedFacts()
    {
        await OpenAsync(100);

        var json = JsonSerializer.SerializeToElement(await AdjustAsync(AsOwner, Lost), WebJson);

        Assert.Equal(["productId", "shopId", "onHand", "reserved", "available", "updatedAtUtc", "version", "movements"], json.EnumerateObject().Select(property => property.Name));
        var movement = Assert.Single(json.GetProperty("movements").EnumerateArray().ToArray());
        Assert.Equal($$"""{"id":"{{database.Saved[^1].Recording.Movement!.Id}}","number":2,"type":"adjustment","reason":"lost","onHandBefore":100,"onHandDelta":-3,"onHandAfter":97,"reservedDelta":0,"reservedAfter":0,"referenceNumber":null,"note":"Missing after the fair","actor":"partner"}""",
            movement.GetRawText());
    }

    /// <summary>§3.2, R2 and R3: unknown stock is not 0, and an adjustment never creates opening stock.</summary>
    [Fact]
    public async Task AProductWithoutOpeningStock_IsRefused_InBothDirections()
    {
        Assert.Equal(("inventory_not_configured", 409), await RefusedAsync(AsOwner, Found) is var up ? (up.Code, up.Status) : default);
        Assert.Equal("inventory_not_configured", (await RefusedAsync(AsOwner, Lost)).Code);

        Assert.Empty(database.Saved);
        Assert.Equal(["inventory.stock.adjust Denied:inventory_not_configured", "inventory.stock.adjust Denied:inventory_not_configured"], Audits());
    }

    [Theory]
    [InlineData(null, "found", null, "quantityChange")]
    [InlineData("0", "found", null, "quantityChange")]
    [InlineData("2.5", "found", null, "quantityChange")]
    [InlineData("-0.5", "lost", null, "quantityChange")]
    [InlineData("1000001", "found", null, "quantityChange")]
    [InlineData("-1000001", "lost", null, "quantityChange")]
    [InlineData("5", null, null, "reason")]
    [InlineData("5", " ", null, "reason")]
    [InlineData("5", "lost", null, "reason")]                 // a decrease reason for an increase
    [InlineData("-5", "found", null, "reason")]               // and the other way round
    [InlineData("5", "returned_to_supplier", null, "reason")]
    [InlineData("-5", "stock_count", null, "reason")]         // only a count records it
    [InlineData("-5", "damaged", null, "reason")]             // damage is a write-off, not an adjustment
    [InlineData("0", "damaged", null, "quantityChange,reason")]
    [InlineData("5", "found", "Call 98111 00001", "note")]
    [InlineData("5", "found", "Ask shop@example.com", "note")]
    [InlineData("2.5", "wilted", "98111-00001", "quantityChange,reason,note")]
    public async Task InvalidFields_AreAllNamed_AndNothingIsRead(string? change, string? reason, string? note, string fields)
    {
        var error = await RefusedAsync(AsOwner, new StockAdjustmentInput(Number(change), reason, note));

        Assert.Equal(("inventory_invalid", 400, fields), (error.Code, error.Status, string.Join(',', error.Errors!.Keys)));
        if (change is "2.5") Assert.Equal(["Enter a whole number of pieces or packs."], error.Errors["quantityChange"]);
        if (change is "0") Assert.Equal(["Enter a number from -1000000 to 1000000, but not 0."], error.Errors["quantityChange"]);
        if ((change, reason) is ("5", "lost")) Assert.Equal(["This reason does not fit. Choose one of: entry_error, found, other."], error.Errors["reason"]);
        if ((change, reason) is ("-5", "found")) Assert.Equal(["This reason does not fit. Choose one of: entry_error, lost, other, returned_to_supplier."], error.Errors["reason"]);
        Assert.Equal((0, 0), (database.Transactions, database.Audits.Count));
    }

    /// <summary>Reasons are read like units: case and surrounding spaces do not matter, and the stored code is the canonical one.</summary>
    [Fact]
    public async Task AReason_IsStoredInItsCanonicalSpelling()
    {
        await OpenAsync(10);
        Assert.Equal("returned_to_supplier", (await AdjustAsync(AsOwner, new StockAdjustmentInput(-1, " Returned_To_Supplier "))).Movements[0].Reason);
    }

    /// <summary>§6.3: other and entry_error need a note from everybody; found and lost need one only from an administrator in a partner's shop.</summary>
    [Fact]
    public async Task ANote_IsRequiredForSomeReasons_AndForAnAdministratorInAPartnersShop()
    {
        await OpenAsync(100);

        foreach (var reason in new[] { "other", "entry_error" })
        {
            var error = await RefusedAsync(AsOwner, new StockAdjustmentInput(1, reason, " "), reason);
            Assert.Equal("inventory_invalid", error.Code);
            Assert.Equal(["note"], error.Errors!.Keys);
            Assert.Equal([$"Explain this change in a note. The reason {reason} needs one."], error.Errors["note"]);
        }
        Assert.Equal(["Explain this change in a note. The shop owner can read it."], (await RefusedAsync(AsAdmin, Found with { Note = null })).Errors!["note"]);
        Assert.Single(database.Saved);
        Assert.Single(database.Audits); // invalid input, not a refused change

        Assert.Equal(105, (await AdjustAsync(AsOwner, Found with { Note = null }, "owner")).OnHand);
        Assert.Equal(("admin", 110), await AdjustAsync(AsAdmin, Found, "admin") is var answer ? (answer.Movements[0].Actor, answer.OnHand) : default);
        database.Shop = new LockedShop(shop, null, ShopOperatedBy.Dharma, true);
        Assert.Null((await AdjustAsync(AsAdmin, Lost with { Note = null }, "dharma")).Movements[0].Note);
        Assert.Equal("Dharma shop", (await AdjustAsync(AsAdmin, new StockAdjustmentInput(1, "other", "Dharma shop"), "dharma-other")).Movements[0].Note);
    }

    /// <summary>§3.2, R4 and D7: units reserved for orders are never removed. The shortage workflow that could take them comes with M4.</summary>
    [Fact]
    public async Task ADecrease_NeverGoesBelowTheReservedUnits_NorBelowZero()
    {
        await OpenAsync(10);

        var empty = await RefusedAsync(AsOwner, new StockAdjustmentInput(-11, "lost"), "a");
        Assert.Equal(("quantity_exceeds_stock", 409, "Only 10 units are on hand."), (empty.Code, empty.Status, empty.Message));

        database.Reserve(4);
        var reserved = await RefusedAsync(AsOwner, new StockAdjustmentInput(-7, "lost"), "b");
        Assert.Equal(("quantity_exceeds_stock", "At most 6 units can be removed: 10 are on hand, and 4 of them are reserved for orders."), (reserved.Code, reserved.Message));
        Assert.Single(database.Saved);
        Assert.Equal(["Succeeded:", "Denied:quantity_exceeds_stock", "Denied:quantity_exceeds_stock"], database.Audits.Select(audit => $"{audit.Outcome}:{audit.Reason}"));

        var answer = await AdjustAsync(AsOwner, new StockAdjustmentInput(-6, "lost"), "c");
        Assert.Equal((4, 4, 0), (answer.OnHand, answer.Reserved, answer.Available));
        Assert.Equal((-6, 4), (answer.Movements[0].OnHandDelta, answer.Movements[0].ReservedAfter));
    }

    /// <summary>§10.3: the same answer as for a receipt that would exceed the maximum, for the field of this request.</summary>
    [Fact]
    public async Task AnIncreaseAboveTheMaximum_IsRefusedAndAudited()
    {
        await OpenAsync(999_990);

        var error = await RefusedAsync(AsOwner, Found with { QuantityChange = 11 });

        Assert.Equal(("inventory_invalid", 400), (error.Code, error.Status));
        Assert.Equal(["quantityChange"], error.Errors!.Keys);
        Assert.Equal(["At most 1000000 units can be on hand, and 999990 already are."], error.Errors["quantityChange"]);
        Assert.Single(database.Saved);
        Assert.Equal("inventory.stock.adjust Denied:inventory_invalid", Audits()[^1]);
        Assert.Equal(1_000_000, (await AdjustAsync(AsOwner, Found with { QuantityChange = 10 })).OnHand);
    }

    [Fact]
    public async Task AnInactiveShop_CanStillBeCorrected()
    {
        await OpenAsync(10);
        database.Shop = new LockedShop(shop, Owner, ShopOperatedBy.Partner, IsActive: false);
        Assert.Equal(7, (await AdjustAsync(AsOwner, Lost)).OnHand);
    }

    [Fact]
    public async Task ARepetition_GetsAnEqualAnswer_AndEveryChangedFieldIsAConflict()
    {
        await OpenAsync(100);
        var first = JsonSerializer.Serialize(await AdjustAsync(AsOwner, Lost));
        Assert.Equal(94, (await AdjustAsync(AsOwner, Lost, "another")).OnHand); // another key is another correction

        Assert.Equal(first, JsonSerializer.Serialize(await AdjustAsync(AsOwner, Lost)));
        Assert.Equal(first, JsonSerializer.Serialize(await AdjustAsync(AsOwner, new StockAdjustmentInput(-3.0m, " LOST ", " Missing after the fair "))));
        foreach (var changed in new[]
        {
            Lost with { QuantityChange = -4 }, Lost with { QuantityChange = 3, Reason = "found" }, Lost with { Reason = "returned_to_supplier" },
            Lost with { Note = "Other note" }, Lost with { Note = null }
        })
            Assert.Equal(("idempotency_conflict", 409), await RefusedAsync(AsOwner, changed) is var error ? (error.Code, error.Status) : default);

        Assert.Equal(3, database.Saved.Count);
    }

    /// <summary>T12: the operation is part of the key, so the key of a receipt is free for an adjustment.</summary>
    [Fact]
    public async Task TheKeyOfAnotherOperation_IsFree()
    {
        await OpenAsync(10);
        await Service().ReceiveStockAsync(AsOwner, product, new StockReceiptInput(5), "key");
        Assert.Equal(12, (await AdjustAsync(AsOwner, Lost, "key")).OnHand);
    }

    [Fact]
    public async Task OnlyTheOwnerOfTheShopAndAdministrators_MayAdjustStock()
    {
        await OpenAsync(10);
        var stranger = ProductAccess.ShopOwner(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "corr"), shop);

        Assert.Equal(("shop_not_found", 404), await RefusedAsync(stranger, Lost) is var refusal ? (refusal.Code, refusal.Status) : default);

        Assert.Equal("inventory.stock.adjust Denied:shop_not_owned", Audits()[^1]);
        Assert.Single(database.Saved);
    }

    [Fact]
    public async Task AnUnknownProduct_AndAMissingKey_AreRefusedWithoutATransaction()
    {
        Assert.Equal("product_not_found", (await Assert.ThrowsAsync<CatalogAdminException>(() => Service().AdjustStockAsync(AsAdmin, Guid.NewGuid(), Found, "key"))).Code);
        Assert.Equal("idempotency_key_invalid", (await Assert.ThrowsAsync<CatalogAdminException>(() => Service().AdjustStockAsync(AsOwner, product, Found, " "))).Code);
        Assert.Equal(0, database.Transactions);
    }

    private static decimal? Number(string? text) => text is null ? null : decimal.Parse(text, CultureInfo.InvariantCulture);

    private string[] Audits() => database.Audits.Select(audit => $"{audit.Action} {audit.Outcome}:{audit.Reason}").ToArray();

    private Task<OpeningStockDto> OpenAsync(int quantity) => Service().OpenStockAsync(AsOwner, product, new OpeningStockInput("pack", quantity), "opening");

    private Task<StockChangeDto> AdjustAsync(ProductAccess access, StockAdjustmentInput input, string key = "key") => Service().AdjustStockAsync(access, product, input, key);

    private Task<CatalogAdminException> RefusedAsync(ProductAccess access, StockAdjustmentInput input, string key = "key") =>
        Assert.ThrowsAsync<CatalogAdminException>(() => AdjustAsync(access, input, key));

    private InventoryAdministrationService Service() => new(database.CreateRunner(), products);
}
