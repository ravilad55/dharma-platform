using System.Globalization;
using System.Text.Json;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Dharma.Tests.Catalog;

namespace Dharma.Unit.Tests;

/// <summary>
/// Inventory step 2, part 3B.2: what a stock receipt accepts, refuses, records and answers. The runner is the real one; locks, races and
/// lost commits are tested on MySQL in StockReceiptMySqlTests.
/// </summary>
public sealed class StockReceiptTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly StockReceiptInput Valid = new(50, "INV-20261216-001", "Diwali restock");
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private readonly FakeInventoryDatabase database = new();
    private readonly InMemoryCatalogAdminStore products = new();
    private readonly Guid shop = Guid.NewGuid();
    private readonly Guid product;

    public StockReceiptTests()
    {
        product = products.AddProduct(shop, "Ganesh Pooja Mart", products.AddCategory("Kits"), "Diya set", "DIYA-1").Id;
        database.ProductShop = shop;
        database.Shop = new LockedShop(shop, Owner, ShopOperatedBy.Partner, true);
    }

    private ProductAccess AsOwner => ProductAccess.ShopOwner(new AuditActor(Owner, Guid.NewGuid(), "corr-owner"), shop);
    private static ProductAccess AsAdmin => ProductAccess.Administrator(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "corr-admin"));

    [Fact]
    public async Task AReceipt_AddsToTheBalance_WithOneMovementAndOneAudit()
    {
        await OpenAsync(12);

        var answer = await ReceiveAsync(AsOwner, Valid);

        var (balance, recording) = database.Saved[^1];
        Assert.Equal(2, database.Saved.Count);
        // No configuration: unit and threshold belong to the opening stock and stay as they are.
        Assert.Equal((product, 62, 0, 2, null), (balance!.ProductId, balance.Balance.OnHand, balance.Balance.Reserved, balance.LastMovementNumber, balance.Configuration));
        var movement = recording.Movement!;
        Assert.Null(recording.Count);
        Assert.Equal((product, shop, 2, InventoryMovementType.Receipt, null, 12, 50, 62), (movement.ProductId, movement.ShopId, movement.Number, movement.Type, movement.ReasonCode, movement.OnHandBefore, movement.OnHandDelta, movement.OnHandAfter));
        Assert.Equal(("INV-20261216-001", "Diwali restock", InventoryActorType.Partner, Owner, balance.VersionUtc), (movement.ReferenceNumber, movement.Note, movement.ActorType, movement.ActorUserId!.Value, movement.OccurredAtUtc));
        Assert.Equal(InventoryRequestFingerprint.Receipt(shop, product, 50, "INV-20261216-001", "Diwali restock"), movement.RequestFingerprint);
        Assert.True(balance.VersionUtc > database.Saved[0].Balance!.VersionUtc);

        var audit = database.Audits[^1];
        Assert.Equal(("inventory.stock.receive", AdminAuditOutcome.Succeeded, null), (audit.Action, audit.Outcome, audit.Reason));
        Assert.Equal(("12", "1", "62", "2"), (audit.Before!["onHand"], audit.Before["movementNumber"], audit.After!["onHand"], audit.After["movementNumber"]));
        Assert.Equal((product, shop, 62, 0, 62), (answer.ProductId, answer.ShopId, answer.OnHand, answer.Reserved, answer.Available));
    }

    /// <summary>The whole answer, as a client sees it (§10.3). Nothing that can change later is in it: no threshold, unit, name, SKU or status.</summary>
    [Fact]
    public async Task TheAnswer_HoldsOnlyRecordedFacts()
    {
        await OpenAsync(12);

        var json = JsonSerializer.SerializeToElement(await ReceiveAsync(AsOwner, Valid), WebJson);

        Assert.Equal(["productId", "shopId", "onHand", "reserved", "available", "updatedAtUtc", "version", "movements"], json.EnumerateObject().Select(property => property.Name));
        Assert.Equal(EntityVersion.Of(database.Saved[^1].Balance!.VersionUtc), json.GetProperty("version").GetString());
        var movement = Assert.Single(json.GetProperty("movements").EnumerateArray().ToArray());
        Assert.Equal($$"""{"id":"{{database.Saved[^1].Recording.Movement!.Id}}","number":2,"type":"receipt","reason":null,"onHandBefore":12,"onHandDelta":50,"onHandAfter":62,"reservedDelta":0,"reservedAfter":0,"referenceNumber":"INV-20261216-001","note":"Diwali restock","actor":"partner"}""",
            movement.GetRawText());
    }

    /// <summary>§3.2, R2 and R3: unknown stock is not 0, so goods cannot be added to it.</summary>
    [Fact]
    public async Task AProductWithoutOpeningStock_IsRefused_AndStaysNotConfigured()
    {
        var error = await RefusedAsync(AsOwner, Valid);
        // The state is the reason, also when the note is missing.
        Assert.Equal("inventory_not_configured", (await RefusedAsync(AsAdmin, Valid with { Note = null })).Code);

        Assert.Equal(("inventory_not_configured", 409), (error.Code, error.Status));
        Assert.Empty(database.Saved);
        Assert.Equal(["Denied:inventory_not_configured", "Denied:inventory_not_configured"], database.Audits.Select(audit => $"{audit.Outcome}:{audit.Reason}"));

        // The refused key is still free.
        await OpenAsync(0);
        Assert.Equal((50, 0), (await ReceiveAsync(AsOwner, Valid)) is var answer ? (answer.OnHand, answer.Movements[0].OnHandBefore) : default);
    }

    [Theory]
    [InlineData(null, null, null, "quantity")]
    [InlineData("0", null, null, "quantity")]
    [InlineData("-5", null, null, "quantity")]
    [InlineData("2.5", null, null, "quantity")]
    [InlineData("0.0001", null, null, "quantity")]
    [InlineData("1000001", null, null, "quantity")]
    [InlineData("79228162514264337593543950335", null, null, "quantity")]
    [InlineData("5", null, "Call 98111 00001", "note")]
    [InlineData("5", null, "Ask shop@example.com", "note")]
    [InlineData("2.5", "too long", "98111-00001", "quantity,referenceNumber,note")]
    public async Task InvalidFields_AreAllNamed_AndNothingIsRead(string? quantity, string? referenceNumber, string? note, string fields)
    {
        var entered = quantity is null ? (decimal?)null : decimal.Parse(quantity, CultureInfo.InvariantCulture);

        var error = await RefusedAsync(AsOwner, new StockReceiptInput(entered, referenceNumber?.PadRight(101, 'x'), note));

        Assert.Equal(("inventory_invalid", 400, fields), (error.Code, error.Status, string.Join(',', error.Errors!.Keys)));
        if (quantity is "2.5") Assert.Equal(["Enter a whole number of pieces or packs."], error.Errors["quantity"]);
        if (quantity is "0") Assert.Equal(["Enter a number from 1 to 1000000."], error.Errors["quantity"]);
        Assert.Equal(0, database.Transactions);
        Assert.Empty(database.Audits);
    }

    /// <summary>§6.1: bill numbers have long rows of digits, so only the note is checked for contact details.</summary>
    [Fact]
    public async Task TextsAreStoredTrimmed_AndABillNumberMayLookLikeAPhoneNumber()
    {
        await OpenAsync(0);

        var movement = (await ReceiveAsync(AsOwner, new StockReceiptInput(1.0m, " 9811100001 ", $" {new string('a', 500)} "), "a")).Movements[0];
        Assert.Equal((1, "9811100001", 500), (movement.OnHandDelta, movement.ReferenceNumber, movement.Note!.Length));

        movement = (await ReceiveAsync(AsOwner, new StockReceiptInput(1, new string('9', 100)), "b")).Movements[0];
        Assert.Equal((100, null), (movement.ReferenceNumber!.Length, movement.Note));
        movement = (await ReceiveAsync(AsOwner, new StockReceiptInput(1, " ", " "), "c")).Movements[0];
        Assert.Equal((null, null), (movement.ReferenceNumber, movement.Note));
        Assert.Equal(["note"], (await RefusedAsync(AsOwner, new StockReceiptInput(1, null, new string('a', 501)), "d")).Errors!.Keys);
    }

    /// <summary>§10.3: more than 1,000,000 on hand is answered like a number that is too large by itself, but audited, because the stock refuses it.</summary>
    [Fact]
    public async Task TheMaximumOnHand_CanBeReached_ButNotExceeded()
    {
        await OpenAsync(999_990);

        var error = await RefusedAsync(AsOwner, Valid with { Quantity = 11 });
        Assert.Equal(("inventory_invalid", 400, "Some fields are invalid."), (error.Code, error.Status, error.Message));
        Assert.Equal(["quantity"], error.Errors!.Keys);
        Assert.Equal(["At most 1000000 units can be on hand, and 999990 already are."], error.Errors!["quantity"]);
        Assert.Single(database.Saved);
        Assert.Equal(["inventory.stock.initialize Succeeded:", "inventory.stock.receive Denied:inventory_invalid"], database.Audits.Select(audit => $"{audit.Action} {audit.Outcome}:{audit.Reason}"));

        Assert.Equal(1_000_000, (await ReceiveAsync(AsOwner, Valid with { Quantity = 10 })).OnHand);
    }

    /// <summary>§6.3: an administrator explains every change in a partner's shop. Their own shops and the owner need no note.</summary>
    [Fact]
    public async Task AnAdministrator_NeedsANoteInAPartnersShopOnly()
    {
        await OpenAsync(0);

        var error = await RefusedAsync(AsAdmin, Valid with { Note = " " });
        Assert.Equal(("inventory_invalid", 400), (error.Code, error.Status));
        Assert.Equal(["note"], error.Errors!.Keys);
        Assert.Single(database.Saved);

        Assert.Equal((shop, "admin"), await ReceiveAsync(AsAdmin, Valid, "admin") is var answer ? (answer.ShopId, answer.Movements[0].Actor) : default);
        Assert.Equal("partner", (await ReceiveAsync(AsOwner, Valid with { Note = null }, "owner")).Movements[0].Actor);
        database.Shop = new LockedShop(shop, null, ShopOperatedBy.Dharma, true);
        Assert.Null((await ReceiveAsync(AsAdmin, Valid with { Note = null }, "dharma")).Movements[0].Note);
    }

    /// <summary>§3.2, R11.</summary>
    [Fact]
    public async Task AnInactiveShop_CanStillReceiveStock()
    {
        await OpenAsync(1);
        database.Shop = new LockedShop(shop, Owner, ShopOperatedBy.Partner, IsActive: false);
        Assert.Equal(51, (await ReceiveAsync(AsOwner, Valid)).OnHand);
    }

    /// <summary>Also after another receipt: the first result is returned, not the current stock.</summary>
    [Fact]
    public async Task ARepetition_GetsAnEqualAnswer_AndEveryChangedFieldIsAConflict()
    {
        await OpenAsync(12);
        var first = JsonSerializer.Serialize(await ReceiveAsync(AsOwner, Valid));
        // Another key is another delivery, also with the same content.
        Assert.Equal(112, (await ReceiveAsync(AsOwner, Valid, "another")).OnHand);

        Assert.Equal(first, JsonSerializer.Serialize(await ReceiveAsync(AsOwner, Valid)));
        Assert.Equal(first, JsonSerializer.Serialize(await ReceiveAsync(AsOwner, new StockReceiptInput(50.0m, " INV-20261216-001 ", " Diwali restock "))));
        foreach (var changed in new[]
        {
            Valid with { Quantity = 51 }, Valid with { ReferenceNumber = "INV-20261216-002" }, Valid with { ReferenceNumber = null },
            Valid with { Note = "Holi restock" }, Valid with { Note = null }
        })
            Assert.Equal(("idempotency_conflict", 409), await RefusedAsync(AsOwner, changed) is var error ? (error.Code, error.Status) : default);

        Assert.Equal(3, database.Saved.Count);
    }

    /// <summary>T12: the operation is part of the key, so one key can serve the opening and a receipt.</summary>
    [Fact]
    public async Task TheKeyOfTheOpeningStock_IsFreeForAReceipt()
    {
        await OpenAsync(12);
        Assert.Equal(62, (await ReceiveAsync(AsOwner, Valid, "opening")).OnHand);
    }

    [Fact]
    public async Task OnlyTheOwnerOfTheShopAndAdministrators_MayReceiveStock()
    {
        await OpenAsync(12);
        var stranger = ProductAccess.ShopOwner(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "corr"), shop);

        Assert.Equal(("shop_not_found", 404), await RefusedAsync(stranger, Valid) is var refusal ? (refusal.Code, refusal.Status) : default);

        Assert.Equal("inventory.stock.receive Denied:shop_not_owned", database.Audits[^1] is var audit ? $"{audit.Action} {audit.Outcome}:{audit.Reason}" : null);
        Assert.Single(database.Saved);
    }

    [Fact]
    public async Task AnUnknownProduct_AndAMissingKey_AreRefusedWithoutATransaction()
    {
        var unknown = await Assert.ThrowsAsync<CatalogAdminException>(() => Service().ReceiveStockAsync(AsAdmin, Guid.NewGuid(), Valid, "key"));
        Assert.Equal(("product_not_found", 404), (unknown.Code, unknown.Status));

        var noKey = await Assert.ThrowsAsync<CatalogAdminException>(() => Service().ReceiveStockAsync(AsOwner, product, Valid, null));
        Assert.Equal(("idempotency_key_invalid", 400), (noKey.Code, noKey.Status));
        Assert.Equal(0, database.Transactions);
    }

    private Task<OpeningStockDto> OpenAsync(int quantity) => Service().OpenStockAsync(AsOwner, product, new OpeningStockInput("pack", quantity), "opening");

    private Task<StockChangeDto> ReceiveAsync(ProductAccess access, StockReceiptInput input, string key = "key") => Service().ReceiveStockAsync(access, product, input, key);

    private Task<CatalogAdminException> RefusedAsync(ProductAccess access, StockReceiptInput input, string key = "key") =>
        Assert.ThrowsAsync<CatalogAdminException>(() => ReceiveAsync(access, input, key));

    private InventoryAdministrationService Service() => new(database.CreateRunner(), products);
}
