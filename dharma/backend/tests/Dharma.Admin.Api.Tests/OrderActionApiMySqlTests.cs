using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Domain;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using static Dharma.Admin.Api.Tests.ShopApiDriver;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Phase 6 stage A (doc 28 §20) over HTTP, through the real admin host and the isolated MySQL test server: both route families, exact
/// bodies, <c>ETag</c>, <c>If-Match</c>, <c>Idempotency-Key</c>, ProblemDetails, ownership, and a real shop deactivation racing a confirmation.
/// </summary>
public sealed class OrderActionApiMySqlTests(AdminMySqlFactory factory) : IClassFixture<AdminMySqlFactory>
{
    private const string AdminOrders = "/api/v1/admin/orders";
    private const string ProblemTitle = "Order request could not be completed";
    private const string OutOfStock = """{"reason":"out_of_stock"}""";
    private static readonly string[] ActionFields = ["action", "changed", "fromStatus", "occurredAtUtc", "orderId", "orderNumber", "shopId", "status", "version"];
    private static readonly string[] OrderFields =
    [
        "confirmBeforeUtc", "createdAtUtc", "currency", "delivery", "deliveryCharge", "discountAmount", "history", "id", "items", "orderNumber", "shopId", "shopName", "status",
        "subtotal", "taxAmount", "total", "updatedAtUtc", "version"
    ];
    private static readonly string[] Actions = ["confirm", "start-processing", "ready", "dispatch", "deliver", "cancel"];
    private static readonly string[] AuditOnly = ["admin_audit_events"];
    private readonly ShopApiDriver api = new(factory, "+9195");

