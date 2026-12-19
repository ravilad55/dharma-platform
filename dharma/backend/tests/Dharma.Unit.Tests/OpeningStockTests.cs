using System.Text.Json;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Dharma.Tests.Catalog;

namespace Dharma.Unit.Tests;

/// <summary>
/// Inventory step 2, part 3B.1: what opening stock accepts, refuses, records and answers. The runner is the real one; locks, races and
/// lost commits are tested on MySQL in OpeningStockMySqlTests.
/// </summary>
public sealed class OpeningStockTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly OpeningStockInput Valid = new("pack", 25, 5, "First shelf");
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private readonly FakeInventoryDatabase database = new();
    private readonly InMemoryCatalogAdminStore products = new();
    private readonly Guid shop = Guid.NewGuid();
    private readonly Guid product;

    public OpeningStockTests() => product = products.AddProduct(shop, "Ganesh Pooja Mart", products.AddCategory("Kits"), "Diya set", "DIYA-1").Id;

    private ProductAccess AsOwner => ProductAccess.ShopOwner(new AuditActor(Owner, Guid.NewGuid(), "corr-owner"), shop);
    private static ProductAccess AsAdmin => ProductAccess.Administrator(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "corr-admin"));

    [Fact]
    public async Task AnOwner_ConfiguresTheProduct_WithOneMovementAndOneAudit()
    {
        var answer = await OpenAsync(AsOwner, Valid);

        var (balance, recording) = Assert.Single(database.Saved);
        Assert.Equal((product, 25, 0, 1, new InventoryConfiguration(InventoryUnit.Pack, 5)),
            (balance!.ProductId, balance.Balance.OnHand, balance.Balance.Reserved, balance.LastMovementNumber, balance.Configuration));
        var movement = recording.Movement!;
        Assert.Null(recording.Count);
        Assert.Equal((product, shop, 1, InventoryMovementType.OpeningStock, null, 0, 25, 25, 0, "First shelf"),
            (movement.ProductId, movement.ShopId, movement.Number, movement.Type, movement.ReasonCode, movement.OnHandBefore, movement.OnHandDelta, movement.OnHandAfter, movement.Reserved, movement.Note));
        Assert.Equal((InventoryActorType.Partner, Owner, balance.VersionUtc), (movement.ActorType, movement.ActorUserId!.Value, movement.OccurredAtUtc));
        Assert.Equal(InventoryRequestFingerprint.OpeningStock(shop, product, InventoryUnit.Pack, 25, 5, "First shelf"), movement.RequestFingerprint);

        var audit = Assert.Single(database.Audits);
        Assert.Equal(("inventory.stock.initialize", AdminAuditOutcome.Succeeded, null, null), (audit.Action, audit.Outcome, audit.Reason, audit.Before));
        Assert.Equal(("25", "0", "1", shop.ToString()), (audit.After!["onHand"], audit.After["reserved"], audit.After["movementNumber"], audit.After["shopId"]));
        Assert.Equal((product, shop, 25, 0, 25), (answer.ProductId, answer.ShopId, answer.OnHand, answer.Reserved, answer.Available));
    }

    /// <summary>The whole answer, as a client sees it. Nothing that can change later is in it: no unit, name, SKU or status.</summary>
    [Fact]
    public async Task TheAnswer_HoldsOnlyRecordedFacts()
    {
        var json = JsonSerializer.SerializeToElement(await OpenAsync(AsOwner, Valid), WebJson);

        Assert.Equal(["productId", "shopId", "onHand", "reserved", "available", "lowStockThreshold", "updatedAtUtc", "version", "movements"],
            json.EnumerateObject().Select(property => property.Name));
        Assert.Equal(5, json.GetProperty("lowStockThreshold").GetInt32());
        Assert.Equal(EntityVersion.Of(database.Saved[0].Balance!.VersionUtc), json.GetProperty("version").GetString());
        var movement = Assert.Single(json.GetProperty("movements").EnumerateArray().ToArray());
        Assert.Equal($$"""{"id":"{{database.Saved[0].Recording.Movement!.Id}}","number":1,"type":"opening_stock","reason":null,"onHandBefore":0,"onHandDelta":25,"onHandAfter":25,"reservedDelta":0,"reservedAfter":0,"referenceNumber":null,"note":"First shelf","actor":"partner"}""",
            movement.GetRawText());
    }

    /// <summary>0 is a deliberate start with an empty shelf: configured, with its movement.</summary>
    [Fact]
    public async Task Zero_IsAccepted_WhenItIsEntered()
    {
        var answer = await OpenAsync(AsOwner, new OpeningStockInput(" PIECE ", 0, 0, "   "));

        var (balance, recording) = Assert.Single(database.Saved);
        Assert.Equal((0, 1, new InventoryConfiguration(InventoryUnit.Piece, 0)), (balance!.Balance.OnHand, balance.LastMovementNumber, balance.Configuration));
        Assert.Equal((InventoryMovementType.OpeningStock, 0, null), (recording.Movement!.Type, recording.Movement.OnHandDelta, recording.Movement.Note));
        Assert.Equal((0, 0), (answer.OnHand, answer.LowStockThreshold));
    }

    [Theory]
    [InlineData(null, "10", null, null, "unit")]
    [InlineData("", "10", null, null, "unit")]
    [InlineData("kg", "10", null, null, "unit")]
    [InlineData("1", "10", null, null, "unit")] // the number of an enum member is no unit
    [InlineData("pack", null, null, null, "quantity")]
    [InlineData("pack", "2.5", null, null, "quantity")]
    [InlineData("pack", "0.0001", null, null, "quantity")]
    [InlineData("pack", "-1", null, null, "quantity")]
    [InlineData("pack", "1000001", null, null, "quantity")]
    [InlineData("pack", "79228162514264337593543950335", null, null, "quantity")]
    [InlineData("pack", "10", "-1", null, "lowStockThreshold")]
    [InlineData("pack", "10", "1.5", null, "lowStockThreshold")]
    [InlineData("pack", "10", "2147483648", null, "lowStockThreshold")]
    [InlineData("pack", "10", null, "Call 98111 00001", "note")]
    [InlineData("pack", "10", null, "Ask shop@example.com", "note")]
    [InlineData("litre", "2.5", "-3", "98111-00001", "unit,quantity,lowStockThreshold,note")]
    public async Task InvalidFields_AreAllNamed_AndNothingIsRead(string? unit, string? quantity, string? threshold, string? note, string fields)
    {
        static decimal? Number(string? text) => text is null ? null : decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

        var error = await RefusedAsync(AsOwner, new OpeningStockInput(unit, Number(quantity), Number(threshold), note));

        Assert.Equal(("inventory_invalid", 400, fields), (error.Code, error.Status, string.Join(',', error.Errors!.Keys)));
        if (quantity is "2.5") Assert.Equal(["Enter a whole number of pieces or packs."], error.Errors["quantity"]);
        Assert.Equal(0, database.Transactions);
    }

    [Fact]
    public async Task TheLimits_AreAccepted_AndOneCharacterMoreIsNot()
    {
        Assert.Equal(["note"], (await RefusedAsync(AsOwner, Valid with { Note = new string('a', 501) })).Errors!.Keys);

        var answer = await OpenAsync(AsOwner, new OpeningStockInput("pack", 1_000_000.00m, int.MaxValue, $"  {new string('a', 500)}  "));

        Assert.Equal((1_000_000, int.MaxValue, 500), (answer.OnHand, answer.LowStockThreshold, answer.Movements[0].Note!.Length));
    }

    /// <summary>§6.3: an administrator explains every change in a partner's shop. Their own shops and the owner need no note.</summary>
    [Fact]
    public async Task AnAdministrator_NeedsANoteInAPartnersShopOnly()
    {
        var error = await RefusedAsync(AsAdmin, Valid with { Note = " " });
        Assert.Equal(("inventory_invalid", 400), (error.Code, error.Status));
        Assert.Equal(["note"], error.Errors!.Keys);
        Assert.Empty(database.Audits); // invalid input, not a refused change

        var answer = await OpenAsync(AsAdmin, Valid);
        Assert.Equal((shop, "admin"), (answer.ShopId, answer.Movements[0].Actor));

        database.Reset(new LockedShop(shop, null, ShopOperatedBy.Dharma, true));
        Assert.Null((await OpenAsync(AsAdmin, Valid with { Note = null })).Movements[0].Note);
        database.Reset(new LockedShop(shop, Owner, ShopOperatedBy.Partner, true));
        Assert.Null((await OpenAsync(AsOwner, Valid with { Note = null })).Movements[0].Note);
    }

    /// <summary>§3.2, R11.</summary>
    [Fact]
    public async Task AnInactiveShop_CanStillBeStocked()
    {
        database.Reset(new LockedShop(shop, Owner, ShopOperatedBy.Partner, IsActive: false));
        Assert.Equal(25, (await OpenAsync(AsOwner, Valid)).OnHand);
    }

    [Fact]
    public async Task AConfiguredProduct_IsRefused_AndItsBalanceStays()
    {
        await OpenAsync(AsOwner, Valid);

        var error = await RefusedAsync(AsOwner, Valid, "another");
        // The state is the reason, also when the note is missing.
        Assert.Equal("inventory_already_configured", (await RefusedAsync(AsAdmin, Valid with { Note = null }, "admin")).Code);

        Assert.Equal(("inventory_already_configured", 409), (error.Code, error.Status));
        Assert.Single(database.Saved);
        Assert.Equal(["Succeeded:", "Denied:inventory_already_configured", "Denied:inventory_already_configured"], database.Audits.Select(audit => $"{audit.Outcome}:{audit.Reason}"));
    }

    /// <summary>Text that is stored the same way is the same request. Every field the person entered makes a difference.</summary>
    [Fact]
    public async Task ARepetition_GetsAnEqualAnswer_AndEveryChangedFieldIsAConflict()
    {
        var first = JsonSerializer.Serialize(await OpenAsync(AsOwner, Valid));

        Assert.Equal(first, JsonSerializer.Serialize(await OpenAsync(AsOwner, Valid)));
        Assert.Equal(first, JsonSerializer.Serialize(await OpenAsync(AsOwner, new OpeningStockInput("Pack", 25.0m, 5.0m, " First shelf "))));
        foreach (var changed in new[]
        {
            Valid with { Unit = "piece" }, Valid with { Quantity = 26 }, Valid with { LowStockThreshold = 6 }, Valid with { LowStockThreshold = null },
            Valid with { Note = "Second shelf" }, Valid with { Note = null }
        })
            Assert.Equal("idempotency_conflict", (await RefusedAsync(AsOwner, changed)).Code);

        Assert.Single(database.Saved);
    }

    [Fact]
    public async Task OnlyTheOwnerOfTheShopAndAdministrators_MayOpenStock()
    {
        var stranger = ProductAccess.ShopOwner(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "corr"), shop);

        Assert.Equal(("shop_not_found", 404), (await RefusedAsync(stranger, Valid)) is var refusal ? (refusal.Code, refusal.Status) : default);

        Assert.Equal("Denied:shop_not_owned", Assert.Single(database.Audits) is var audit ? $"{audit.Outcome}:{audit.Reason}" : null);
        Assert.Empty(database.Saved);
    }

    [Fact]
    public async Task AnUnknownProduct_AndAMissingKey_AreRefusedWithoutATransaction()
    {
        var unknown = await Assert.ThrowsAsync<CatalogAdminException>(() => Service().OpenStockAsync(AsAdmin, Guid.NewGuid(), Valid, "key"));
        Assert.Equal(("product_not_found", 404), (unknown.Code, unknown.Status));

        var noKey = await Assert.ThrowsAsync<CatalogAdminException>(() => Service().OpenStockAsync(AsOwner, product, Valid, null));
        Assert.Equal(("idempotency_key_invalid", 400), (noKey.Code, noKey.Status));
        Assert.Equal(0, database.Transactions);
    }

    /// <summary>The operation cannot reach the tables past the runner: it is given nothing else that could write.</summary>
    [Fact]
    public void TheService_WritesOnlyThroughTheRunner() =>
        Assert.Equal([typeof(InventoryTransactionRunner), typeof(IProductAdminStore)],
            Assert.Single(typeof(InventoryAdministrationService).GetConstructors()).GetParameters().Select(parameter => parameter.ParameterType));

    [Fact]
    public void EveryMovementTypeAndActor_HasItsOwnCode()
    {
        Assert.Equal(["opening_stock", "receipt", "adjustment", "damage", "wastage", "reserved", "released", "dispatched"], Enum.GetValues<InventoryMovementType>().Select(InventoryMovementTypeCodes.Of));
        Assert.Equal(["admin", "partner", "customer", "system"], Enum.GetValues<InventoryActorType>().Select(InventoryActorTypeCodes.Of));
    }

    private Task<OpeningStockDto> OpenAsync(ProductAccess access, OpeningStockInput input, string key = "key") => Service().OpenStockAsync(access, product, input, key);

    private Task<CatalogAdminException> RefusedAsync(ProductAccess access, OpeningStockInput input, string key = "key") =>
        Assert.ThrowsAsync<CatalogAdminException>(() => OpenAsync(access, input, key));

    private InventoryAdministrationService Service()
    {
        database.Shop ??= new LockedShop(shop, Owner, ShopOperatedBy.Partner, true);
        database.ProductShop = shop;
        return new InventoryAdministrationService(database.CreateRunner(), products);
    }
}
