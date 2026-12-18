using System.Globalization;
using System.Text.Json;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Dharma.Tests.Catalog;

namespace Dharma.Unit.Tests;

/// <summary>
/// Inventory step 2, part 3B.3: what a write-off accepts, refuses, records and answers. A write-off is a Damage or Wastage movement, never
/// an adjustment. The runner is the real one; locks, races and lost commits are tested on MySQL in StockWriteOffMySqlTests.
/// </summary>
public sealed class StockWriteOffTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly StockWriteOffInput Broken = new("damage", 2, "broken", "Dropped while unpacking");
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private readonly FakeInventoryDatabase database = new();
    private readonly InMemoryCatalogAdminStore products = new();
    private readonly Guid shop = Guid.NewGuid();
    private readonly Guid product;

    public StockWriteOffTests()
    {
        product = products.AddProduct(shop, "Ganesh Pooja Mart", products.AddCategory("Flowers"), "Marigold garland", "MARI-1").Id;
        database.ProductShop = shop;
        database.Shop = new LockedShop(shop, Owner, ShopOperatedBy.Partner, true);
    }

    private ProductAccess AsOwner => ProductAccess.ShopOwner(new AuditActor(Owner, Guid.NewGuid(), "corr-owner"), shop);
    private static ProductAccess AsAdmin => ProductAccess.Administrator(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "corr-admin"));

    [Theory]
    [InlineData("damage", "damaged", InventoryMovementType.Damage)]
    [InlineData("damage", "broken", InventoryMovementType.Damage)]
    [InlineData("damage", "contaminated", InventoryMovementType.Damage)]
    [InlineData("wastage", "wilted", InventoryMovementType.Wastage)]
    [InlineData("wastage", "spoiled", InventoryMovementType.Wastage)]
    [InlineData("wastage", "unsold_discarded", InventoryMovementType.Wastage)]
    public async Task AWriteOff_RemovesUnits_WithItsOwnMovementTypeAndReason(string type, string reason, InventoryMovementType movementType)
    {
        await OpenAsync(12);

        var answer = await WriteOffAsync(AsOwner, new StockWriteOffInput(type, 2, reason));

        var (balance, recording) = database.Saved[^1];
        Assert.Equal((10, 0, 2, null), (balance!.Balance.OnHand, balance.Balance.Reserved, balance.LastMovementNumber, balance.Configuration));
        var movement = recording.Movement!;
        Assert.Equal((movementType, reason, 12, -2, 10, null), (movement.Type, movement.ReasonCode, movement.OnHandBefore, movement.OnHandDelta, movement.OnHandAfter, movement.Note));
        Assert.NotEqual(InventoryMovementType.Adjustment, movement.Type);
        Assert.Equal(InventoryRequestFingerprint.WriteOff(shop, product, movementType, 2, reason, null), movement.RequestFingerprint);
        Assert.Equal(("inventory.stock.write_off", AdminAuditOutcome.Succeeded, reason), database.Audits[^1] is var audit ? (audit.Action, audit.Outcome, audit.Reason) : default);
        Assert.Equal((10, type, reason), (answer.OnHand, answer.Movements[0].Type, answer.Movements[0].Reason));
    }

    [Fact]
    public async Task TheAnswer_HoldsOnlyRecordedFacts()
    {
        await OpenAsync(12);

        var json = JsonSerializer.SerializeToElement(await WriteOffAsync(AsOwner, Broken), WebJson);

        Assert.Equal(["productId", "shopId", "onHand", "reserved", "available", "updatedAtUtc", "version", "movements"], json.EnumerateObject().Select(property => property.Name));
        var movement = Assert.Single(json.GetProperty("movements").EnumerateArray().ToArray());
        Assert.Equal($$"""{"id":"{{database.Saved[^1].Recording.Movement!.Id}}","number":2,"type":"damage","reason":"broken","onHandBefore":12,"onHandDelta":-2,"onHandAfter":10,"reservedDelta":0,"reservedAfter":0,"referenceNumber":null,"note":"Dropped while unpacking","actor":"partner"}""",
            movement.GetRawText());
    }

    [Fact]
    public async Task AProductWithoutOpeningStock_IsRefused()
    {
        Assert.Equal(("inventory_not_configured", 409), await RefusedAsync(AsOwner, Broken) is var error ? (error.Code, error.Status) : default);
        Assert.Empty(database.Saved);
        Assert.Equal("inventory.stock.write_off Denied:inventory_not_configured", Assert.Single(Audits()));
    }

    [Theory]
    [InlineData(null, "2", "broken", null, "type")]
    [InlineData("adjustment", "2", "lost", null, "type,reason")]  // a write-off is never an adjustment
    [InlineData("expired", "2", "spoiled", null, "type")]          // expiry belongs to batches (step 7)
    [InlineData("damage", null, "broken", null, "quantity")]
    [InlineData("damage", "0", "broken", null, "quantity")]
    [InlineData("damage", "-2", "broken", null, "quantity")]
    [InlineData("damage", "1.5", "broken", null, "quantity")]
    [InlineData("damage", "1000001", "broken", null, "quantity")]
    [InlineData("damage", "2", null, null, "reason")]
    [InlineData("damage", "2", "wilted", null, "reason")]          // a wastage reason for damage
    [InlineData("wastage", "2", "broken", null, "reason")]         // and the other way round
    [InlineData("damage", "2", "lost", null, "reason")]            // loss is an adjustment
    [InlineData("damage", "2", "broken", "Call 98111 00001", "note")]
    [InlineData("damage", "2", "broken", "Ask shop@example.com", "note")]
    [InlineData("kg", "1.5", "found", "98111-00001", "type,quantity,reason,note")]
    public async Task InvalidFields_AreAllNamed_AndNothingIsRead(string? type, string? quantity, string? reason, string? note, string fields)
    {
        var entered = quantity is null ? (decimal?)null : decimal.Parse(quantity, CultureInfo.InvariantCulture);

        var error = await RefusedAsync(AsOwner, new StockWriteOffInput(type, entered, reason, note));

        Assert.Equal(("inventory_invalid", 400, fields), (error.Code, error.Status, string.Join(',', error.Errors!.Keys)));
        if (type is null) Assert.Equal(["Choose damage or wastage."], error.Errors["type"]);
        if (quantity is "1.5") Assert.Equal(["Enter a whole number of pieces or packs."], error.Errors["quantity"]);
        if (reason is "wilted") Assert.Equal(["This reason does not fit. Choose one of: broken, contaminated, damaged."], error.Errors["reason"]);
        Assert.Equal((0, 0), (database.Transactions, database.Audits.Count));
    }

    [Fact]
    public async Task TypeAndReason_AreReadIgnoringCase_AndStoredCanonically()
    {
        await OpenAsync(12);
        var movement = (await WriteOffAsync(AsOwner, new StockWriteOffInput(" Wastage ", 1, "UNSOLD_DISCARDED"))).Movements[0];
        Assert.Equal(("wastage", "unsold_discarded"), (movement.Type, movement.Reason));
    }

    /// <summary>§6.3: a write-off needs a note only from an administrator in a partner's shop.</summary>
    [Fact]
    public async Task ANote_IsRequiredOnlyForAnAdministratorInAPartnersShop()
    {
        await OpenAsync(12);

        Assert.Equal(["Explain this change in a note. The shop owner can read it."], (await RefusedAsync(AsAdmin, Broken with { Note = "  " })).Errors!["note"]);
        Assert.Single(database.Audits);

        Assert.Equal(10, (await WriteOffAsync(AsOwner, Broken with { Note = null }, "owner")).OnHand);
        Assert.Equal("admin", (await WriteOffAsync(AsAdmin, Broken, "admin")).Movements[0].Actor);
        database.Shop = new LockedShop(shop, null, ShopOperatedBy.Dharma, true);
        Assert.Equal(6, (await WriteOffAsync(AsAdmin, Broken with { Note = null }, "dharma")).OnHand);
    }

    /// <summary>D7: damage never silently takes stock below the reserved units. Until M4 such a write-off is refused.</summary>
    [Fact]
    public async Task AWriteOff_NeverRemovesReservedUnits_NorMoreThanOnHand()
    {
        await OpenAsync(10);

        Assert.Equal(("quantity_exceeds_stock", "Only 10 units are on hand."), await RefusedAsync(AsOwner, Broken with { Quantity = 11 }, "a") is var tooMany ? (tooMany.Code, tooMany.Message) : default);
        database.Reserve(7);
        Assert.Equal(("quantity_exceeds_stock", "At most 3 units can be removed: 10 are on hand, and 7 of them are reserved for orders."),
            await RefusedAsync(AsOwner, Broken with { Quantity = 4 }, "b") is var reserved ? (reserved.Code, reserved.Message) : default);
        Assert.Single(database.Saved);
        Assert.Equal(["Succeeded:", "Denied:quantity_exceeds_stock", "Denied:quantity_exceeds_stock"], database.Audits.Select(audit => $"{audit.Outcome}:{audit.Reason}"));

        var answer = await WriteOffAsync(AsOwner, Broken with { Quantity = 3 }, "c");
        Assert.Equal((7, 7, 0, 7), (answer.OnHand, answer.Reserved, answer.Available, answer.Movements[0].ReservedAfter));
    }

    [Fact]
    public async Task TheWholeStock_CanBeWrittenOff()
    {
        await OpenAsync(12);
        Assert.Equal((0, -12), await WriteOffAsync(AsOwner, new StockWriteOffInput("wastage", 12, "wilted")) is var answer ? (answer.OnHand, answer.Movements[0].OnHandDelta) : default);
    }

    [Fact]
    public async Task ARepetition_GetsAnEqualAnswer_AndEveryChangedFieldIsAConflict()
    {
        await OpenAsync(12);
        var first = JsonSerializer.Serialize(await WriteOffAsync(AsOwner, Broken));
        Assert.Equal(8, (await WriteOffAsync(AsOwner, Broken, "another")).OnHand);

        Assert.Equal(first, JsonSerializer.Serialize(await WriteOffAsync(AsOwner, Broken)));
        Assert.Equal(first, JsonSerializer.Serialize(await WriteOffAsync(AsOwner, new StockWriteOffInput(" DAMAGE ", 2.0m, " Broken ", " Dropped while unpacking "))));
        foreach (var changed in new[]
        {
            Broken with { Quantity = 3 }, Broken with { Reason = "damaged" }, Broken with { Type = "wastage", Reason = "spoiled" },
            Broken with { Note = "Other note" }, Broken with { Note = null }
        })
            Assert.Equal(("idempotency_conflict", 409), await RefusedAsync(AsOwner, changed) is var error ? (error.Code, error.Status) : default);

        Assert.Equal(3, database.Saved.Count);
    }

    /// <summary>T12: an adjustment and a write-off are different operations, so one key can serve both.</summary>
    [Fact]
    public async Task TheKeyOfAnAdjustment_IsFreeForAWriteOff()
    {
        await OpenAsync(12);
        await Service().AdjustStockAsync(AsOwner, product, new StockAdjustmentInput(-2, "lost"), "key");
        Assert.Equal((8, "damage"), await WriteOffAsync(AsOwner, Broken, "key") is var answer ? (answer.OnHand, answer.Movements[0].Type) : default);
    }

    [Fact]
    public async Task AnInactiveShop_CanStillWriteOff()
    {
        await OpenAsync(12);
        database.Shop = new LockedShop(shop, Owner, ShopOperatedBy.Partner, IsActive: false);
        Assert.Equal(10, (await WriteOffAsync(AsOwner, Broken)).OnHand);
    }

    [Fact]
    public async Task OnlyTheOwnerOfTheShopAndAdministrators_MayWriteOff()
    {
        await OpenAsync(12);
        var stranger = ProductAccess.ShopOwner(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "corr"), shop);

        Assert.Equal(("shop_not_found", 404), await RefusedAsync(stranger, Broken) is var refusal ? (refusal.Code, refusal.Status) : default);

        Assert.Equal("inventory.stock.write_off Denied:shop_not_owned", Audits()[^1]);
        Assert.Single(database.Saved);
    }

    [Fact]
    public async Task AnUnknownProduct_AndAMissingKey_AreRefusedWithoutATransaction()
    {
        Assert.Equal("product_not_found", (await Assert.ThrowsAsync<CatalogAdminException>(() => Service().WriteOffStockAsync(AsAdmin, Guid.NewGuid(), Broken, "key"))).Code);
        Assert.Equal("idempotency_key_invalid", (await Assert.ThrowsAsync<CatalogAdminException>(() => Service().WriteOffStockAsync(AsOwner, product, Broken, null))).Code);
        Assert.Equal(0, database.Transactions);
    }

    private string[] Audits() => database.Audits.Select(audit => $"{audit.Action} {audit.Outcome}:{audit.Reason}").ToArray();

    private Task<OpeningStockDto> OpenAsync(int quantity) => Service().OpenStockAsync(AsOwner, product, new OpeningStockInput("pack", quantity), "opening");

    private Task<StockChangeDto> WriteOffAsync(ProductAccess access, StockWriteOffInput input, string key = "key") => Service().WriteOffStockAsync(access, product, input, key);

    private Task<CatalogAdminException> RefusedAsync(ProductAccess access, StockWriteOffInput input, string key = "key") =>
        Assert.ThrowsAsync<CatalogAdminException>(() => WriteOffAsync(access, input, key));

    private InventoryAdministrationService Service() => new(database.CreateRunner(), products);
}