    [Fact]
    public async Task TheLifecycle_WorksOnBothRoutes_WithVersionsAsETag_AndARepetitionGetsTheSameAnswer()
    {
        var (_, admin) = await api.SignInAsync(RoleCodes.Admin);
        var (owner, partner) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (shop, order) = await SeedAsync(owner);
        var adminUrl = $"{AdminOrders}/{order}";
        var partnerUrl = PartnerUrl(shop, order);

        foreach (var (url, token) in new[] { (adminUrl, admin), (partnerUrl, partner) })
        {
            var read = await SendAsync(HttpMethod.Get, url, token);
            Assert.Equal((HttpStatusCode.OK, "\"o1\"", "o1"), (read.Status, read.ETag, read.Text("version")));
            Assert.Equal(OrderFields, Names(read.Body));
            Assert.Equal((int)OrderStatus.Pending, read.Body.GetProperty("status").GetInt32());
            Assert.Equal(1, read.Body.GetProperty("items").GetArrayLength());
        }

        var confirmed = await SendAsync(HttpMethod.Post, $"{partnerUrl}/confirm", partner, key: "k-1", ifMatch: "\"o1\"");
        Assert.Equal(ActionFields, Names(confirmed.Body));
        AssertAction(confirmed, "confirm", OrderStatus.Pending, OrderStatus.Confirmed, changed: true, "o2");
        Assert.Equal((order, shop), (confirmed.Body.GetProperty("orderId").GetGuid(), confirmed.Body.GetProperty("shopId").GetGuid()));
        AssertAction(await SendAsync(HttpMethod.Post, $"{adminUrl}/start-processing", admin, key: "k-2", ifMatch: confirmed.ETag),
            "start_processing", OrderStatus.Confirmed, OrderStatus.Processing, changed: true, "o3");
        AssertAction(await SendAsync(HttpMethod.Post, $"{partnerUrl}/ready", partner, key: "k-3", ifMatch: "\"o3\""),
            "ready", OrderStatus.Processing, OrderStatus.ReadyForDelivery, changed: true, "o4");
        AssertAction(await SendAsync(HttpMethod.Post, $"{adminUrl}/cancel", admin, """{"reason":"address_not_served","note":"Outside the area"}""", "k-4", "\"o4\""),
            "cancel", OrderStatus.ReadyForDelivery, OrderStatus.Cancelled, changed: true, "o5");

        // The first request again, after the order has moved on: the same body and ETag, and nothing is written.
        var before = await api.CaptureAsync();
        var repeated = await SendAsync(HttpMethod.Post, $"{partnerUrl}/confirm", partner, key: "k-1", ifMatch: "\"o1\"");
        Assert.Equal((HttpStatusCode.OK, confirmed.ETag, confirmed.Body.GetRawText()), (repeated.Status, repeated.ETag, repeated.Body.GetRawText()));
        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after the repetition");

        var read5 = await SendAsync(HttpMethod.Get, partnerUrl, partner);
        Assert.Equal(("\"o5\"", 4), (read5.ETag, read5.Body.GetProperty("history").GetArrayLength()));
        Assert.Equal(["order.confirm", "order.process", "order.ready", "order.cancel"], (await api.AuditOfTargetAsync(order)).Select(e => e.Action));
        var audit = Assert.Single(await api.AuditAsync(confirmed.CorrelationId));
        Assert.Equal((AdminAuditOutcome.Succeeded, owner, "order"), (audit.Outcome, audit.ActorUserId, audit.TargetType));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Dispatch_TakesTheStock_AnswersARepetition_AndRefusesASecondDispatch(bool byAdministrator)
    {
        var (_, admin) = await api.SignInAsync(RoleCodes.Admin);
        var (owner, partner) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (shop, order) = await SeedAsync(owner);
        var (url, token) = byAdministrator ? ($"{AdminOrders}/{order}", admin) : (PartnerUrl(shop, order), partner);
        foreach (var (action, version) in new[] { ("confirm", "\"o1\""), ("start-processing", "\"o2\""), ("ready", "\"o3\"") })
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{url}/{action}", token, key: "k", ifMatch: version)).Status);

        AssertOrderProblem(await SendAsync(HttpMethod.Post, $"{url}/dispatch", token, key: "d", ifMatch: "\"o3\""), HttpStatusCode.PreconditionFailed, "version_mismatch");
        var dispatched = await SendAsync(HttpMethod.Post, $"{url}/dispatch", token, key: "d", ifMatch: "\"o4\"");
        AssertAction(dispatched, "dispatch", OrderStatus.ReadyForDelivery, OrderStatus.OutForDelivery, changed: true, "o5");
        Assert.Equal(ActionFields, Names(dispatched.Body));
        var item = await api.QueryAsync(db => db.InventoryItems.AsNoTracking().SingleAsync(row => db.OrderItems.Any(line => line.OrderId == order && line.ProductId == row.ProductId)));
        Assert.Equal((999, 0), (item.OnHandQuantity, item.ReservedQuantity));

        var before = await api.CaptureAsync();
        var repeated = await SendAsync(HttpMethod.Post, $"{url}/dispatch", token, key: "d", ifMatch: "\"o4\"");
        Assert.Equal((HttpStatusCode.OK, dispatched.ETag, dispatched.Body.GetRawText()), (repeated.Status, repeated.ETag, repeated.Body.GetRawText()));
        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after the repetition");
        var second = await SendAsync(HttpMethod.Post, $"{url}/dispatch", token, key: "d-2", ifMatch: "\"o5\"");
        AssertOrderProblem(second, HttpStatusCode.Conflict, "order_state_conflict");
        AssertOrderProblem(await SendAsync(HttpMethod.Post, $"{url}/cancel", token, OutOfStock, "c", "\"o5\""), HttpStatusCode.Conflict, "order_state_conflict");
        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after the second dispatch", AuditOnly);
        Assert.Equal(AdminAuditOutcome.Denied, Assert.Single(await api.AuditAsync(second.CorrelationId)).Outcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deliver_CompletesADispatchedOrder_AndChangesNothingElse(bool byAdministrator)
    {
        var (_, admin) = await api.SignInAsync(RoleCodes.Admin);
        var (owner, partner) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (shop, order) = await SeedAsync(owner);
        var (url, token) = byAdministrator ? ($"{AdminOrders}/{order}", admin) : (PartnerUrl(shop, order), partner);
        var list = byAdministrator ? AdminOrders : $"{PartnerShops}/{shop}/orders";
        foreach (var (action, version) in new[] { ("confirm", "\"o1\""), ("start-processing", "\"o2\""), ("ready", "\"o3\"") })
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{url}/{action}", token, key: "k", ifMatch: version)).Status);
        AssertOrderProblem(await SendAsync(HttpMethod.Post, $"{url}/deliver", token, key: "e", ifMatch: "\"o4\""), HttpStatusCode.Conflict, "order_state_conflict");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{url}/dispatch", token, key: "d", ifMatch: "\"o4\"")).Status);

        AssertOrderProblem(await SendAsync(HttpMethod.Post, $"{url}/deliver", token, ifMatch: "\"o5\""), HttpStatusCode.BadRequest, "idempotency_key_invalid");
        AssertOrderProblem(await SendAsync(HttpMethod.Post, $"{url}/deliver", token, key: "v"), HttpStatusCode.PreconditionRequired, "precondition_required");
        AssertOrderProblem(await SendAsync(HttpMethod.Post, $"{url}/deliver", token, key: "v", ifMatch: "\"o4\""), HttpStatusCode.PreconditionFailed, "version_mismatch");
        var dispatched = await api.CaptureAsync();
        var delivered = await SendAsync(HttpMethod.Post, $"{url}/deliver", token, key: "v", ifMatch: "\"o5\"");
        AssertAction(delivered, "deliver", OrderStatus.OutForDelivery, OrderStatus.Delivered, changed: true, "o6");
        Assert.Equal(ActionFields, Names(delivered.Body));
        // Four tables and no others: above all no table of the stock.
        var before = await api.CaptureAsync();
        DatabaseState.AssertSame(dispatched, before, "after the delivery", ["orders", "order_status_history", "order_action_requests", .. AuditOnly]);

        var repeated = await SendAsync(HttpMethod.Post, $"{url}/deliver", token, key: "v", ifMatch: "\"o5\"");
        Assert.Equal((HttpStatusCode.OK, delivered.ETag, delivered.Body.GetRawText()), (repeated.Status, repeated.ETag, repeated.Body.GetRawText()));
        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after the repetition");
        AssertAction(await SendAsync(HttpMethod.Post, $"{url}/deliver", token, key: "v-2", ifMatch: "\"o5\""), "deliver", OrderStatus.Delivered, OrderStatus.Delivered, changed: false, "o6");
        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after another request", ["order_action_requests"]);
        AssertOrderProblem(await SendAsync(HttpMethod.Post, $"{url}/cancel", token, OutOfStock, "c", "\"o6\""), HttpStatusCode.Conflict, "order_state_conflict");

        // Details, list and counts, with the fields they had.
        var read = await SendAsync(HttpMethod.Get, url, token);
        Assert.Equal(OrderFields, Names(read.Body));
        Assert.Equal(("\"o6\"", (int)OrderStatus.Delivered), (read.ETag, read.Body.GetProperty("status").GetInt32()));
        var last = read.Body.GetProperty("history").EnumerateArray().Last();
        Assert.Equal((5, 6, byAdministrator ? "admin" : "partner"), (last.GetProperty("fromStatus").GetInt32(), last.GetProperty("toStatus").GetInt32(), last.GetProperty("actor").GetString()));
        var filter = $"search={read.Text("orderNumber")}";
        var row = Assert.Single((await SendAsync(HttpMethod.Get, $"{list}?{filter}&status=6", token)).Body.GetProperty("items").EnumerateArray());
        Assert.Equal((order, 6), (row.GetProperty("id").GetGuid(), row.GetProperty("status").GetInt32()));
        Assert.Equal(0, (await SendAsync(HttpMethod.Get, $"{list}?{filter}&status=5", token)).Body.GetProperty("totalCount").GetInt32());
        var counts = (await SendAsync(HttpMethod.Get, $"{list}/summary?{filter}", token)).Body.GetProperty("statuses").EnumerateArray().ToDictionary(e => e.GetProperty("status").GetInt32(), e => e.GetProperty("count").GetInt32());
        Assert.Equal((0, 1), (counts[5], counts[6]));
        Assert.Equal(1, (await api.AuditOfTargetAsync(order)).Count(e => e.Action == "order.deliver" && e.Outcome == AdminAuditOutcome.Succeeded));
    }

