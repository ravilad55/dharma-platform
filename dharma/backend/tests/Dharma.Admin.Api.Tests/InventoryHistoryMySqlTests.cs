using System.Net;
using System.Text.Json;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Application;
using Dharma.Order.Domain;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The movement history with the movements of orders (28-stage-b-reservation-design.md §10.4, step B5) over HTTP, for administrators and shop
/// owners, on the isolated MySQL test server. The order movements come from the real order actions; only the reservation itself is seeded,
/// because checkout does not reserve yet. Covers what is shown by default, the filters, that no customer can be recognised in any answer,
/// the separation of shops, and stored values that this version does not know.
/// </summary>
public sealed class InventoryHistoryMySqlTests(AdminMySqlFactory factory, ITestOutputHelper output) : IClassFixture<AdminMySqlFactory>
{
    private const string AdminName = "Asha Administrator";
    private const string OwnerName = "Omkar Shopowner";
    private const string CustomerName = "Kavya Secretcustomer";
    private const string ContactName = "Ravindra Doorstep";
    private const string ContactPhone = "+919812345678";
    private const string AddressLine = "42 Hidden Lotus Lane";
    private static readonly string[] HistoryFields =
    [
        "actor", "actorName", "id", "note", "number", "occurredAtUtc", "onHandAfter", "onHandBefore", "onHandDelta", "orderId", "orderNumber", "reason", "referenceNumber",
        "reservedAfter", "reservedDelta", "type"
    ];
    private readonly ShopApiDriver api = new(factory, "+91931");

    private sealed record World(Guid Shop, Guid Product, Guid Admin, string AdminToken, Guid Owner, string OwnerToken, Guid Customer, string CustomerPhone,
        (Guid Id, string Number) CustomerCancelled, (Guid Id, string Number) Dispatched, (Guid Id, string Number) Expired, (Guid Id, string Number) StaffCancelled)
    {
        public string AdminUrl => $"/api/v1/admin/inventory/{Product}/movements";
        public string PartnerUrl => $"{ShopApiDriver.PartnerShops}/{Shop}/inventory/{Product}/movements";
        public (string Url, string Token)[] Scopes => [(AdminUrl, AdminToken), (PartnerUrl, OwnerToken)];
    }

    [Fact]
    public async Task Reservations_AreHiddenByDefault_AlsoFromTheTotal_AndDispatchesAreNot()
    {
        var world = await WorldAsync();
        foreach (var (url, token) in world.Scopes)
        {
            foreach (var query in new[] { "", "?includeReservations=false" })
            {
                var reply = await GetAsync(url + query, token);
                Assert.Equal((HttpStatusCode.OK, "6,2,1", 3), (reply.Status, Numbers(reply), Total(reply)));
                Assert.Equal(["dispatched", "receipt", "opening_stock"], Items(reply).Select(m => m.GetProperty("type").GetString()));
            }
            // Pages are cut after the hidden ones are left out: no short page, no overlap.
            Assert.Equal(("6,2", 3), await PageAsync($"{url}?pageSize=2&page=1", token));
            Assert.Equal(("1", 3), await PageAsync($"{url}?pageSize=2&page=2", token));
        }
    }

