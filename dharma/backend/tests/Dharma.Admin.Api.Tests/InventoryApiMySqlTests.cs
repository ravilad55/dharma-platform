using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The inventory endpoints of step 2 (doc 28 §10.2, §19.9) over HTTP, through the real admin host, its policies and the isolated MySQL test
/// server: the five changes and the two reads, for administrators and shop owners. Covers the answers and their ETags, access (another
/// owner's shop, a product of another shop, a Dharma-operated shop, wrong roles), the Denied audit of refused changes, headers, fractions and
/// malformed JSON, repetition, and the filters and paging of the history. The operations themselves are tested in the Stock*MySqlTests.
/// </summary>
public sealed class InventoryApiMySqlTests(AdminMySqlFactory factory) : IClassFixture<AdminMySqlFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly string[] ChangeFields = ["available", "movements", "onHand", "productId", "reserved", "shopId", "updatedAtUtc", "version"];
    private static readonly string[] OpeningFields = [.. ChangeFields, "lowStockThreshold"];
    private static readonly string[] CountFields = [.. ChangeFields, "count"];
    private static readonly string[] MovementFields =
        ["actor", "id", "note", "number", "onHandAfter", "onHandBefore", "onHandDelta", "reason", "referenceNumber", "reservedAfter", "reservedDelta", "type"];
    private static readonly string[] HistoryFields = [.. MovementFields, "actorName", "occurredAtUtc", "orderId", "orderNumber"];
    private static readonly string[] ItemFields =
        ["available", "lowStockThreshold", "onHand", "productId", "productName", "reserved", "shopId", "shopName", "shortage", "sku", "stockStatus", "trackingMode", "unit", "updatedAtUtc", "version"];
    private static readonly string[] PageFields = ["items", "page", "pageSize", "totalCount"];
    private static readonly string[] StoredHistoryTypes = ["opening_stock", "receipt", "damage"];

    private readonly ShopApiDriver api = new(factory, "+91978");

    /// <summary>The seven operations of one scope, each with a valid body and fresh key, as another owner or an intruder would send them.</summary>
    private static readonly (string Path, string Action, object Body, bool IfMatch)[] Changes =
    [
        ("opening-stock", "inventory.stock.initialize", new { unit = "piece", quantity = 5 }, false),
        ("receipts", "inventory.stock.receive", new { quantity = 5 }, false),
        ("adjustments", "inventory.stock.adjust", new { quantityChange = 1, reason = "found" }, false),
        ("write-offs", "inventory.stock.write_off", new { type = "damage", quantity = 1, reason = "broken" }, false),
        ("stock-count", "inventory.stock.count", new { countedQuantity = 3, note = "Shelf count" }, true)
    ];

    [Fact]
    public async Task Owner_RunsAllFiveChanges_AndReadsStockAndHistory_ThroughTheRoutesOfTheirShop()
    {
        var (ownerId, token) = await api.SignInAsync(RoleCodes.PoojaShop);
        var shopId = await api.SeedShopAsync(ShopOperatedBy.Partner, ownerId, active: true, "Owner flow shop");
        var productId = await SeedProductAsync(shopId);
        var scope = Partner(shopId, productId);

        var opened = await SendAsync(HttpMethod.Post, $"{scope}/opening-stock", token, new { unit = "pack", quantity = 12, lowStockThreshold = 10 }, key: NewKey());
        Assert.Equal(HttpStatusCode.OK, opened.Status);
        Assert.Equal(OpeningFields.Order(StringComparer.Ordinal), Names(opened.Body));
        Assert.Equal((12, 0, 12, 10), (Int(opened, "onHand"), Int(opened, "reserved"), Int(opened, "available"), Int(opened, "lowStockThreshold")));
        Assert.Equal($"\"{opened.Text("version")}\"", opened.ETag);
        var openingMovement = Assert.Single(opened.Body.GetProperty("movements").EnumerateArray());
        Assert.Equal(MovementFields.Order(StringComparer.Ordinal), Names(openingMovement));
        Assert.Equal(("opening_stock", "partner", 1), (openingMovement.GetProperty("type").GetString(), openingMovement.GetProperty("actor").GetString(), openingMovement.GetProperty("number").GetInt32()));

        var receipt = await SendAsync(HttpMethod.Post, $"{scope}/receipts", token, new { quantity = 50, referenceNumber = "INV-20261216-001", note = "Diwali restock" }, key: NewKey());
        Assert.Equal(HttpStatusCode.OK, receipt.Status);
        Assert.Equal(ChangeFields.Order(StringComparer.Ordinal), Names(receipt.Body));
        Assert.Equal(62, Int(receipt, "onHand"));
        Assert.Equal("INV-20261216-001", receipt.Body.GetProperty("movements")[0].GetProperty("referenceNumber").GetString());

        var adjustment = await SendAsync(HttpMethod.Post, $"{scope}/adjustments", token, new { quantityChange = -2, reason = "lost" }, key: NewKey());
        Assert.Equal((HttpStatusCode.OK, 60), (adjustment.Status, Int(adjustment, "onHand")));
        var writeOff = await SendAsync(HttpMethod.Post, $"{scope}/write-offs", token, new { type = "wastage", quantity = 5, reason = "spoiled" }, key: NewKey());
        Assert.Equal((HttpStatusCode.OK, 55, "wastage"), (writeOff.Status, Int(writeOff, "onHand"), writeOff.Body.GetProperty("movements")[0].GetProperty("type").GetString()));

        // The count sends the version the GET gave as its ETag.
        var item = await SendAsync(HttpMethod.Get, scope, token);
        Assert.Equal(HttpStatusCode.OK, item.Status);
        Assert.Equal(ItemFields.Order(StringComparer.Ordinal), Names(item.Body));
        Assert.Equal((55, 0, 55, 0, "pack", "in_stock", 10, "none"),
            (Int(item, "onHand"), Int(item, "reserved"), Int(item, "available"), Int(item, "shortage"), item.Text("unit"), item.Text("stockStatus"), Int(item, "lowStockThreshold"), item.Text("trackingMode")));
        Assert.Equal(("Owner flow shop", writeOff.Text("version"), $"\"{writeOff.Text("version")}\""), (item.Text("shopName"), item.Text("version"), item.ETag));

        var count = await SendAsync(HttpMethod.Post, $"{scope}/stock-count", token, new { countedQuantity = 8, note = "Rats got to the rest" }, key: NewKey(), ifMatch: item.ETag);
        Assert.Equal(HttpStatusCode.OK, count.Status);
        Assert.Equal(CountFields.Order(StringComparer.Ordinal), Names(count.Body));
        Assert.Equal((55, 8, -47), (count.Body.GetProperty("count").GetProperty("expectedQuantity").GetInt32(), count.Body.GetProperty("count").GetProperty("countedQuantity").GetInt32(),
            count.Body.GetProperty("count").GetProperty("difference").GetInt32()));
        Assert.Equal("stock_count", count.Body.GetProperty("movements")[0].GetProperty("reason").GetString());
        Assert.Equal("low_stock", (await SendAsync(HttpMethod.Get, scope, token)).Text("stockStatus"));

        var history = await SendAsync(HttpMethod.Get, $"{scope}/movements", token);
        Assert.Equal(HttpStatusCode.OK, history.Status);
        Assert.Equal(PageFields, Names(history.Body));
        var movements = history.Body.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal([5, 4, 3, 2, 1], movements.Select(m => m.GetProperty("number").GetInt32()));
        Assert.Equal(["adjustment", "wastage", "adjustment", "receipt", "opening_stock"], movements.Select(m => m.GetProperty("type").GetString()));
        Assert.All(movements, m =>
        {
            Assert.Equal(HistoryFields.Order(StringComparer.Ordinal), Names(m));
            Assert.Equal(JsonValueKind.Null, m.GetProperty("actorName").ValueKind);
        });
        Assert.Equal((5, 1, 20), (Int(history, "totalCount"), Int(history, "page"), Int(history, "pageSize")));

        // Every change left one success record for the owner, on the product.
        var audit = await api.AuditOfTargetAsync(productId);
        Assert.Equal(["inventory.stock.initialize", "inventory.stock.receive", "inventory.stock.adjust", "inventory.stock.write_off", "inventory.stock.count"], audit.Select(a => a.Action));
        Assert.All(audit, a => Assert.Equal((AdminAuditOutcome.Succeeded, ownerId), (a.Outcome, a.ActorUserId)));
    }

    [Fact]
    public async Task Administrator_ReachesEveryShopWithoutAShopInTheRoute_NeedsANoteInAPartnersShop_AndAloneSeesNames()
    {
        var (ownerId, ownerToken) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (adminId, adminToken) = await api.SignInAsync(RoleCodes.Admin);
        var partnerShop = await api.SeedShopAsync(ShopOperatedBy.Partner, ownerId, active: true, "Admin partner shop");
        var dharmaShop = await api.SeedShopAsync(ShopOperatedBy.Dharma, null, active: true, "Admin Dharma shop");
        var partnerProduct = await SeedProductAsync(partnerShop);
        var dharmaProduct = await SeedProductAsync(dharmaShop);

        // In a partner's shop the owner reads the note, so it is required; it is checked under the shop lock and not audited.
        var withoutNote = await SendAsync(HttpMethod.Post, $"{Admin(partnerProduct)}/opening-stock", adminToken, new { unit = "piece", quantity = 4 }, key: NewKey());
        AssertProblem(withoutNote, HttpStatusCode.BadRequest, "inventory_invalid");
        Assert.True(withoutNote.Body.GetProperty("errors").TryGetProperty("note", out _));
        Assert.Empty(await api.AuditAsync(withoutNote.CorrelationId));

        var opened = await SendAsync(HttpMethod.Post, $"{Admin(partnerProduct)}/opening-stock", adminToken, new { unit = "piece", quantity = 4, note = "Set up for the owner" }, key: NewKey());
        Assert.Equal(HttpStatusCode.OK, opened.Status);
        Assert.Equal((partnerShop, "admin"), (opened.Body.GetProperty("shopId").GetGuid(), opened.Body.GetProperty("movements")[0].GetProperty("actor").GetString()));
        // In a Dharma shop no note is needed.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{Admin(dharmaProduct)}/opening-stock", adminToken, new { unit = "pack", quantity = 0 }, key: NewKey())).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{Partner(partnerShop, partnerProduct)}/receipts", ownerToken, new { quantity = 3 }, key: NewKey())).Status);

        var adminItem = await SendAsync(HttpMethod.Get, Admin(dharmaProduct), adminToken);
        Assert.Equal((HttpStatusCode.OK, dharmaShop, "out_of_stock"), (adminItem.Status, adminItem.Body.GetProperty("shopId").GetGuid(), adminItem.Text("stockStatus")));

        // The administrator sees who made each change; the owner sees only that it was an administrator (D5).
        var adminHistory = (await SendAsync(HttpMethod.Get, $"{Admin(partnerProduct)}/movements", adminToken)).Body.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal([("partner", "Step 6"), ("admin", "Step 6")], adminHistory.Select(m => (m.GetProperty("actor").GetString(), m.GetProperty("actorName").GetString())));
        var ownerHistory = (await SendAsync(HttpMethod.Get, $"{Partner(partnerShop, partnerProduct)}/movements", ownerToken)).Body.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal([("partner", JsonValueKind.Null), ("admin", JsonValueKind.Null)], ownerHistory.Select(m => (m.GetProperty("actor").GetString(), m.GetProperty("actorName").ValueKind)));
        Assert.Equal("Set up for the owner", ownerHistory[1].GetProperty("note").GetString());
        Assert.Equal(adminId, (await api.AuditOfTargetAsync(partnerProduct)).First().ActorUserId);
    }

    [Fact]
    public async Task ProductWithoutOpeningStock_ReadsAsNotConfigured_WithNullQuantitiesAndNoETag_AndAnEmptyHistory()
    {
        var (ownerId, token) = await api.SignInAsync(RoleCodes.PoojaShop);
        var shopId = await api.SeedShopAsync(ShopOperatedBy.Partner, ownerId, active: false, "Inactive shop"); // an inactive shop's owner still manages stock (B9)
        var productId = await SeedProductAsync(shopId);

        var item = await SendAsync(HttpMethod.Get, Partner(shopId, productId), token);
        Assert.Equal((HttpStatusCode.OK, (string?)null, "not_configured", "none"), (item.Status, item.ETag, item.Text("stockStatus"), item.Text("trackingMode")));
        foreach (var field in new[] { "onHand", "reserved", "available", "shortage", "unit", "lowStockThreshold", "updatedAtUtc", "version" })
            Assert.Equal(JsonValueKind.Null, item.Body.GetProperty(field).ValueKind);

        var history = await SendAsync(HttpMethod.Get, $"{Partner(shopId, productId)}/movements", token);
        Assert.Equal((HttpStatusCode.OK, 0, 0), (history.Status, history.Body.GetProperty("items").GetArrayLength(), Int(history, "totalCount")));

        // Changes other than opening stock are refused and audited.
        var receipt = await SendAsync(HttpMethod.Post, $"{Partner(shopId, productId)}/receipts", token, new { quantity = 1 }, key: NewKey());
        AssertProblem(receipt, HttpStatusCode.Conflict, "inventory_not_configured");
        Assert.Equal(AdminAuditOutcome.Denied, Assert.Single(await api.AuditAsync(receipt.CorrelationId)).Outcome);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{Partner(shopId, productId)}/opening-stock", token, new { unit = "piece", quantity = 0 }, key: NewKey())).Status);
    }

    [Fact]
    public async Task AnotherOwnersShop_AProductOfAnotherShop_AndADharmaShop_Answer404_ChangeNothing_AndRecordEveryRefusedChange()
    {
        var (ownerA, tokenA) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (ownerB, tokenB) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (_, adminToken) = await api.SignInAsync(RoleCodes.Admin);
        var shopA = await api.SeedShopAsync(ShopOperatedBy.Partner, ownerA, active: true, "Shop A");
        var shopB = await api.SeedShopAsync(ShopOperatedBy.Partner, ownerB, active: true, "Shop B");
        var dharmaShop = await api.SeedShopAsync(ShopOperatedBy.Dharma, null, active: true, "Dharma shop");
        var productA = await SeedProductAsync(shopA);
        var dharmaProduct = await SeedProductAsync(dharmaShop);
        var opened = await SendAsync(HttpMethod.Post, $"{Partner(shopA, productA)}/opening-stock", tokenA, new { unit = "piece", quantity = 9 }, key: NewKey());
        Assert.Equal(HttpStatusCode.OK, opened.Status);
        var version = $"\"{opened.Text("version")}\"";
        var before = await StateAsync(productA);

        // B names A's shop; B names their own shop with A's product; B names the Dharma shop (no owner) with its product.
        foreach (var (route, code, reason) in new[]
        {
            (Partner(shopA, productA), "shop_not_found", "shop_not_owned"),
            (Partner(shopB, productA), "product_not_found", "shop_not_owned"),
            (Partner(dharmaShop, dharmaProduct), "shop_not_found", "shop_not_owned")
        })
        {
            foreach (var path in new[] { "", "/movements" })
            {
                var read = await SendAsync(HttpMethod.Get, route + path, tokenB);
                AssertProblem(read, HttpStatusCode.NotFound, code);
                Assert.DoesNotContain("Shop A", read.Body.ToString(), StringComparison.Ordinal);
                Assert.Empty(await api.AuditAsync(read.CorrelationId)); // reads are not audited
            }
            foreach (var (path, action, body, ifMatch) in Changes)
            {
                var write = await SendAsync(HttpMethod.Post, $"{route}/{path}", tokenB, body, key: NewKey(), ifMatch: ifMatch ? version : null);
                AssertProblem(write, HttpStatusCode.NotFound, code);
                var record = Assert.Single(await api.AuditAsync(write.CorrelationId));
                Assert.Equal((action, AdminAuditOutcome.Denied, reason, ownerB), (record.Action, record.Outcome, record.Reason, record.ActorUserId));
            }
        }
        Assert.Equal(before, await StateAsync(productA));
        Assert.Equal(0, await api.QueryAsync(db => db.InventoryItems.CountAsync(i => i.ProductId == dharmaProduct)));

        // Policies refuse the wrong role outright, before any shop or product is looked at.
        var (customerId, _) = await api.SeedUserAsync(true, RoleCodes.Customer);
        var (customerToken, _) = await api.MintAsync(customerId, [RoleCodes.Customer]);
        foreach (var (url, token, status) in new[]
        {
            (Partner(shopA, productA), adminToken, HttpStatusCode.Forbidden),
            (Admin(productA), tokenA, HttpStatusCode.Forbidden),
            (Admin(productA), customerToken, HttpStatusCode.Forbidden),
            (Partner(shopA, productA), customerToken, HttpStatusCode.Forbidden),
            (Admin(productA), (string?)null, HttpStatusCode.Unauthorized),
            (Partner(shopA, productA), null, HttpStatusCode.Unauthorized)
        })
        {
            Assert.Equal(status, (await SendAsync(HttpMethod.Get, url, token)).Status);
            Assert.Equal(status, (await SendAsync(HttpMethod.Post, $"{url}/receipts", token, new { quantity = 1 }, key: NewKey())).Status);
        }
        Assert.Equal(before, await StateAsync(productA));

        // Unknown products: 404 for both scopes.
        AssertProblem(await SendAsync(HttpMethod.Get, Admin(Guid.NewGuid()), adminToken), HttpStatusCode.NotFound, "product_not_found");
        AssertProblem(await SendAsync(HttpMethod.Post, $"{Admin(Guid.NewGuid())}/receipts", adminToken, new { quantity = 1 }, key: NewKey()), HttpStatusCode.NotFound, "product_not_found");
        AssertProblem(await SendAsync(HttpMethod.Get, $"{Partner(shopA, Guid.NewGuid())}/movements", tokenA), HttpStatusCode.NotFound, "product_not_found");
    }

    [Fact]
    public async Task EveryChange_Answers200WithItsVersionAsETag_AndAReplayGetsTheSameStatusBodyAndETag()
    {
        var (ownerId, token) = await api.SignInAsync(RoleCodes.PoojaShop);
        var shopId = await api.SeedShopAsync(ShopOperatedBy.Partner, ownerId, active: true, "Replay shop");
        var productId = await SeedProductAsync(shopId);
        var scope = Partner(shopId, productId);
        var steps = new (string Path, object Body)[]
        {
            ("opening-stock", new { unit = "piece", quantity = 20, lowStockThreshold = 3 }),
            ("receipts", new { quantity = 5, referenceNumber = "BILL-7" }),
            ("adjustments", new { quantityChange = -1, reason = "lost" }),
            ("write-offs", new { type = "damage", quantity = 2, reason = "broken" }),
            ("stock-count", new { countedQuantity = 21, note = "Recounted" })
        };

        foreach (var (path, body) in steps)
        {
            var key = NewKey();
            var ifMatch = path == "stock-count" ? (await SendAsync(HttpMethod.Get, scope, token)).ETag : null;
            var first = await SendAsync(HttpMethod.Post, $"{scope}/{path}", token, body, key: key, ifMatch: ifMatch);
            Assert.True(first.Status == HttpStatusCode.OK, $"{path}: {first}");
            Assert.Equal($"\"{first.Text("version")}\"", first.ETag);
            // The current stock has the version the change produced.
            Assert.Equal(first.ETag, (await SendAsync(HttpMethod.Get, scope, token)).ETag);

            var replay = await SendAsync(HttpMethod.Post, $"{scope}/{path}", token, body, key: key, ifMatch: ifMatch);
            Assert.Equal((HttpStatusCode.OK, first.Body.ToString(), first.ETag), (replay.Status, replay.Body.ToString(), replay.ETag));
            Assert.Empty(await api.AuditAsync(replay.CorrelationId));
        }
        Assert.Equal(5, await api.QueryAsync(db => db.InventoryMovements.CountAsync(m => m.ProductId == productId)));
    }

    [Fact]
    public async Task Headers_IdempotencyKeyIsRequired_TheCountNeedsACurrentIfMatch_AndARepeatGetsTheFirstAnswer()
    {
        var (ownerId, token) = await api.SignInAsync(RoleCodes.PoojaShop);
        var shopId = await api.SeedShopAsync(ShopOperatedBy.Partner, ownerId, active: true, "Header shop");
        var productId = await SeedProductAsync(shopId);
        var scope = Partner(shopId, productId);

        foreach (var key in new[] { null, "", "has space", "has,comma", new string('k', 101) })
        {
            var missing = await SendAsync(HttpMethod.Post, $"{scope}/opening-stock", token, new { unit = "piece", quantity = 5 }, key: key);
            AssertProblem(missing, HttpStatusCode.BadRequest, "idempotency_key_invalid");
        }
        var openKey = NewKey();
        var opened = await SendAsync(HttpMethod.Post, $"{scope}/opening-stock", token, new { unit = "piece", quantity = 5 }, key: openKey);
        Assert.Equal(HttpStatusCode.OK, opened.Status);

        var receiptKey = NewKey();
        var first = await SendAsync(HttpMethod.Post, $"{scope}/receipts", token, new { quantity = 7, note = " First delivery " }, key: receiptKey);
        var again = await SendAsync(HttpMethod.Post, $"{scope}/receipts", token, new { quantity = 7, note = "First delivery" }, key: receiptKey);
        Assert.Equal((HttpStatusCode.OK, first.Body.ToString(), first.ETag), (again.Status, again.Body.ToString(), again.ETag));
        Assert.Empty(await api.AuditAsync(again.CorrelationId)); // a repetition leaves no record
        var conflict = await SendAsync(HttpMethod.Post, $"{scope}/receipts", token, new { quantity = 8 }, key: receiptKey);
        AssertProblem(conflict, HttpStatusCode.Conflict, "idempotency_conflict");
        // Another opening stock with a new key: already configured.
        AssertProblem(await SendAsync(HttpMethod.Post, $"{scope}/opening-stock", token, new { unit = "piece", quantity = 5 }, key: NewKey()), HttpStatusCode.Conflict, "inventory_already_configured");

        var noIfMatch = await SendAsync(HttpMethod.Post, $"{scope}/stock-count", token, new { countedQuantity = 12 }, key: NewKey());
        AssertProblem(noIfMatch, HttpStatusCode.PreconditionRequired, "precondition_required");
        Assert.Empty(await api.AuditAsync(noIfMatch.CorrelationId));
        var stale = await SendAsync(HttpMethod.Post, $"{scope}/stock-count", token, new { countedQuantity = 12 }, key: NewKey(), ifMatch: opened.ETag);
        AssertProblem(stale, HttpStatusCode.PreconditionFailed, "version_mismatch");
        Assert.Equal(AdminAuditOutcome.Denied, Assert.Single(await api.AuditAsync(stale.CorrelationId)).Outcome);

        var countKey = NewKey();
        var count = await SendAsync(HttpMethod.Post, $"{scope}/stock-count", token, new { countedQuantity = 12 }, key: countKey, ifMatch: first.ETag);
        Assert.Equal((HttpStatusCode.OK, 0, first.ETag), (count.Status, count.Body.GetProperty("count").GetProperty("difference").GetInt32(), count.ETag));
        // After a later receipt the same count, with its old If-Match, still gets its first answer.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{scope}/receipts", token, new { quantity = 1 }, key: NewKey())).Status);
        var repeated = await SendAsync(HttpMethod.Post, $"{scope}/stock-count", token, new { countedQuantity = 12 }, key: countKey, ifMatch: first.ETag);
        Assert.Equal((HttpStatusCode.OK, count.Body.ToString()), (repeated.Status, repeated.Body.ToString()));
    }

    [Fact]
    public async Task FractionsWrongTypesAndMalformedJson_Are400InventoryInvalid_WithTheFieldNamed_AndSaveAndAuditNothing()
    {
        var (_, adminToken) = await api.SignInAsync(RoleCodes.Admin);
        var shopId = await api.SeedShopAsync(ShopOperatedBy.Dharma, null, active: true, "Validation shop");
        var productId = await SeedProductAsync(shopId);
        var scope = Admin(productId);

        foreach (var (path, json, field) in new[]
        {
            ("opening-stock", """{ "unit": "piece", "quantity": 2.5 }""", "quantity"),
            ("opening-stock", """{ "unit": "piece", "quantity": "abc" }""", "quantity"),
            ("opening-stock", """{ "unit": "piece", "quantity": 1e400 }""", "quantity"),
            ("opening-stock", """{ "unit": "piece", "quantity": 1, "lowStockThreshold": true }""", "lowStockThreshold"),
            ("opening-stock", """{ "unit": "piece", "quantity": 1, "note": 42 }""", "note"),
            ("opening-stock", """{ "unit": "piece", "quantity": """, "body"),
            ("opening-stock", "[]", "body"),
            ("opening-stock", "", "unit"),
            ("opening-stock", "{}", "quantity"),
            ("opening-stock", """{ "quantity": 1 }""", "unit"),
            ("receipts", "{}", "quantity"),
            ("adjustments", """{ "quantityChange": 1 }""", "reason"),
            ("write-offs", """{ "quantity": 1, "reason": "broken" }""", "type"),
            ("stock-count", """{ "note": "Counted" }""", "countedQuantity"),
            ("receipts", """{ "quantity": 0.5 }""", "quantity"),
            ("adjustments", """{ "quantityChange": -1.25, "reason": "lost" }""", "quantityChange"),
            ("write-offs", """{ "type": "damage", "quantity": 3.0001, "reason": "broken" }""", "quantity"),
            ("stock-count", """{ "countedQuantity": 7.5 }""", "countedQuantity")
        })
        {
            var reply = await SendRawAsync($"{scope}/{path}", adminToken, json, NewKey(), ifMatch: path == "stock-count" ? "\"v1-1\"" : null);
            AssertProblem(reply, HttpStatusCode.BadRequest, "inventory_invalid");
            var errors = reply.Body.GetProperty("errors");
            Assert.True(errors.TryGetProperty(field, out var messages), $"{path} {json}: {reply}");
            Assert.DoesNotContain("System.", errors.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("LineNumber", errors.ToString(), StringComparison.Ordinal);
            if (field.Contains("uantity", StringComparison.Ordinal) && json.Contains('.', StringComparison.Ordinal))
                Assert.Equal("Enter a whole number of pieces or packs.", messages[0].GetString());
            Assert.Empty(await api.AuditAsync(reply.CorrelationId));
        }
        Assert.Equal(0, await api.QueryAsync(db => db.InventoryItems.CountAsync(i => i.ProductId == productId)));

        // A shop id in the body is not part of the contract and is ignored: the shop is always the product's.
        var otherShop = await api.SeedShopAsync(ShopOperatedBy.Dharma, null, active: true, "Other shop");
        var opened = await SendAsync(HttpMethod.Post, $"{scope}/opening-stock", adminToken, new { unit = "piece", quantity = 1, shopId = otherShop }, key: NewKey());
        Assert.Equal((HttpStatusCode.OK, shopId), (opened.Status, opened.Body.GetProperty("shopId").GetGuid()));
    }

    [Fact]
    public async Task History_FiltersByTypeAndTime_PagesWithoutOverlap_AndRefusesInvalidQueriesWith400InventoryQueryInvalid()
    {
        var (_, adminToken) = await api.SignInAsync(RoleCodes.Admin);
        var shopId = await api.SeedShopAsync(ShopOperatedBy.Dharma, null, active: true, "History shop");
        var productId = await SeedProductAsync(shopId);
        var scope = Admin(productId);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{scope}/opening-stock", adminToken, new { unit = "piece", quantity = 10 }, key: NewKey())).Status);
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{scope}/receipts", adminToken, new { quantity = 1 }, key: NewKey())).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{scope}/write-offs", adminToken, new { type = "damage", quantity = 1, reason = "broken" }, key: NewKey())).Status);

        var numbers = new List<int>();
        for (var page = 1; page <= 3; page++)
        {
            var reply = await SendAsync(HttpMethod.Get, $"{scope}/movements?pageSize=2&page={page}", adminToken);
            Assert.Equal((HttpStatusCode.OK, 5, 2, page), (reply.Status, Int(reply, "totalCount"), Int(reply, "pageSize"), Int(reply, "page")));
            numbers.AddRange(reply.Body.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("number").GetInt32()));
        }
        Assert.Equal([5, 4, 3, 2, 1], numbers);

        async Task<string> NumbersAsync(string query) =>
            string.Join(",", (await SendAsync(HttpMethod.Get, $"{scope}/movements?{query}", adminToken)).Body.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("number").GetInt32()));
        Assert.Equal("4,3,2", await NumbersAsync("type=receipt"));
        Assert.Equal("5,1", await NumbersAsync("type=damage,OPENING_STOCK"));
        Assert.Equal("5,1", await NumbersAsync("type=damage&type=opening_stock"));
        Assert.Equal("5,4,3,2,1", await NumbersAsync("includeReservations=true"));
        // This product was never ordered, so the parameter changes nothing: every entry is a stored movement. InventoryHistoryMySqlTests has orders.
        var withoutParameter = await SendAsync(HttpMethod.Get, $"{scope}/movements", adminToken);
        var withReservations = await SendAsync(HttpMethod.Get, $"{scope}/movements?includeReservations=true", adminToken);
        Assert.Equal(withoutParameter.Body.ToString(), withReservations.Body.ToString());
        Assert.All(withReservations.Body.GetProperty("items").EnumerateArray(), m =>
        {
            Assert.Contains(m.GetProperty("type").GetString(), StoredHistoryTypes);
            Assert.Equal((0, 0), (m.GetProperty("reservedDelta").GetInt32(), m.GetProperty("reservedAfter").GetInt32()));
        });

        var times = await api.QueryAsync(db => db.InventoryMovements.AsNoTracking().Where(m => m.ProductId == productId).OrderBy(m => m.MovementNumber).Select(m => m.OccurredAtUtc).ToListAsync());
        string At(DateTimeOffset time) => Uri.EscapeDataString(time.ToOffset(TimeSpan.FromHours(5.5)).ToString("yyyy-MM-ddTHH:mm:ss.fffffffzzz", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("3,2", await NumbersAsync($"from={At(times[1])}&to={At(times[3])}")); // from inclusive, to exclusive

        foreach (var (query, field) in new[]
        {
            ("type=reserved", "type"), ("from=2026-12-16", "from"), ("from=2026-12-16T10:00:00", "from"), ("to=yesterday", "to"),
            ("from=2026-12-16T10:00:00Z&to=2026-12-16T10:00:00Z", "to"), ("page=abc", "page"), ("includeReservations=maybe", "includeReservations")
        })
        {
            var reply = await SendAsync(HttpMethod.Get, $"{scope}/movements?{query}", adminToken);
            AssertProblem(reply, HttpStatusCode.BadRequest, "inventory_query_invalid");
            Assert.True(reply.Body.GetProperty("errors").TryGetProperty(field, out _), $"{query}: {reply}");
        }
        foreach (var query in new[] { "page=0", "pageSize=0", "pageSize=101", $"page={int.MaxValue}&pageSize=100" })
            AssertProblem(await SendAsync(HttpMethod.Get, $"{scope}/movements?{query}", adminToken), HttpStatusCode.BadRequest, "inventory_query_invalid");
    }

    // ---- helpers ----

    /// <summary>ProblemDetails with the code, the correlation id as traceId, and the inventory title.</summary>
    private static void AssertProblem(ApiReply reply, HttpStatusCode status, string code)
    {
        ShopApiDriver.AssertProblem(reply, status, code);
        Assert.Equal("Inventory request could not be completed", reply.Text("title"));
    }

    private static string Admin(Guid productId) => $"/api/v1/admin/inventory/{productId}";

    private static string Partner(Guid shopId, Guid productId) => $"{ShopApiDriver.PartnerShops}/{shopId}/inventory/{productId}";

    private static string NewKey() => Guid.NewGuid().ToString("N");

    private static int Int(ApiReply reply, string property) => reply.Body.GetProperty(property).GetInt32();

    private static string[] Names(JsonElement element) => element.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    private async Task<Guid> SeedProductAsync(Guid shopId)
    {
        var productId = Guid.NewGuid();
        var tag = productId.ToString("N")[..12];
        await api.ExecuteAsync(async db =>
        {
            var now = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddMinutes(-1));
            var categoryId = Guid.NewGuid();
            db.ProductCategories.Add(new ProductCategoryRecord { Id = categoryId, Name = $"Category {tag}", SortOrder = 1, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now });
            await db.SaveChangesAsync();
            db.Products.Add(new ProductRecord
            {
                Id = productId, PoojaShopId = shopId, CategoryId = categoryId, Name = $"Diya {tag}", Sku = $"SKU-{tag}", Price = 149.50m,
                Currency = "INR", IsActive = true, IsAvailable = true, ApprovalStatus = ProductApprovalStatus.Approved, CreatedAtUtc = now, UpdatedAtUtc = now
            });
            await db.SaveChangesAsync();
        });
        return productId;
    }

    /// <summary>The product's balance, movements and counts, to show that a refused request changed nothing.</summary>
    private Task<string> StateAsync(Guid productId) => api.QueryAsync(async db =>
    {
        var item = await db.InventoryItems.AsNoTracking().SingleOrDefaultAsync(i => i.ProductId == productId);
        var movements = await db.InventoryMovements.AsNoTracking().CountAsync(m => m.ProductId == productId);
        var counts = await db.InventoryStockCounts.AsNoTracking().CountAsync(c => c.ProductId == productId);
        return $"{item?.OnHandQuantity}/{item?.ReservedQuantity}/{item?.LastMovementNumber}/{item?.UpdatedAtUtc.UtcTicks}/{movements}/{counts}";
    });

    private Task<ApiReply> SendAsync(HttpMethod method, string url, string? token, object? body = null, string? key = null, string? ifMatch = null) =>
        SendCoreAsync(method, url, token, body is null ? null : JsonContent.Create(body, options: JsonOptions), key, ifMatch);

    private Task<ApiReply> SendRawAsync(string url, string token, string json, string key, string? ifMatch) =>
        SendCoreAsync(HttpMethod.Post, url, token, new StringContent(json, Encoding.UTF8, "application/json"), key, ifMatch);

    private async Task<ApiReply> SendCoreAsync(HttpMethod method, string url, string? token, HttpContent? content, string? key, string? ifMatch)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (key is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        using var response = await api.Client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        var body = text.Length > 0 && mediaType?.EndsWith("json", StringComparison.Ordinal) == true ? JsonDocument.Parse(text).RootElement.Clone() : default;
        return new ApiReply(response.StatusCode, body, response.Headers.ETag?.ToString(),
            response.Headers.TryGetValues("X-Correlation-ID", out var ids) ? ids.Single() : string.Empty, mediaType);
    }
}