    /// <summary>The shop changes hands while the order is on its way: only the new owner can complete it.</summary>
    [Fact]
    public async Task AFormerOwner_CannotDeliver_AndTheNewOwnerCan()
    {
        var (former, formerToken) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (next, nextToken) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (shop, order) = await SeedAsync(former);
        var url = PartnerUrl(shop, order);
        foreach (var (action, version) in new[] { ("confirm", "\"o1\""), ("start-processing", "\"o2\""), ("ready", "\"o3\""), ("dispatch", "\"o4\"") })
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{url}/{action}", formerToken, key: "k", ifMatch: version)).Status);
        await api.ExecuteAsync(db => db.PoojaShops.Where(row => row.Id == shop).ExecuteUpdateAsync(set => set.SetProperty(row => row.OwnerUserId, next)));

        var before = await api.CaptureAsync();
        var refused = await SendAsync(HttpMethod.Post, $"{url}/deliver", formerToken, key: "v", ifMatch: "\"o5\"");
        AssertOrderProblem(refused, HttpStatusCode.NotFound, "shop_not_found");
        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after the former owner's attempt", AuditOnly);
        var audit = Assert.Single(await api.AuditAsync(refused.CorrelationId));
        Assert.Equal((AdminAuditOutcome.Denied, "shop_not_owned", former), (audit.Outcome, audit.Reason, audit.ActorUserId));
        AssertAction(await SendAsync(HttpMethod.Post, $"{url}/deliver", nextToken, key: "v", ifMatch: "\"o5\""), "deliver", OrderStatus.OutForDelivery, OrderStatus.Delivered, changed: true, "o6");
    }

