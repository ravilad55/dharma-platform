using System.Globalization;
using System.Text.Json;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Dharma.Tests.Catalog;

namespace Dharma.Unit.Tests;

/// <summary>
/// Inventory step 2, part 3B.4: what a physical stock count accepts, refuses, records and answers. The runner is the real one; locks, races
/// and lost commits are tested on MySQL in StockCountMySqlTests.
/// </summary>
public sealed class StockCountTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private readonly FakeInventoryDatabase database = new();
    private readonly InMemoryCatalogAdminStore products = new();
    private readonly Guid shop = Guid.NewGuid();
    private readonly Guid product;

    public StockCountTests()
    {
        product = products.AddProduct(shop, "Ganesh Pooja Mart", products.AddCategory("Kits"), "Diya set", "DIYA-1").Id;
        database.ProductShop = shop;
        database.Shop = new LockedShop(shop, Owner, ShopOperatedBy.Partner, true);
    }

    private ProductAccess AsOwner => ProductAccess.ShopOwner(new AuditActor(Owner, Guid.NewGuid(), "corr-owner"), shop);
    private static ProductAccess AsAdmin => ProductAccess.Administrator(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "corr-admin"));

    /// <summary>The system has 100; a positive and a negative difference each become one adjustment with the reason stock_count.</summary>
    [Theory]
    [InlineData(105, 5)]
    [InlineData(97, -3)]
    [InlineData(0, -100)]
    public async Task ADifference_IsReconciledByOneStockCountAdjustment_LinkedToTheCountRecord(int counted, int difference)
    {
        await OpenAsync(100);
        var version = Version();

        var answer = await CountAsync(AsOwner, new StockCountInput(counted, "Evening count"), version);

        var (balance, recording) = database.Saved[^1];
        Assert.Equal((product, counted, 0, 2, null), (balance!.ProductId, balance.Balance.OnHand, balance.Balance.Reserved, balance.LastMovementNumber, balance.Configuration));
        var movement = recording.Movement!;
        Assert.Equal((InventoryMovementType.Adjustment, InventoryReasons.StockCount, 100, difference, counted), (movement.Type, movement.ReasonCode, movement.OnHandBefore, movement.OnHandDelta, movement.OnHandAfter));
        Assert.Equal(("Evening count", InventoryActorType.Partner, Owner, shop), (movement.Note, movement.ActorType, movement.ActorUserId!.Value, movement.ShopId));
        var count = recording.Count!;
        Assert.Equal((movement.Id, product, shop, 100, counted, 0), (count.MovementId, count.ProductId, count.ShopId, count.ExpectedQuantity, count.CountedQuantity, count.Reserved));
        Assert.Equal((balance.VersionUtc, movement.OccurredAtUtc, movement.RequestKey, movement.RequestFingerprint), (count.ResultVersionUtc, count.OccurredAtUtc, count.RequestKey, count.RequestFingerprint));
        Assert.Equal(InventoryRequestFingerprint.StockCount(shop, product, counted, "Evening count"), count.RequestFingerprint);
        Assert.Equal(InventoryRequestKey.Of(Owner, InventoryOperation.StockCount, "key"), count.RequestKey);
        Assert.Equal((InventoryActorType.Partner, Owner, "Evening count"), (count.ActorType, count.ActorUserId, count.Note));
        Assert.True(balance.VersionUtc > database.Saved[0].Balance!.VersionUtc);

        var audit = database.Audits[^1];
        Assert.Equal(("inventory.stock.count", AdminAuditOutcome.Succeeded, InventoryReasons.StockCount), (audit.Action, audit.Outcome, audit.Reason));
        Assert.Equal(("100", counted.ToString(CultureInfo.InvariantCulture), "2"), (audit.Before!["onHand"], audit.After!["onHand"], audit.After["movementNumber"]));

        Assert.Equal((counted, 0, counted, EntityVersion.Of(balance.VersionUtc)), (answer.OnHand, answer.Reserved, answer.Available, answer.Version));
        Assert.Equal(("adjustment", "stock_count", difference), (answer.Movements[0].Type, answer.Movements[0].Reason, answer.Movements[0].OnHandDelta));
        Assert.Equal(new StockCountRecordDto(count.Id, 100, counted, difference, "Evening count"), answer.Count);
    }

    /// <summary>
    /// T1 and §6.5: a count without a difference is recorded, with no movement and no new balance. The version stays the one counted
    /// against, because nothing that it covers changed (§5.1).
    /// </summary>
    [Fact]
    public async Task ACountWithoutADifference_IsRecorded_WithoutAMovement_AndChangesNeitherStockNorVersion()
    {
        await OpenAsync(100);
        var (opening, version) = (database.Saved[0].Balance!, Version());

        var answer = await CountAsync(AsOwner, new StockCountInput(100), version);

        var (balance, recording) = database.Saved[^1];
        Assert.Null(balance);
        Assert.Null(recording.Movement);
        var count = recording.Count!;
        Assert.Equal((null, 100, 100, 0, opening.VersionUtc, null), (count.MovementId, count.ExpectedQuantity, count.CountedQuantity, count.Reserved, count.ResultVersionUtc, count.Note));
        Assert.Equal((100, 1, opening.VersionUtc), (database.Saved.Last(saved => saved.Balance is not null).Balance!.Balance.OnHand, Locked()!.LastMovementNumber, Locked()!.VersionUtc));

        var audit = database.Audits[^1];
        Assert.Equal(("inventory.stock.count", AdminAuditOutcome.Succeeded, null), (audit.Action, audit.Outcome, audit.Reason));
        Assert.Equal(("100", "100", "1"), (audit.Before!["onHand"], audit.After!["onHand"], audit.After["movementNumber"]));

        Assert.Equal((100, version), (answer.OnHand, answer.Version));
        Assert.Empty(answer.Movements);
        Assert.Equal(new StockCountRecordDto(count.Id, 100, 100, 0, null), answer.Count);
        // The version did not change, so the next count can use it too.
        Assert.Equal(98, (await CountAsync(AsOwner, new StockCountInput(98, "Two broken"), version, "next")).OnHand);
    }

    /// <summary>The whole answer, as a client sees it (§10.3), with and without a difference.</summary>
    [Fact]
    public async Task TheAnswer_HoldsOnlyRecordedFacts()
    {
        await OpenAsync(100);

        var same = JsonSerializer.SerializeToElement(await CountAsync(AsOwner, new StockCountInput(100), Version(), "same"), WebJson);
        var less = JsonSerializer.SerializeToElement(await CountAsync(AsOwner, new StockCountInput(97, "Three missing"), Version(), "less"), WebJson);

        string[] properties = ["productId", "shopId", "onHand", "reserved", "available", "updatedAtUtc", "version", "movements", "count"];
        Assert.Equal(properties, same.EnumerateObject().Select(property => property.Name));
        Assert.Equal(properties, less.EnumerateObject().Select(property => property.Name));
        Assert.Equal("[]", same.GetProperty("movements").GetRawText());
        Assert.Equal($$"""{"id":"{{database.Saved[1].Recording.Count!.Id}}","expectedQuantity":100,"countedQuantity":100,"difference":0,"note":null}""", same.GetProperty("count").GetRawText());
        var (movement, count) = database.Saved[^1].Recording;
        Assert.Equal($$"""{"id":"{{movement!.Id}}","number":2,"type":"adjustment","reason":"stock_count","onHandBefore":100,"onHandDelta":-3,"onHandAfter":97,"reservedDelta":0,"reservedAfter":0,"referenceNumber":null,"note":"Three missing","actor":"partner"}""",
            Assert.Single(less.GetProperty("movements").EnumerateArray().ToArray()).GetRawText());
        Assert.Equal($$"""{"id":"{{count!.Id}}","expectedQuantity":100,"countedQuantity":97,"difference":-3,"note":"Three missing"}""", less.GetProperty("count").GetRawText());
    }

    [Fact]
    public async Task AProductWithoutOpeningStock_IsRefused_AndNothingIsCreated()
    {
        var error = await RefusedAsync(AsOwner, new StockCountInput(5, "First count"), "v1-1");

        Assert.Equal(("inventory_not_configured", 409), (error.Code, error.Status));
        Assert.Empty(database.Saved);
        Assert.Equal(["inventory.stock.count Denied:inventory_not_configured"], Audits());
    }

    [Theory]
    [InlineData(null, null, "countedQuantity")]
    [InlineData("-1", null, "countedQuantity")]
    [InlineData("2.5", null, "countedQuantity")]
    [InlineData("1000001", null, "countedQuantity")]
    [InlineData("10", "Call 98111 00001", "note")]
    [InlineData("10", "Ask shop@example.com", "note")]
    [InlineData("0.5", "98111-00001", "countedQuantity,note")]
    public async Task InvalidFields_AreAllNamed_AndNothingIsRead(string? counted, string? note, string fields)
    {
        var error = await RefusedAsync(AsOwner, new StockCountInput(Number(counted), note), "v1-1");

        Assert.Equal(("inventory_invalid", 400, fields), (error.Code, error.Status, string.Join(',', error.Errors!.Keys)));
        if (counted is null) Assert.Equal(["Counted quantity is required. Enter 0 if the shelf is empty."], error.Errors["countedQuantity"]);
        if (counted is "2.5") Assert.Equal(["Enter a whole number of pieces or packs."], error.Errors["countedQuantity"]);
        if (counted is "1000001" or "-1") Assert.Equal(["Enter a number from 0 to 1000000."], error.Errors["countedQuantity"]);
        Assert.Equal((0, 0), (database.Transactions, database.Audits.Count));
    }

    [Fact]
    public async Task ANoteLongerThan500Characters_IsRefused()
    {
        var error = await RefusedAsync(AsOwner, new StockCountInput(1, new string('a', 501)), "v1-1");
        Assert.Equal(["note"], error.Errors!.Keys);
        Assert.Equal(0, database.Transactions);
    }

    /// <summary>§10.1: the count depends on what the person saw, so the version is required (428) and must be current (412).</summary>
    [Fact]
    public async Task TheVersion_IsRequired_AndAStaleOneIsRefusedAndAudited()
    {
        await OpenAsync(100);
        var counted = Version();

        foreach (var missing in new[] { null, "", " " })
        {
            var error = await RefusedAsync(AsOwner, new StockCountInput(97, "Three missing"), missing);
            Assert.Equal(("precondition_required", 428), (error.Code, error.Status));
        }
        Assert.Equal((1, 1), (database.Transactions, database.Audits.Count)); // only the opening

        await Service().ReceiveStockAsync(AsOwner, product, new StockReceiptInput(10), "receipt");
        foreach (var stale in new[] { counted, "v1-1", "garbage" })
        {
            var error = await RefusedAsync(AsOwner, new StockCountInput(97, "Three missing"), stale);
            Assert.Equal(("version_mismatch", 412), (error.Code, error.Status));
        }
        // A stale version is refused also when the count would agree with the system.
        Assert.Equal("version_mismatch", (await RefusedAsync(AsOwner, new StockCountInput(110), counted)).Code);
        Assert.Equal(2, database.Saved.Count);
        Assert.Equal(4, database.Audits.Count(audit => audit.Reason == "version_mismatch" && audit.Outcome == AdminAuditOutcome.Denied));

        // Quoted and weak forms are read as in products and shops.
        Assert.Equal(97, (await CountAsync(AsOwner, new StockCountInput(97, "Three missing"), $"W/\"{Version()}\"")).OnHand);
    }

    /// <summary>§3.2, R4 and §6.5: in step 2 a count below the reserved units is refused. The shortage workflow comes with M4.</summary>
    [Fact]
    public async Task ACountBelowTheReservedUnits_IsRefusedAndAudited_AndChangesNothing()
    {
        await OpenAsync(10);
        database.Reserve(4);

        var error = await RefusedAsync(AsOwner, new StockCountInput(3, "Only three left"), Version());

        Assert.Equal(("quantity_exceeds_stock", 409), (error.Code, error.Status));
        Assert.Equal("The counted quantity cannot be lower than the 4 units reserved for orders. Check the count, or the orders that hold these units.", error.Message);
        Assert.Single(database.Saved);
        Assert.Equal("inventory.stock.count Denied:quantity_exceeds_stock", Audits()[^1]);

        // Exactly the reserved units is allowed, and leaves nothing available.
        var answer = await CountAsync(AsOwner, new StockCountInput(4, "Only four left"), Version());
        Assert.Equal((4, 4, 0, -6), (answer.OnHand, answer.Reserved, answer.Available, answer.Count.Difference));
        Assert.Equal(4, database.Saved[^1].Recording.Count!.Reserved);
    }

    [Fact]
    public async Task ACountOfZero_IsAllowed_WhenNothingIsReserved()
    {
        await OpenAsync(10);
        Assert.Equal((0, -10), await CountAsync(AsOwner, new StockCountInput(0, "Shelf empty"), Version()) is var answer ? (answer.OnHand, answer.Count.Difference) : default);
        // And an empty shelf that the system already knows is empty is recorded without a difference.
        Assert.Empty((await CountAsync(AsOwner, new StockCountInput(0), Version(), "again")).Movements);
    }

    [Fact]
    public async Task TheMaximum_CanBeCounted()
    {
        await OpenAsync(10);
        Assert.Equal(1_000_000, (await CountAsync(AsOwner, new StockCountInput(1_000_000, "Warehouse"), Version())).OnHand);
    }

    /// <summary>
    /// §6.3: a difference needs a note from everybody. An administrator in a partner's shop explains every count, also one without a
    /// difference, because it is recorded in the owner's shop.
    /// </summary>
    [Fact]
    public async Task ANote_IsRequiredForADifference_AndForAnAdministratorInAPartnersShop()
    {
        await OpenAsync(100);

        var missing = await RefusedAsync(AsOwner, new StockCountInput(97, " "), Version());
        Assert.Equal(["Explain the difference in a note: 100 units were expected and 97 were counted."], missing.Errors!["note"]);
        Assert.Equal(["Explain this change in a note. The shop owner can read it."], (await RefusedAsync(AsAdmin, new StockCountInput(100), Version())).Errors!["note"]);
        Assert.Equal(["Explain this change in a note. The shop owner can read it."], (await RefusedAsync(AsAdmin, new StockCountInput(99), Version())).Errors!["note"]);
        Assert.Single(database.Saved);
        Assert.Single(database.Audits); // invalid input, not a refused change

        Assert.Null((await CountAsync(AsOwner, new StockCountInput(100), Version(), "owner-same")).Count.Note);
        Assert.Equal(("admin", 99), await CountAsync(AsAdmin, new StockCountInput(99, "Checked with the owner"), Version(), "admin") is var answer ? (answer.Movements[0].Actor, answer.OnHand) : default);
        Assert.Equal("Recount", (await CountAsync(AsAdmin, new StockCountInput(99, "Recount"), Version(), "admin-same")).Count.Note);

        database.Shop = new LockedShop(shop, null, ShopOperatedBy.Dharma, true);
        Assert.Empty((await CountAsync(AsAdmin, new StockCountInput(99), Version(), "dharma-same")).Movements);
        // A difference still needs one there, from administrators too.
        Assert.Equal(["Explain the difference in a note: 99 units were expected and 98 were counted."],
            (await RefusedAsync(AsAdmin, new StockCountInput(98), Version(), "dharma-diff")).Errors!["note"]);
    }

    /// <summary>B8 and T17: a count never changes the unit, the threshold or the reserved units; it only sets on hand.</summary>
    [Fact]
    public async Task ACount_LeavesTheUnitThresholdAndReservedUnitsAlone()
    {
        await Service().OpenStockAsync(AsOwner, product, new OpeningStockInput("piece", 10, LowStockThreshold: 3), "opening");
        database.Reserve(2);

        await CountAsync(AsOwner, new StockCountInput(12, "Found two"), Version());

        var balance = database.Saved[^1].Balance!;
        Assert.Null(balance.Configuration); // the unit and threshold are set only with the record
        Assert.Equal((12, 2), (balance.Balance.OnHand, balance.Balance.Reserved));
        Assert.Equal(2, database.Saved[^1].Recording.Count!.Reserved);
    }

    [Fact]
    public async Task AnInactiveShop_CanStillBeCounted()
    {
        await OpenAsync(10);
        database.Shop = new LockedShop(shop, Owner, ShopOperatedBy.Partner, IsActive: false);
        Assert.Equal(8, (await CountAsync(AsOwner, new StockCountInput(8, "Two missing"), Version())).OnHand);
    }

    /// <summary>
    /// T12 and §13.2: the key is checked before If-Match, so a repetition gets its first answer even after later changes, with the version
    /// it had then. Every changed field is a conflict; If-Match is not part of the fingerprint.
    /// </summary>
    [Theory]
    [InlineData(97, "Three missing")]
    [InlineData(100, null)]
    public async Task ARepetition_GetsAnEqualAnswer_AlsoAfterLaterChanges_AndEveryChangedFieldIsAConflict(int counted, string? note)
    {
        await OpenAsync(100);
        var version = Version();
        var input = new StockCountInput(counted, note);
        var first = JsonSerializer.Serialize(await CountAsync(AsOwner, input, version));
        await Service().ReceiveStockAsync(AsOwner, product, new StockReceiptInput(5), "receipt");
        var saved = database.Saved.Count;

        Assert.Equal(first, JsonSerializer.Serialize(await CountAsync(AsOwner, input, version)));     // the version is stale by now
        Assert.Equal(first, JsonSerializer.Serialize(await CountAsync(AsOwner, input, Version())));   // a newer one is fine too
        Assert.Equal(first, JsonSerializer.Serialize(await CountAsync(AsOwner, new StockCountInput(counted * 1.0m, $" {note} "), "v1-1")));
        foreach (var changed in new[] { input with { CountedQuantity = counted + 1 }, input with { Note = "Other note" }, input with { Note = note is null ? "Added" : null } })
            Assert.Equal(("idempotency_conflict", 409), await RefusedAsync(AsOwner, changed, Version()) is var error ? (error.Code, error.Status) : default);

        Assert.Equal(saved, database.Saved.Count);
        Assert.Equal(3, database.Audits.Count(audit => audit.Reason == "idempotency_conflict"));
        Assert.Equal(1, database.Audits.Count(audit => audit.Action == "inventory.stock.count" && audit.Outcome == AdminAuditOutcome.Succeeded));
    }

    /// <summary>T12: the operation is part of the key, so the key of an adjustment is free for a count, and the other way round.</summary>
    [Fact]
    public async Task TheKeyOfAnotherOperation_IsFree()
    {
        await OpenAsync(10);
        await Service().AdjustStockAsync(AsOwner, product, new StockAdjustmentInput(-1, "lost"), "key");
        Assert.Equal(8, (await CountAsync(AsOwner, new StockCountInput(8, "One more missing"), Version(), "key")).OnHand);
        Assert.Equal(7, (await Service().AdjustStockAsync(AsOwner, product, new StockAdjustmentInput(-1, "lost"), "key2")).OnHand);
    }

    [Fact]
    public async Task OnlyTheOwnerOfTheShopAndAdministrators_MayCount()
    {
        await OpenAsync(10);
        var stranger = ProductAccess.ShopOwner(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "corr"), shop);

        Assert.Equal(("shop_not_found", 404), await RefusedAsync(stranger, new StockCountInput(10), Version()) is var refusal ? (refusal.Code, refusal.Status) : default);

        Assert.Equal("inventory.stock.count Denied:shop_not_owned", Audits()[^1]);
        Assert.Single(database.Saved);
    }

    /// <summary>§12 and §19.3: the product must belong to the shop of the route, also for a count without a difference.</summary>
    [Fact]
    public async Task AProductOfAnotherShop_IsRefused_AlsoWithoutADifference()
    {
        await OpenAsync(10);
        database.ProductShop = Guid.NewGuid();

        Assert.Equal(("product_not_found", 404), await RefusedAsync(AsOwner, new StockCountInput(10), Version()) is var refusal ? (refusal.Code, refusal.Status) : default);

        Assert.Equal("inventory.stock.count Denied:shop_not_owned", Audits()[^1]);
        Assert.Single(database.Saved);
    }

    [Fact]
    public async Task AnUnknownProduct_AMissingKey_AndAnEmptyUser_AreRefusedWithoutATransaction()
    {
        var input = new StockCountInput(1, "x");
        Assert.Equal("product_not_found", (await Assert.ThrowsAsync<CatalogAdminException>(() => Service().CountStockAsync(AsAdmin, Guid.NewGuid(), input, "v1-1", "key"))).Code);
        Assert.Equal("idempotency_key_invalid", (await Assert.ThrowsAsync<CatalogAdminException>(() => Service().CountStockAsync(AsOwner, product, input, "v1-1", " "))).Code);
        Assert.Equal("idempotency_key_invalid", (await Assert.ThrowsAsync<CatalogAdminException>(() => Service().CountStockAsync(AsOwner, product, input, "v1-1", null))).Code);
        // §19.3: only signed-in people count. An empty id is a programming error of the caller, never a count record.
        var nobody = ProductAccess.ShopOwner(new AuditActor(Guid.Empty, Guid.NewGuid(), "corr"), shop);
        await Assert.ThrowsAsync<ArgumentException>(() => Service().CountStockAsync(nobody, product, input, "v1-1", "key"));
        Assert.Equal((0, 0), (database.Transactions, database.Audits.Count));
    }

    /// <summary>§19.3: customers and the system never change stock directly, so a count command cannot even be made for them.</summary>
    [Theory]
    [InlineData(InventoryActorType.Customer)]
    [InlineData(InventoryActorType.System)]
    public void CustomersAndTheSystem_CannotCount(InventoryActorType actorType)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InventoryCommand(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "corr"), actorType, shop, product,
            InventoryOperation.StockCount, "key", InventoryRequestFingerprint.StockCount(shop, product, 1, null)));
    }

    /// <summary>
    /// §19.3: the runner recalculates whatever an operation hands it. A count can record only the stock_count adjustment that leads to the
    /// counted quantity; anything else is a programming error, refused before anything is written.
    /// </summary>
    [Fact]
    public async Task AWronglyBuiltCountMovement_IsRefusedByTheRunner_AndNothingIsSaved()
    {
        await OpenAsync(100);
        var before = new StockBalance(100, 0);
        var command = new InventoryCommand(new AuditActor(Owner, Guid.NewGuid(), "corr"), InventoryActorType.Partner, shop, product,
            InventoryOperation.StockCount, "manual", InventoryRequestFingerprint.StockCount(shop, product, 97, "x"));
        (StockChange? Change, int Counted)[] wrong =
        [
            (new StockChange(InventoryMovementType.Adjustment, InventoryReasons.Lost, before, new StockBalance(97, 0)), 97),       // another reason
            (new StockChange(InventoryMovementType.Damage, InventoryReasons.StockCount, before, new StockBalance(97, 0)), 97),     // another type
            (new StockChange(InventoryMovementType.Adjustment, InventoryReasons.StockCount, before, new StockBalance(97, 0)), 96), // another quantity
            (new StockChange(InventoryMovementType.Adjustment, InventoryReasons.StockCount, new StockBalance(90, 0), new StockBalance(97, 0)), 97), // not the locked balance
            (null, 97)                                                                                                                // a difference without its movement
        ];

        foreach (var (change, counted) in wrong)
            await Assert.ThrowsAsync<InvalidOperationException>(() => database.CreateRunner().RunAsync(command, transaction => transaction.Record(change, countedQuantity: counted, note: "x")));
        // A count without its counted quantity is not a count.
        await Assert.ThrowsAsync<InvalidOperationException>(() => database.CreateRunner().RunAsync(command, transaction =>
            transaction.Record(new StockChange(InventoryMovementType.Adjustment, InventoryReasons.StockCount, before, new StockBalance(97, 0)), note: "x")));

        Assert.Single(database.Saved);
        Assert.Equal(6, database.Audits.Count(audit => audit.Outcome == AdminAuditOutcome.Failed));
    }

    private static decimal? Number(string? text) => text is null ? null : decimal.Parse(text, CultureInfo.InvariantCulture);

    private string[] Audits() => database.Audits.Select(audit => $"{audit.Action} {audit.Outcome}:{audit.Reason}").ToArray();

    private LockedInventory? Locked() => database.LockInventoryAsync(product, CancellationToken.None).GetAwaiter().GetResult();

    private string Version() => EntityVersion.Of(Locked()!.VersionUtc);

    private Task<OpeningStockDto> OpenAsync(int quantity) => Service().OpenStockAsync(AsOwner, product, new OpeningStockInput("pack", quantity), "opening");

    private Task<StockCountDto> CountAsync(ProductAccess access, StockCountInput input, string? ifMatch, string key = "key") => Service().CountStockAsync(access, product, input, ifMatch, key);

    private Task<CatalogAdminException> RefusedAsync(ProductAccess access, StockCountInput input, string? ifMatch, string key = "key") =>
        Assert.ThrowsAsync<CatalogAdminException>(() => CountAsync(access, input, ifMatch, key));

    private InventoryAdministrationService Service() => new(database.CreateRunner(), products);
}