    [Fact]
    public async Task IncludeReservations_ShowsEveryMovement_WithItsOrder_NewestFirst_AndPagesWithoutOverlap()
    {
        var world = await WorldAsync();
        foreach (var (url, token) in world.Scopes)
        {
            var reply = await GetAsync($"{url}?includeReservations=true", token);
            Assert.Equal((HttpStatusCode.OK, "10,9,8,7,6,5,4,3,2,1", 10), (reply.Status, Numbers(reply), Total(reply)));
            var items = Items(reply).ToDictionary(m => m.GetProperty("number").GetInt32());
            Assert.All(items.Values, m => Assert.Equal(HistoryFields, m.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)));

            AssertMovement(items[10], "released", "order_cancelled", 0, -1, "admin", world.StaffCancelled);
            AssertMovement(items[9], "reserved", null, 0, 1, "customer", world.StaffCancelled);
            AssertMovement(items[8], "released", "reservation_expired", 0, -1, "system", world.Expired);
            AssertMovement(items[6], "dispatched", null, -1, -1, "partner", world.Dispatched);
            AssertMovement(items[4], "released", "order_cancelled", 0, -1, "customer", world.CustomerCancelled);
            AssertMovement(items[3], "reserved", null, 0, 1, "customer", world.CustomerCancelled);
            AssertMovement(items[2], "receipt", null, 5, 0, "admin", null);

            var paged = new List<string>();
            for (var page = 1; page <= 4; page++)
            {
                var (numbers, total) = await PageAsync($"{url}?includeReservations=true&pageSize=3&page={page}", token);
                Assert.Equal(10, total);
                paged.Add(numbers);
            }
            Assert.Equal(["10,9,8", "7,6,5", "4,3,2", "1"], paged);
        }
    }

    [Fact]
    public async Task TypeFilters_WorkForTheMovementsOfOrders_AndReservedOrReleasedNeedTheParameter()
    {
        var world = await WorldAsync();
        foreach (var (url, token) in world.Scopes)
        {
            Assert.Equal(("9,7,5,3", 4), await PageAsync($"{url}?includeReservations=true&type=reserved", token));
            Assert.Equal(("10,8,4", 3), await PageAsync($"{url}?includeReservations=true&type=released", token));
            Assert.Equal(("10,9,8,7,5,4,3", 7), await PageAsync($"{url}?includeReservations=true&type=RESERVED,released", token));
            Assert.Equal(("6", 1), await PageAsync($"{url}?type=dispatched", token));
            Assert.Equal(("6", 1), await PageAsync($"{url}?type=dispatched&includeReservations=true", token));
            Assert.Equal(("6,2", 2), await PageAsync($"{url}?type=dispatched&type=receipt", token));
            // The parameter allows reservations; it does not add them to another type.
            Assert.Equal(("2", 1), await PageAsync($"{url}?type=receipt&includeReservations=true", token));

            foreach (var query in new[] { "type=reserved", "type=released", "type=reserved&includeReservations=false", "type=receipt,released", "type=dispatched&type=Reserved" })
            {
                var refused = await GetAsync($"{url}?{query}", token);
                ShopApiDriver.AssertProblem(refused, HttpStatusCode.BadRequest, "inventory_query_invalid");
                Assert.Equal("The types reserved and released need includeReservations=true.", Assert.Single(refused.Body.GetProperty("errors").GetProperty("type").EnumerateArray()).GetString());
            }
            foreach (var query in new[] { "type=unknown", "type=customer_return&includeReservations=true", "includeReservations=maybe" })
                ShopApiDriver.AssertProblem(await GetAsync($"{url}?{query}", token), HttpStatusCode.BadRequest, "inventory_query_invalid");
        }
    }

    [Fact]
    public async Task NoAnswer_ContainsAnythingAboutACustomer_AndOnlyAdministratorsSeeTheNamesOfStaff()
    {
        var world = await WorldAsync();
        // The names are really there to be leaked.
        Assert.Equal(CustomerName, await api.QueryAsync(db => db.IdentityUsers.Where(user => user.Id == world.Customer).Select(user => user.DisplayName).SingleAsync()));
        Assert.Equal(5, await api.QueryAsync(db => db.InventoryMovements.CountAsync(m => m.ProductId == world.Product && m.ActorUserId == world.Customer)));
        Assert.Equal(4, await api.QueryAsync(db => db.OrderAddresses.CountAsync(address => address.ContactName == ContactName &&
            db.InventoryMovements.Any(m => m.ProductId == world.Product && m.OrderId == address.OrderId && m.Type == InventoryMovementType.Reserved))));

        foreach (var (url, token) in world.Scopes)
        {
            foreach (var query in new[] { "", "?includeReservations=true", "?includeReservations=true&type=reserved", "?includeReservations=true&type=released", "?type=dispatched", "?type=reserved" })
            {
                var text = (await GetAsync(url + query, token)).Body.GetRawText();
                foreach (var secret in new[] { CustomerName, "Kavya", ContactName, ContactPhone, ContactPhone[3..], AddressLine, world.CustomerPhone, world.CustomerPhone[3..], world.Customer.ToString() })
                    Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("customerId", text, StringComparison.OrdinalIgnoreCase);
            }
        }

        var asAdmin = Items(await GetAsync($"{world.AdminUrl}?includeReservations=true", world.AdminToken)).ToDictionary(m => m.GetProperty("number").GetInt32(), Actor);
        Assert.Equal(("partner", OwnerName), asAdmin[1]);
        Assert.Equal(("admin", AdminName), asAdmin[2]);
        Assert.Equal(("partner", OwnerName), asAdmin[6]);
        Assert.Equal(("admin", AdminName), asAdmin[10]);
        Assert.Equal(("system", null), asAdmin[8]);
        foreach (var number in new[] { 3, 4, 5, 7, 9 }) Assert.Equal(("customer", null), asAdmin[number]);
        Assert.All(Items(await GetAsync($"{world.PartnerUrl}?includeReservations=true", world.OwnerToken)), m => Assert.Null(Actor(m).Name));

        // Not only hidden by the service: the store does not read a customer's name either, also when names are asked for.
        await using var scope = factory.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<IInventoryReadStore>()
            .ListMovementsAsync(world.Product, InventoryMovementQuery.Create(includeReservations: true), includeActorNames: true);
        Assert.Equal([AdminName, null, null, null, OwnerName, null, null, null, AdminName, OwnerName], stored.Items.Select(m => m.ActorName));
    }

    [Fact]
    public async Task AnotherShopsHistory_CannotBeRead_WhateverTheRouteOrTheParametersSay()
    {
        var world = await WorldAsync();
        var (otherOwner, otherToken) = await api.SignInAsync(RoleCodes.PoojaShop);
        var otherShop = await api.SeedShopAsync(ShopOperatedBy.Partner, otherOwner, true, "Other shop");
        var (customer, _) = await api.SeedUserAsync(true, RoleCodes.Customer);
        var (customerToken, _) = await api.MintAsync(customer, [RoleCodes.Customer]);

        foreach (var query in new[] { "", "?includeReservations=true", "?includeReservations=true&type=reserved", $"?includeReservations=true&shopId={world.Shop}" })
        {
            ShopApiDriver.AssertProblem(await GetAsync(world.PartnerUrl + query, otherToken), HttpStatusCode.NotFound, "shop_not_found");
            ShopApiDriver.AssertProblem(await GetAsync($"{ShopApiDriver.PartnerShops}/{otherShop}/inventory/{world.Product}/movements{query}", otherToken), HttpStatusCode.NotFound, "product_not_found");
            Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(world.AdminUrl + query, world.OwnerToken)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(world.PartnerUrl + query, world.AdminToken)).Status);
            foreach (var url in new[] { world.AdminUrl, world.PartnerUrl })
            {
                Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(url + query, customerToken)).Status);
                Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(url + query, null)).Status);
            }
        }
    }

    [Fact]
    public async Task StoredValuesOfALaterVersion_AreShownAsUnknown_AndNever500()
    {
        var world = await WorldAsync();
        // A type and an actor type that do not exist yet, made by the customer of the orders.
        var id = Guid.NewGuid();
        await api.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
            $"INSERT INTO `inventory_movements` (`Id`, `ProductId`, `MovementNumber`, `ShopId`, `Type`, `ReasonCode`, `OnHandBefore`, `OnHandDelta`, `OnHandAfter`, `ReservedDelta`, `ReservedAfter`, `ActorType`, `ActorUserId`, `RequestKey`, `RequestLine`, `RequestFingerprint`, `CorrelationId`, `OccurredAtUtc`) VALUES ({id}, {world.Product}, 11, {world.Shop}, 'CustomerReturn', 'unopened_return', 54, 1, 55, 0, 0, 'Courier', {world.Customer}, 'future:1', 1, 'f', 'c', UTC_TIMESTAMP(6))"));

        foreach (var (url, token) in world.Scopes)
        {
            foreach (var (query, expected) in new[] { ("", "11,6,2,1"), ("?includeReservations=true", "11,10,9,8,7,6,5,4,3,2,1") })
            {
                var reply = await GetAsync(url + query, token);
                Assert.Equal((HttpStatusCode.OK, expected), (reply.Status, Numbers(reply)));
                var future = Items(reply)[0];
                Assert.Equal(("unknown", "unopened_return", 1), (future.GetProperty("type").GetString(), future.GetProperty("reason").GetString(), future.GetProperty("onHandDelta").GetInt32()));
                Assert.Equal(("unknown", null), Actor(future));
                Assert.DoesNotContain(CustomerName, reply.Body.GetRawText(), StringComparison.Ordinal);
            }
            // It is not taken for any type that does exist.
            foreach (var type in Enum.GetValues<InventoryMovementType>())
                Assert.DoesNotContain(Items(await GetAsync($"{url}?includeReservations=true&type={InventoryMovementTypeCodes.Of(type)}", token)), m => m.GetProperty("id").GetGuid() == id);
        }
    }

    [Fact]
    public async Task ReadingTheHistory_WritesNothing()
    {
        var world = await WorldAsync();
        var before = await api.CaptureAsync();
        foreach (var (url, token) in world.Scopes)
            foreach (var query in new[] { "", "?includeReservations=true", "?type=reserved" }) await GetAsync(url + query, token);
        DatabaseState.AssertSame(before, await api.CaptureAsync(), "after reading the history");
    }

    // ---- the world ----

    /// <summary>
    /// One product with ten movements: 1 opening stock (owner), 2 receipt (administrator), 3 and 4 reserved and cancelled by the customer,
    /// 5 and 6 reserved and dispatched by the owner, 7 and 8 reserved and expired, 9 and 10 reserved and cancelled by the administrator.
    /// The customer also has the role of a shop owner: what counts is in which role they acted.
    /// </summary>
    private async Task<World> WorldAsync()
    {
        var (admin, adminToken) = await api.SignInAsync(RoleCodes.Admin);
        var (owner, ownerToken) = await api.SignInAsync(RoleCodes.PoojaShop);
        var (customer, customerPhone) = await api.SeedUserAsync(true, RoleCodes.Customer, RoleCodes.PoojaShop);
        foreach (var (user, name) in new[] { (admin, AdminName), (owner, OwnerName), (customer, CustomerName) })
            await api.QueryAsync(db => db.IdentityUsers.Where(row => row.Id == user).ExecuteUpdateAsync(set => set.SetProperty(row => row.DisplayName, name)));
        var shop = await api.SeedShopAsync(ShopOperatedBy.Partner, owner, true, "History shop");
        var product = (await api.SeedTradeAsync(shop, (await api.SeedUserAsync(true, RoleCodes.Customer)).Id)).ProductId;

        await PostAsync($"{ShopApiDriver.PartnerShops}/{shop}/inventory/{product}/opening-stock", ownerToken, new { unit = "piece", quantity = 50 });
        await PostAsync($"/api/v1/admin/inventory/{product}/receipts", adminToken, new { quantity = 5, note = "Delivered by the supplier" });

        var cancelled = await OrderAsync(shop, product, customer);
        await using (var scope = factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IOrderActionService>().CancelByCustomerAsync(OrderActionAccess.Customer(new AuditActor(customer, Guid.NewGuid(), "customer-cancel")), cancelled.Id, "cancel");

        var dispatched = await OrderAsync(shop, product, customer);
        foreach (var (action, version) in new[] { ("confirm", "o1"), ("start-processing", "o2"), ("ready", "o3"), ("dispatch", "o4") })
            await PostAsync($"{ShopApiDriver.PartnerShops}/{shop}/orders/{dispatched.Id}/{action}", ownerToken, null, $"\"{version}\"");

        var expired = await OrderAsync(shop, product, customer, EntityVersion.Truncate(DateTimeOffset.UtcNow.AddSeconds(-1)));
        await PostAsync($"{ShopApiDriver.PartnerShops}/{shop}/orders/{expired.Id}/confirm", ownerToken, null, "\"o1\"", HttpStatusCode.Conflict);

        var staffCancelled = await OrderAsync(shop, product, customer);
        await PostAsync($"/api/v1/admin/orders/{staffCancelled.Id}/cancel", adminToken, new { reason = "address_not_served" }, "\"o1\"");
        return new World(shop, product, admin, adminToken, owner, ownerToken, customer, customerPhone, cancelled, dispatched, expired, staffCancelled);
    }

    private async Task<(Guid Id, string Number)> OrderAsync(Guid shop, Guid product, Guid customer, DateTimeOffset? deadline = null)
    {
        var id = Guid.NewGuid();
        var number = $"DH-{id.ToString("N")[..12].ToUpperInvariant()}";
        await api.ExecuteAsync(async db =>
        {
            var now = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddMinutes(-1));
            db.Orders.Add(new OrderRecord { Id = id, OrderNumber = number, CustomerId = customer, ShopId = shop, Status = OrderStatus.Pending, Currency = "INR", Subtotal = 149.50m, TotalAmount = 149.50m, CreatedAtUtc = now, UpdatedAtUtc = now });
            await db.SaveChangesAsync();
            db.OrderItems.Add(new OrderItemRecord { Id = Guid.NewGuid(), OrderId = id, ProductId = product, ProductNameSnapshot = "Diya", SkuSnapshot = "DIYA", Quantity = 1, UnitPrice = 149.50m, LineTotal = 149.50m, Currency = "INR" });
            db.OrderAddresses.Add(new OrderAddressRecord { Id = Guid.NewGuid(), OrderId = id, ContactName = ContactName, ContactPhone = ContactPhone, AddressLine1 = AddressLine, City = "Pune", State = "MH", PostalCode = "411001" });
            await db.SaveChangesAsync();
            await OrderStockSeed.HoldAsync(db, id, deadline);
        });
        return (id, number);
    }

    // ---- helpers ----

    private async Task PostAsync(string url, string token, object? body, string? ifMatch = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        request.Headers.Authorization = new("Bearer", token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        using var response = await api.Client.SendAsync(request);
        Assert.True(response.StatusCode == expected, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    /// <summary>Every request and answer goes to the test log, as evidence.</summary>
    private async Task<ApiReply> GetAsync(string url, string? token)
    {
        var reply = await api.SendAsync(HttpMethod.Get, url, token);
        output.WriteLine($"GET {url}\n  {(int)reply.Status} {(reply.Body.ValueKind == JsonValueKind.Undefined ? "(no body)" : reply.Body.GetRawText())}");
        return reply;
    }

    private async Task<(string Numbers, int Total)> PageAsync(string url, string token)
    {
        var reply = await GetAsync(url, token);
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        return (Numbers(reply), Total(reply));
    }

    private static JsonElement[] Items(ApiReply reply) => reply.Body.GetProperty("items").EnumerateArray().ToArray();

    private static string Numbers(ApiReply reply) => string.Join(",", Items(reply).Select(m => m.GetProperty("number").GetInt32()));

    private static int Total(ApiReply reply) => reply.Body.GetProperty("totalCount").GetInt32();

    private static (string? Type, string? Name) Actor(JsonElement movement) => (movement.GetProperty("actor").GetString(), movement.GetProperty("actorName").GetString());

    private static void AssertMovement(JsonElement movement, string type, string? reason, int onHandDelta, int reservedDelta, string actor, (Guid Id, string Number)? order)
    {
        Assert.Equal((type, reason, onHandDelta, reservedDelta, actor), (movement.GetProperty("type").GetString(), movement.GetProperty("reason").GetString(),
            movement.GetProperty("onHandDelta").GetInt32(), movement.GetProperty("reservedDelta").GetInt32(), movement.GetProperty("actor").GetString()));
        Assert.Equal((order?.Id.ToString(), order?.Number), (movement.GetProperty("orderId").GetString(), movement.GetProperty("orderNumber").GetString()));
    }
}