    [Fact]
    public async Task ALateConfirmation_Answers409_AndTheOrderIsClosed()
    {
        var (owner, partner) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (shop, order) = await SeedAsync(owner, EntityVersion.Truncate(DateTimeOffset.UtcNow.AddSeconds(-1)));
        var late = await SendAsync(HttpMethod.Post, $"{PartnerUrl(shop, order)}/confirm", partner, key: "late", ifMatch: "\"o1\"");
        AssertOrderProblem(late, HttpStatusCode.Conflict, "order_expired");
        var read = await SendAsync(HttpMethod.Get, PartnerUrl(shop, order), partner);
        Assert.Equal(((int)OrderStatus.Cancelled, "\"o2\""), (read.Body.GetProperty("status").GetInt32(), read.ETag));
        var last = read.Body.GetProperty("history").EnumerateArray().Last();
        Assert.Equal(("system", "reservation_expired"), (last.GetProperty("actor").GetString(), last.GetProperty("reason").GetString()));
    }

    [Fact]
    public async Task InvalidRequests_AnswerProblemsWithACode_AndChangeNothing()
    {
        var (_, admin) = await api.SignInAsync(RoleCodes.Admin);
        var (owner, partner) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (shop, order) = await SeedAsync(owner);
        var before = await api.CaptureAsync();

        foreach (var (url, token) in new[] { ($"{AdminOrders}/{order}", admin), (PartnerUrl(shop, order), partner) })
        {
            foreach (var action in Actions)
            {
                var body = action == "cancel" ? OutOfStock : null;
                AssertOrderProblem(await SendAsync(HttpMethod.Post, $"{url}/{action}", token, body, key: "k"), (HttpStatusCode)428, "precondition_required");
                foreach (var key in new[] { null, "with space", "a,b", new string('k', 101) })
                    AssertOrderProblem(await SendAsync(HttpMethod.Post, $"{url}/{action}", token, body, key, "\"o1\""), HttpStatusCode.BadRequest, "idempotency_key_invalid");
            }
            foreach (var (body, field) in new[]
            {
                (null, "reason"), ("{}", "reason"), ("""{"reason":"bored"}""", "reason"), ("""{"reason":"other"}""", "note"),
                ($$"""{"reason":"other","note":"{{new string('n', 501)}}"}""", "note"),
                ("""{"reason":"out_of_stock","note":"Call +91 98765 43210"}""", "note"), ("""{"reason":"out_of_stock","note":"write to ravi@example.com"}""", "note"),
                ("""{"reason":"out_of_stock","note":"bell\u0007"}""", "note")
            })
            {
                var reply = await SendAsync(HttpMethod.Post, $"{url}/cancel", token, body, "k", "\"o1\"");
                AssertOrderProblem(reply, HttpStatusCode.BadRequest, "order_invalid");
                Assert.Equal([field], Names(reply.Body.GetProperty("errors")));
            }
            foreach (var malformed in new[] { "{ \"reason\": ", """{"reason":5}""" })
            {
                var reply = await SendAsync(HttpMethod.Post, $"{url}/cancel", token, malformed, "k", "\"o1\"");
                AssertOrderProblem(reply, HttpStatusCode.BadRequest, "order_invalid");
                // Our own message, never the parser's.
                Assert.All(reply.Body.GetProperty("errors").EnumerateObject(), e => Assert.Equal("This value has the wrong format.", e.Value[0].GetString()));
            }
        }
        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after invalid requests");

        AssertOrderProblem(await SendAsync(HttpMethod.Post, $"{AdminOrders}/{order}/confirm", admin, key: "k", ifMatch: "\"o7\""), HttpStatusCode.PreconditionFailed, "version_mismatch");
        AssertOrderProblem(await SendAsync(HttpMethod.Post, $"{AdminOrders}/{order}/ready", admin, key: "k", ifMatch: "\"o1\""), HttpStatusCode.Conflict, "order_state_conflict");
        AssertOrderProblem(await SendAsync(HttpMethod.Get, $"{AdminOrders}/{Guid.NewGuid()}", admin), HttpStatusCode.NotFound, "order_not_found");
        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after refused actions", AuditOnly);
    }

    [Fact]
    public async Task AnOwner_ReachesOnlyOrdersOfTheirOwnShop_AndEveryRefusedActionIsRecorded()
    {
        var (owner, partner) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (otherOwner, _) = await api.SeedUserAsync(true, RoleCodes.PoojaShop);
        var (ownShop, _) = await SeedAsync(owner);
        var (otherShop, otherOrder) = await SeedAsync(otherOwner);
        var (dharmaShop, dharmaOrder) = await SeedAsync(null);
        var before = await api.CaptureAsync();

        foreach (var (shop, order, code) in new[]
        {
            (otherShop, otherOrder, "shop_not_found"), (dharmaShop, dharmaOrder, "shop_not_found"),
            (ownShop, otherOrder, "order_not_found"), (ownShop, dharmaOrder, "order_not_found")
        })
        {
            var read = await SendAsync(HttpMethod.Get, PartnerUrl(shop, order), partner);
            AssertOrderProblem(read, HttpStatusCode.NotFound, code);
            Assert.Empty(await api.AuditAsync(read.CorrelationId));
            foreach (var action in Actions)
            {
                var reply = await SendAsync(HttpMethod.Post, $"{PartnerUrl(shop, order)}/{action}", partner, action == "cancel" ? OutOfStock : null, "k", "\"o1\"");
                AssertOrderProblem(reply, HttpStatusCode.NotFound, code);
                var audit = Assert.Single(await api.AuditAsync(reply.CorrelationId));
                Assert.Equal((AdminAuditOutcome.Denied, "shop_not_owned", order.ToString(), owner), (audit.Outcome, audit.Reason, audit.TargetId, audit.ActorUserId));
            }
        }
        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after the cross-shop attempts", AuditOnly);
    }

    [Fact]
    public async Task EachRouteFamily_AcceptsOnlyItsOwnRole()
    {
        var (owner, partner) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (_, admin) = await api.SignInAsync(RoleCodes.Admin);
        var (customer, _) = await api.SeedUserAsync(true, RoleCodes.Customer);
        // A customer who claims the staff roles in the token: the roles are read from the database.
        var (forged, _) = await api.MintAsync(customer, [RoleCodes.Admin, RoleCodes.PoojaShop]);
        var (shop, order) = await SeedAsync(owner);
        var before = await api.CaptureAsync();

        foreach (var (url, token, status) in new[]
        {
            (PartnerUrl(shop, order), admin, HttpStatusCode.Forbidden), ($"{AdminOrders}/{order}", partner, HttpStatusCode.Forbidden),
            (PartnerUrl(shop, order), forged, HttpStatusCode.Forbidden), ($"{AdminOrders}/{order}", forged, HttpStatusCode.Forbidden),
            (PartnerUrl(shop, order), null, HttpStatusCode.Unauthorized), ($"{AdminOrders}/{order}", (string?)null, HttpStatusCode.Unauthorized)
        })
        {
            Assert.Equal(status, (await SendAsync(HttpMethod.Get, url, token)).Status);
            foreach (var action in Actions)
                Assert.Equal(status, (await SendAsync(HttpMethod.Post, $"{url}/{action}", token, action == "cancel" ? OutOfStock : null, "k", "\"o1\"")).Status);
        }
        foreach (var table in new[] { "orders", "order_status_history", "order_action_requests" })
            Assert.Equal(before.Tables[table], (await api.CaptureAsync()).Tables[table]);
    }

    /// <summary>B9: the two requests lock the same shop row, so either the confirmation is first or it sees the shop inactive.</summary>
    [Fact]
    public async Task ADeactivationRacingAConfirmation_LeavesOneConsistentOutcome()
    {
        var (_, admin) = await api.SignInAsync(RoleCodes.Admin);
        var (owner, partner) = await api.SignInAsync(RoleCodes.PoojaShop);
        for (var round = 0; round < 10; round++)
        {
            var (shop, order) = await SeedAsync(owner);
            var shopVersion = await api.ShopVersionAsync(shop);
            var deactivation = api.SendAsync(HttpMethod.Post, $"{Shops}/{shop}/deactivate", admin, new { reason = "owner_request" }, shopVersion);
            var confirmation = SendAsync(HttpMethod.Post, $"{PartnerUrl(shop, order)}/confirm", partner, key: "race", ifMatch: "\"o1\"");
            await Task.WhenAll(deactivation, confirmation);

            Assert.Equal(HttpStatusCode.OK, (await deactivation).Status);
            Assert.False((await api.ShopAsync(shop)).IsActive);
            var row = await api.QueryAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == order));
            var reply = await confirmation;
            if (reply.Status == HttpStatusCode.OK)
            {
                Assert.Equal((OrderStatus.Confirmed, 2L), (row.Status, row.Version));
            }
            else
            {
                AssertOrderProblem(reply, HttpStatusCode.Conflict, "shop_inactive");
                Assert.Equal((OrderStatus.Pending, 1L), (row.Status, row.Version));
            }
        }
    }

    private static string PartnerUrl(Guid shop, Guid order) => $"{PartnerShops}/{shop}/orders/{order}";

    private static string[] Names(JsonElement element) => element.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray();

    private static void AssertOrderProblem(ApiReply reply, HttpStatusCode status, string code)
    {
        AssertProblem(reply, status, code);
        Assert.Equal(ProblemTitle, reply.Text("title"));
    }

    private static void AssertAction(ApiReply reply, string action, OrderStatus from, OrderStatus to, bool changed, string version)
    {
        Assert.True(reply.Status == HttpStatusCode.OK, reply.ToString());
        Assert.Equal((action, (int)from, (int)to, changed, version, $"\"{version}\""),
            (reply.Text("action"), reply.Body.GetProperty("fromStatus").GetInt32(), reply.Body.GetProperty("status").GetInt32(),
             reply.Body.GetProperty("changed").GetBoolean(), reply.Text("version"), reply.ETag));
    }

    /// <summary>An active shop (Dharma's own when there is no owner) with one Pending order of a new customer, its one unit reserved.</summary>
    private async Task<(Guid Shop, Guid Order)> SeedAsync(Guid? owner, DateTimeOffset? deadline = null)
    {
        var shop = await api.SeedShopAsync(owner is null ? ShopOperatedBy.Dharma : ShopOperatedBy.Partner, owner, true, "Order shop");
        var (customer, _) = await api.SeedUserAsync(true, RoleCodes.Customer);
        var order = (await api.SeedTradeAsync(shop, customer)).OrderId;
        await api.ExecuteAsync(db => OrderStockSeed.HoldAsync(db, order, deadline));
        return (shop, order);
    }

    private async Task<ApiReply> SendAsync(HttpMethod method, string url, string? token, string? json = null, string? key = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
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
