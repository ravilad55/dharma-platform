using System.Data.Common;
using System.Net;
using System.Text.Json;
using Dharma.Infrastructure.Persistence;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using static Dharma.Admin.Api.Tests.FoodCartMySqlTests;
using static Dharma.Admin.Api.Tests.FoodCheckoutMySqlTests;

namespace Dharma.Admin.Api.Tests;

using Customer = FoodCartMySqlTests.Customer;

/// <summary>
/// Food orders through the real customer API on MySQL (doc 34): what is saved, that it is saved once or not at all, and that nothing changes it afterwards.
/// </summary>
public sealed class FoodOrderMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    private const string Url = "/api/v1/food/orders";
    private const string AllRows = "SELECT (SELECT COUNT(*) FROM `food_orders`), (SELECT COUNT(*) FROM `food_order_contacts`), (SELECT COUNT(*) FROM `food_order_items`), " +
        "(SELECT COUNT(*) FROM `food_order_item_addons`), (SELECT COUNT(*) FROM `food_order_events`)";

    private static string NewKey() => Guid.NewGuid().ToString("N");
    private static Task<ApiReply> Send(Customer customer, object body, string? key) => TwoHosts.RequestAsync(customer.Client, HttpMethod.Post, Url, customer.Token, body, key);
    private static Task<ApiReply> Place(Customer customer, Guid quote, string? key = null, string method = "cod") => Send(customer, new { quoteId = quote, paymentMethod = method }, key ?? NewKey());
    private static Task<ApiReply> Find(Customer customer, Guid order) => TwoHosts.RequestAsync(customer.Client, HttpMethod.Get, $"{Url}/{order}", customer.Token);
    private static Guid OrderId(JsonElement order) => order.GetProperty("id").GetGuid();
    private static string CartRow(Customer customer) => $"SELECT 1 FROM `food_carts` WHERE `CustomerId` = '{customer.Id}'";

    private static JsonElement Created(ApiReply reply)
    {
        Assert.True(reply.Status == HttpStatusCode.Created, reply.ToString());
        return reply.Body;
    }

    private static async Task<string> OrdersOf(FoodHost host, Customer customer) => (await host.RowsAsync($"SELECT COUNT(*) FROM `food_orders` WHERE `CustomerId` = '{customer.Id}'")).Single()[0];

    /// <summary>Refused, and quote, cart and orders are as before.</summary>
    private static async Task RefusedAsync(FoodHost host, Customer customer, Func<Task<ApiReply>> request, HttpStatusCode status, string code)
    {
        var state = $"SELECT (SELECT CONCAT(`QuoteId`, IFNULL(`ConsumedAtUtc`, '-')) FROM `food_quotes` WHERE `CustomerId` = '{customer.Id}'), (SELECT CONCAT(`Version`, IFNULL(`OutletId`, '-')) FROM `food_carts` WHERE `CustomerId` = '{customer.Id}'), " +
            "(SELECT COUNT(*) FROM `food_cart_items`), (SELECT COUNT(*) FROM `food_orders`)";
        var before = (await host.RowsAsync(state)).Single();
        Refused(await request(), status, code);
        Assert.Equal(before, (await host.RowsAsync(state)).Single());
    }

    /// <summary>All columns of all rows of one order, in every table.</summary>
    private static async Task<string> SavedAsync(FoodHost host, Guid order)
    {
        var rows = new List<string[]>();
        foreach (var sql in new[]
                 {
                     $"SELECT * FROM `food_orders` WHERE `Id` = '{order}'", $"SELECT * FROM `food_order_contacts` WHERE `OrderId` = '{order}'", $"SELECT * FROM `food_order_items` WHERE `OrderId` = '{order}' ORDER BY `Position`",
                     $"SELECT a.* FROM `food_order_item_addons` a JOIN `food_order_items` i ON i.`Id` = a.`OrderItemId` WHERE i.`OrderId` = '{order}' ORDER BY a.`OrderItemId`, a.`AddOnId`", $"SELECT * FROM `food_order_events` WHERE `OrderId` = '{order}'"
                 })
            rows.AddRange(await host.RowsAsync(sql));
        return string.Join('\n', rows.Select(row => string.Join('|', row)));
    }

    [Fact]
    public async Task ADeliveryOrder_CopiesEverything_AndNoLaterChangeReachesIt()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        Ok(await customer.Add(place.ThaliOf("Full", 2, "Naan", "Curd")));
        Ok(await customer.Add(place.SamosaOf(3)));
        var quote = Ok(await Deliver(customer, address));
        var version = Minor(quote, "cartVersion")!.Value;

        // Whatever a client claims is ignored.
        var reply = await Send(customer, new
        {
            quoteId = Id(quote), paymentMethod = "cod", totalMinor = 1, itemsMinor = 1, deliveryFeeMinor = 0, taxMinor = 0, status = "delivered", paymentStatus = "paid", customerId = Guid.NewGuid(), outletId = Guid.NewGuid(),
            addressId = Guid.NewGuid(), items = Array.Empty<object>(), currency = "USD"
        }, NewKey());
        var order = Created(reply);
        var id = OrderId(order);
        Assert.Equal(Sums(quote), Sums(order));
        Assert.Equal((70010L, 12010L, 3500L, 73510L, "INR"), (Minor(order, "itemsMinor"), Minor(order, "addOnsMinor"), Minor(order, "deliveryFeeMinor"), Minor(order, "totalMinor"), order.GetProperty("currency").GetString()));
        Assert.Equal(("placed", "cod", "pending", "delivery"), (Status(order), order.GetProperty("paymentMethod").GetString(), order.GetProperty("paymentStatus").GetString(), order.GetProperty("fulfilment").GetString()));
        Assert.Matches("^FOOD-[0-9A-HJKMNP-TV-Z]{10}$", order.GetProperty("reference").GetString());
        Assert.Equal((place.Outlet, "Annapurna Kothrud", "restaurant"), (order.GetProperty("outlet").GetProperty("id").GetGuid(), order.GetProperty("outlet").GetProperty("name").GetString(), order.GetProperty("outlet").GetProperty("kind").GetString()));
        Assert.Equal(("Test Customer", "+919100000099"), (order.GetProperty("contact").GetProperty("name").GetString(), order.GetProperty("contact").GetProperty("phone").GetString()));
        Assert.Equal(("2 Test Lane", Pin, JsonValueKind.Null), (order.GetProperty("address").GetProperty("line1").GetString(), order.GetProperty("address").GetProperty("postalCode").GetString(), order.GetProperty("collection").ValueKind));
        // The same dishes and amounts as in the quote.
        foreach (var (ordered, quoted) in order.GetProperty("items").EnumerateArray().Zip(quote.GetProperty("items").EnumerateArray()))
            foreach (var name in new[] { "itemId", "name", "sizeName", "quantity", "basePriceMinor", "addOnsMinor", "unitPriceMinor", "lineTotalMinor" })
                Assert.Equal(quoted.GetProperty(name).GetRawText(), ordered.GetProperty(name).GetRawText());
        Assert.Equal([("Curd", "Extras", 2L, 2005L, 4010L), ("Naan", "Bread", 2L, 4000L, 8000L)], order.GetProperty("items")[0].GetProperty("addOns").EnumerateArray()
            .Select(addOn => (addOn.GetProperty("name").GetString()!, addOn.GetProperty("groupName").GetString()!, Minor(addOn, "quantity")!.Value, Minor(addOn, "priceMinor")!.Value, Minor(addOn, "totalMinor")!.Value)));

        // The rows.
        Assert.Equal([place.Business.ToString(), customer.Id.ToString(), Id(quote).ToString(), $"{version}", "Placed", "Cod", "Pending", "70010", "12010", "3500", "included_in_prices", "0", "73510", "1", "1", "1"],
            (await host.RowsAsync("SELECT `BusinessId`, `CustomerId`, `QuoteId`, `CartVersion`, `Status`, `PaymentMethod`, `PaymentStatus`, `ItemsMinor`, `AddOnsMinor`, `DeliveryFeeMinor`, `TaxMode`, `AddedTaxMinor`, `TotalMinor`, `Version`, " +
                $"`TaxComponents` IS NULL, `CollectionLine1` IS NULL AND `CollectionInstructions` IS NULL FROM `food_orders` WHERE `Id` = '{id}'")).Single());
        Assert.Equal([["1", "Thali", place.Size("Full").ToString(), "Full", "2"], ["2", "Samosa", place.Samosa.Item.Variants[0].Id.ToString(), "", "3"]],
            await host.RowsAsync($"SELECT `Position`, `ItemName`, `VariantId`, IFNULL(`SizeName`, ''), `Quantity` FROM `food_order_items` WHERE `OrderId` = '{id}' ORDER BY `Position`"));
        Assert.Equal(["1", "1", "Placed", "Customer", customer.Id.ToString(), reply.CorrelationId], (await host.RowsAsync(
            $"SELECT `Sequence`, `FromStatus` IS NULL, `ToStatus`, `ActorType`, `ActorUserId`, `CorrelationId` FROM `food_order_events` WHERE `OrderId` = '{id}'")).Single());

        // The quote is used, and the cart is empty and one version further.
        var cart = Ok(await customer.Get());
        Assert.Equal(("empty", 0, version + 1), (Status(cart), cart.GetProperty("items").GetArrayLength(), Minor(cart, "version")));
        Assert.Equal("1", (await host.RowsAsync($"SELECT q.`ConsumedAtUtc` = o.`CreatedAtUtc` FROM `food_quotes` q JOIN `food_orders` o ON o.`QuoteId` = q.`QuoteId` WHERE o.`Id` = '{id}'")).Single()[0]);
        Refused(await Confirm(customer, Id(quote)), HttpStatusCode.Conflict, "food_quote_used");
        Refused(await Collect(customer), HttpStatusCode.Conflict, "food_cart_empty");

        // Menu, outlet, terms, account and address change or go. The order does not.
        var (shown, saved) = (Ok(await Find(customer, id)).GetRawText(), await SavedAsync(host, id));
        Assert.Equal(order.GetRawText(), shown);
        await SetTermsAsync(host, place, 70000, 9900, "Somewhere else");
        var dish = await host.Menus(service => service.GetItemAsync(place.Owner, place.Outlet, place.Thali.Item.Id));
        await host.Menus(async service => { await service.DeleteItemAsync(place.Owner, place.Outlet, place.Thali.Item.Id, dish.ETag); return 0; });
        await host.ExecuteAsync($"UPDATE `food_item_variants` SET `PriceMinor` = 99900, `Name` = IF(`Name` IS NULL, NULL, CONCAT(`Name`, ' new'))");
        await host.ExecuteAsync("UPDATE `food_addons` SET `PriceMinor` = 88800, `Name` = CONCAT(`Name`, ' new')");
        await host.ExecuteAsync("UPDATE `food_addon_groups` SET `Name` = CONCAT(`Name`, ' new')");
        await host.ExecuteAsync("UPDATE `food_menu_items` SET `Name` = CONCAT(`Name`, ' new')");
        await host.ExecuteAsync($"UPDATE `food_outlets` SET `Name` = 'Renamed', `AddressLine1` = 'Moved', `Status` = 'Deactivated' WHERE `Id` = '{place.Outlet}'");
        await host.ExecuteAsync($"UPDATE `users` SET `DisplayName` = 'Somebody' WHERE `Id` = '{customer.Id}'");
        Ok(await TwoHosts.RequestAsync(customer.Client, HttpMethod.Put, $"/api/v1/addresses/{address}", customer.Token, AddressOf("411038")));
        Assert.Equal(HttpStatusCode.NoContent, (await TwoHosts.RequestAsync(customer.Client, HttpMethod.Delete, $"/api/v1/addresses/{address}", customer.Token)).Status);
        Assert.Equal((shown, saved), (Ok(await Find(customer, id)).GetRawText(), await SavedAsync(host, id)));
    }

    [Fact]
    public async Task Takeaway_SaysWhereToCollect_ButNeverTheStreetOfACloudKitchen()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        Ok(await customer.Add(place.SamosaOf(1)));
        // An address that is sent along with the quote means nothing.
        var order = Created(await Place(customer, Id(Ok(await Quote(customer, new { fulfilment = "takeaway", addressId = address })))));
        Assert.Equal(("takeaway", 0L, 2000L, JsonValueKind.Null), (order.GetProperty("fulfilment").GetString(), Minor(order, "deliveryFeeMinor"), Minor(order, "totalMinor"), order.GetProperty("address").ValueKind));
        Assert.Equal(("1 Temple Road", "Ring at the back door"), (order.GetProperty("collection").GetProperty("address").GetProperty("line1").GetString(), order.GetProperty("collection").GetProperty("instructions").GetString()));
        // The account of the customer: this one has no name.
        Assert.Equal((JsonValueKind.Null, customer.Phone), (order.GetProperty("contact").GetProperty("name").ValueKind, order.GetProperty("contact").GetProperty("phone").GetString()));

        await host.ExecuteAsync($"UPDATE `food_outlets` SET `Kind` = 'CloudKitchen' WHERE `Id` = '{place.Outlet}'");
        Ok(await customer.Add(place.SamosaOf(2)));
        var kitchen = Created(await Place(customer, Id(Ok(await Collect(customer)))));
        var id = OrderId(kitchen);
        foreach (var text in new[] { kitchen.GetRawText(), Ok(await Find(customer, id)).GetRawText(), await SavedAsync(host, id) }) Assert.DoesNotContain("Temple", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal((JsonValueKind.Null, "Ring at the back door"), (kitchen.GetProperty("collection").GetProperty("address").ValueKind, kitchen.GetProperty("collection").GetProperty("instructions").GetString()));
    }

    /// <summary>No payment is started, and nothing says that one was made.</summary>
    [Fact]
    public async Task AnOnlineOrder_WaitsForItsPayment()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        Ok(await customer.Add(place.SamosaOf(1)));
        var order = Created(await Place(customer, Id(Ok(await Deliver(customer, address))), method: "online"));
        Assert.Equal(("pending_payment", "online", "pending"), (Status(order), order.GetProperty("paymentMethod").GetString(), order.GetProperty("paymentStatus").GetString()));
        Assert.Equal(["PendingPayment", "Pending", "PendingPayment"], (await host.RowsAsync($"SELECT o.`Status`, o.`PaymentStatus`, e.`ToStatus` FROM `food_orders` o JOIN `food_order_events` e ON e.`OrderId` = o.`Id` WHERE o.`Id` = '{OrderId(order)}'")).Single());
        Assert.Equal("empty", Status(Ok(await customer.Get())));
        foreach (var claim in new[] { "\"paid\"", "\"captured\"", "\"success\"", "url", "eta", "prep" }) Assert.DoesNotContain(claim, order.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WhatIsNoValidRequest_IsRefused()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        Ok(await customer.Add(place.SamosaOf(1)));
        var quote = Id(Ok(await Deliver(customer, address)));
        await RefusedAsync(host, customer, () => Send(customer, new { quoteId = quote, paymentMethod = "cod" }, null), HttpStatusCode.UnprocessableEntity, "idempotency_key_invalid");
        foreach (var key in new[] { "a b", "a,b", new string('k', 251) })
            await RefusedAsync(host, customer, () => Place(customer, quote, key), HttpStatusCode.UnprocessableEntity, "idempotency_key_invalid");
        await RefusedAsync(host, customer, () => Send(customer, new { paymentMethod = "cod" }, NewKey()), HttpStatusCode.UnprocessableEntity, "quote_required");
        foreach (var method in new[] { null, "", "COD", "card", "paid" })
            await RefusedAsync(host, customer, () => Send(customer, new { quoteId = quote, paymentMethod = method }, NewKey()), HttpStatusCode.UnprocessableEntity, "payment_method_invalid");
        await RefusedAsync(host, customer, () => Place(customer, Guid.NewGuid()), HttpStatusCode.NotFound, "food_quote_not_found");
        foreach (var body in new object[] { "{", "[]", "{\"quoteId\":\"x\"}", "{\"paymentMethod\":7}" }) Assert.Equal(HttpStatusCode.BadRequest, (await Send(customer, body, NewKey())).Status);
        api.Ordering = new FoodOrdering(false);
        await RefusedAsync(host, customer, () => Place(customer, quote), HttpStatusCode.Forbidden, "food_orders_disabled");
        api.Ordering = null;
        // None of the refusals has spoiled the quote.
        Created(await Place(customer, quote));
    }

    /// <summary>The quote is a promise about exactly what it says. If anything of it is no longer true, the customer must see a new one.</summary>
    [Fact]
    public async Task AQuoteThatIsNoLongerTrue_GivesNoOrder()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api, minimum: 20000);
        Ok(await customer.Add(place.ThaliOf("Full", 1, "Roti")));
        const string now = "UTC_TIMESTAMP(6)";
        string Item(string set) => $"UPDATE `food_menu_items` SET {set} WHERE `Id` = '{place.Thali.Item.Id}'";
        string Size(string set) => $"UPDATE `food_item_variants` SET {set} WHERE `Id` = '{place.Size("Full")}'";
        string AddOn(string set) => $"UPDATE `food_addons` SET {set} WHERE `Id` = '{place.AddOn("Roti")}'";
        string Outlet(string set) => $"UPDATE `food_outlets` SET {set} WHERE `Id` = '{place.Outlet}'";
        string Business(string status) => $"UPDATE `food_businesses` SET `Status` = '{status}' WHERE `OrganizationId` = '{place.Business}'";
        string HisAddress(string set) => $"UPDATE `customer_addresses` SET {set} WHERE `Id` = '{address}'";
        foreach (var (change, undo) in new[]
                 {
                     (Size("`PriceMinor` = 26001"), Size("`PriceMinor` = 26000")), (AddOn("`PriceMinor` = 100"), AddOn("`PriceMinor` = 0")), (Item("`Name` = 'Thali Special'"), Item("`Name` = 'Thali'")),
                     (Item($"`SoldOutAtUtc` = {now}"), Item("`SoldOutAtUtc` = NULL")), (Size($"`SoldOutAtUtc` = {now}"), Size("`SoldOutAtUtc` = NULL")), (AddOn($"`SoldOutAtUtc` = {now}"), AddOn("`SoldOutAtUtc` = NULL")),
                     (Item($"`DeletedAtUtc` = {now}"), Item("`DeletedAtUtc` = NULL")), (Outlet($"`PausedAtUtc` = {now}"), Outlet("`PausedAtUtc` = NULL")),
                     (Outlet("`Status` = 'Deactivated'"), Outlet("`Status` = 'Active'")), (Business("Suspended"), Business("Approved")),
                     (Outlet("`FssaiExpiresOn` = DATE_SUB(UTC_DATE(), INTERVAL 2 DAY)"), Outlet("`FssaiExpiresOn` = '2040-12-31'")), (Outlet("`OffersDelivery` = 0"), Outlet("`OffersDelivery` = 1")),
                     (Outlet("`DeliveryFeeMinor` = 3400"), Outlet("`DeliveryFeeMinor` = 3500")), (Outlet("`MinimumOrderMinor` = 26001"), Outlet("`MinimumOrderMinor` = 20000")),
                     ($"DELETE FROM `food_outlet_service_areas` WHERE `OutletId` = '{place.Outlet}' AND `PostalCode` = '{Pin}'",
                         $"INSERT INTO `food_outlet_service_areas` (`OutletId`, `PostalCode`, `CreatedAtUtc`, `CreatedByUserId`) VALUES ('{place.Outlet}', '{Pin}', {now}, '{place.Owner.Actor.UserId}')"),
                     (HisAddress($"`AddressLine1` = 'Elsewhere', `UpdatedAtUtc` = {now}"), "DO 0"),
                     (HisAddress("`PostalCode` = '560001'"), HisAddress($"`PostalCode` = '{Pin}'"))
                 })
        {
            var good = Ok(await Deliver(customer, address));
            Assert.True(Status(good) == "ready", $"before {change}: {good}");
            await host.ExecuteAsync(change);
            await RefusedAsync(host, customer, () => Place(customer, Id(good)), HttpStatusCode.Conflict, "food_quote_changed");
            await host.ExecuteAsync(undo);
        }

        // Another version of the cart, although it says the same again.
        var quote = Ok(await Deliver(customer, address));
        var line = Ok(await customer.Get()).GetProperty("items")[0].GetProperty("id").GetGuid();
        Ok(await customer.Set(line, 2));
        Ok(await customer.Set(line, 1));
        await RefusedAsync(host, customer, () => Place(customer, Id(quote)), HttpStatusCode.Conflict, "food_quote_changed");
        // An older quote, and one without the consent to its new price.
        var newer = Ok(await Deliver(customer, address));
        await RefusedAsync(host, customer, () => Place(customer, Id(quote)), HttpStatusCode.NotFound, "food_quote_not_found");
        await host.ExecuteAsync(Size("`PriceMinor` = 27000"));
        var dearer = Ok(await Deliver(customer, address));
        await RefusedAsync(host, customer, () => Place(customer, Id(newer)), HttpStatusCode.NotFound, "food_quote_not_found");
        await RefusedAsync(host, customer, () => Place(customer, Id(dearer)), HttpStatusCode.Conflict, "food_quote_not_confirmed");
        Ok(await Confirm(customer, Id(dearer)));
        // The consent was to 27000, not to what comes after it.
        await host.ExecuteAsync(Size("`PriceMinor` = 28000"));
        await RefusedAsync(host, customer, () => Place(customer, Id(dearer)), HttpStatusCode.Conflict, "food_quote_changed");
        var last = Ok(await Deliver(customer, address));
        await RefusedAsync(host, customer, () => Place(customer, Id(last)), HttpStatusCode.Conflict, "food_quote_not_confirmed");
        Ok(await Confirm(customer, Id(last)));
        Assert.Equal(31500L, Minor(Created(await Place(customer, Id(last))), "totalMinor"));
    }

    [Fact]
    public async Task AQuote_IsGoodForTenMinutesAndForOneOrder()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        var start = new DateTimeOffset(2026, 12, 28, 7, 0, 0, TimeSpan.Zero);
        api.Clock.Now = start;
        Ok(await customer.Add(place.SamosaOf(1)));
        var expired = Id(Ok(await Deliver(customer, address)));
        api.Clock.Now = start.AddMinutes(10);
        await RefusedAsync(host, customer, () => Place(customer, expired), HttpStatusCode.Conflict, "food_quote_expired");
        var quote = Id(Ok(await Deliver(customer, address)));
        api.Clock.Now = start.AddMinutes(20).AddTicks(-10);
        var order = Created(await Place(customer, quote));
        Assert.Equal(start.AddMinutes(20).AddTicks(-10), order.GetProperty("createdAt").GetDateTimeOffset());
        await RefusedAsync(host, customer, () => Place(customer, quote), HttpStatusCode.Conflict, "food_quote_used");
        // Also with the same dishes in the cart again.
        Ok(await customer.Add(place.SamosaOf(1)));
        await RefusedAsync(host, customer, () => Place(customer, quote), HttpStatusCode.Conflict, "food_quote_used");
        // The next cart gives the next order.
        var next = Created(await Place(customer, Id(Ok(await Deliver(customer, address)))));
        Assert.NotEqual((OrderId(order), order.GetProperty("reference").GetString()), (OrderId(next), next.GetProperty("reference").GetString()));
        Assert.Equal("2", await OrdersOf(host, customer));
    }

    [Fact]
    public async Task ARepeatedRequest_FindsTheOrder_AndAKeyBelongsToOneCustomerAndOneRequest()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        Ok(await customer.Add(place.SamosaOf(1)));
        var quote = Id(Ok(await Deliver(customer, address)));
        var order = Created(await Place(customer, quote, "Key-1"));

        // On another host, without the outlet, with ordering switched off, and a year later: the key does not expire.
        await using (var other = new CartHost(fixture.Database.Name) { Ordering = new FoodOrdering(false) })
        {
            other.Clock.Now = DateTimeOffset.UtcNow.AddYears(1);
            await host.ExecuteAsync($"UPDATE `food_outlets` SET `Status` = 'Deactivated' WHERE `Id` = '{place.Outlet}'");
            Assert.Equal(order.GetRawText(), Created(await Place(await SignInAsync(other, customer.Phone), quote, "Key-1")).GetRawText());
            await host.ExecuteAsync($"UPDATE `food_outlets` SET `Status` = 'Active' WHERE `Id` = '{place.Outlet}'");
        }
        await RefusedAsync(host, customer, () => Place(customer, quote, "Key-1", "online"), HttpStatusCode.Conflict, "idempotency_conflict");
        Ok(await customer.Add(place.SamosaOf(2)));
        var second = Id(Ok(await Deliver(customer, address)));
        await RefusedAsync(host, customer, () => Place(customer, second, "Key-1"), HttpStatusCode.Conflict, "idempotency_conflict");
        // Another case is another key.
        Assert.NotEqual(OrderId(order), OrderId(Created(await Place(customer, second, "key-1"))));

        var ravi = await SignInAsync(api);
        Ok(await ravi.Add(place.SamosaOf(1)));
        Refused(await Place(ravi, quote, "Key-1"), HttpStatusCode.NotFound, "food_quote_not_found");
        Assert.NotEqual(OrderId(order), OrderId(Created(await Place(ravi, Id(Ok(await Collect(ravi))), "Key-1"))));
        Assert.Equal(("2", "1"), (await OrdersOf(host, customer), await OrdersOf(host, ravi)));
    }

    /// <summary>Requests that really meet at the lock on the cart.</summary>
    [Fact]
    public async Task SimultaneousRequests_PlaceOneOrder()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        for (var round = 1; round <= 3; round++)
        {
            // One request, sent four times.
            Ok(await customer.Add(place.SamosaOf(round)));
            var (quote, key, replies) = (Id(Ok(await Deliver(customer, address))), NewKey(), new ApiReply[4]);
            await host.RaceAsync(CartRow(customer), [.. Enumerable.Range(0, 4).Select(index => (Func<Task>)(async () => replies[index] = await Place(customer, quote, key)))]);
            Assert.Single(replies.Select(reply => Created(reply).GetRawText()).Distinct());

            // Four requests for one quote.
            Ok(await customer.Add(place.SamosaOf(round)));
            quote = Id(Ok(await Deliver(customer, address)));
            await host.RaceAsync(CartRow(customer), [.. Enumerable.Range(0, 4).Select(index => (Func<Task>)(async () => replies[index] = await Place(customer, quote)))]);
            Created(Assert.Single(replies, reply => reply.Status == HttpStatusCode.Created));
            Assert.All(replies.Where(reply => reply.Status != HttpStatusCode.Created), reply => Refused(reply, HttpStatusCode.Conflict, "food_quote_used"));
            Assert.Equal($"{round * 2}", await OrdersOf(host, customer));
        }

        // An order and a change of the cart: whoever comes second finds the work of the first.
        Ok(await customer.Add(place.SamosaOf(1)));
        var last = Id(Ok(await Deliver(customer, address)));
        ApiReply? ordered = null, added = null;
        await host.RaceAsync(CartRow(customer), async () => ordered = await Place(customer, last), async () => added = await customer.Add(place.SamosaOf(1)));
        Ok(added!);
        var left = Ok(await customer.Get()).GetProperty("itemCount").GetInt32();
        if (ordered!.Status == HttpStatusCode.Created) Assert.Equal((1, "7"), (left, await OrdersOf(host, customer)));
        else
        {
            Refused(ordered, HttpStatusCode.Conflict, "food_quote_changed");
            Assert.Equal((2, "6"), (left, await OrdersOf(host, customer)));
        }
    }

    /// <summary>Somebody else holds the lock when the order arrives, and saves a change before the order gets on.</summary>
    [Fact]
    public async Task AChangeThatIsSavedWhileTheOrderWaits_Counts()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        Ok(await customer.Add(place.SamosaOf(1)));
        async Task<ApiReply> OrderWhileAsync(string locked, string change)
        {
            var quote = Id(Ok(await Deliver(customer, address)));
            await using var holder = await host.ConnectAsync();
            await using var transaction = await holder.BeginTransactionAsync();
            await ShopMigrationKit.ExecuteAsync(holder, transaction, locked + " FOR UPDATE");
            var ordering = Task.Run(() => Place(customer, quote));
            await host.WaitForWaitersAsync(1);
            await ShopMigrationKit.ExecuteAsync(holder, transaction, change);
            await transaction.CommitAsync();
            return await ordering;
        }
        var (outlet, business) = ($"SELECT 1 FROM `food_outlets` WHERE `Id` = '{place.Outlet}'", $"SELECT 1 FROM `food_businesses` WHERE `OrganizationId` = '{place.Business}'");
        // A new price: the partner's commands hold the outlet.
        Refused(await OrderWhileAsync(outlet, $"UPDATE `food_item_variants` SET `PriceMinor` = 2100 WHERE `ItemId` = '{place.Samosa.Item.Id}'"), HttpStatusCode.Conflict, "food_quote_changed");
        await host.ExecuteAsync($"UPDATE `food_item_variants` SET `PriceMinor` = 2000 WHERE `ItemId` = '{place.Samosa.Item.Id}'");
        await customer.Clear();
        Ok(await customer.Add(place.SamosaOf(1)));
        Refused(await OrderWhileAsync(outlet, $"UPDATE `food_outlets` SET `PausedAtUtc` = UTC_TIMESTAMP(6) WHERE `Id` = '{place.Outlet}'"), HttpStatusCode.Conflict, "food_quote_changed");
        await host.ExecuteAsync($"UPDATE `food_outlets` SET `PausedAtUtc` = NULL WHERE `Id` = '{place.Outlet}'");
        Refused(await OrderWhileAsync(business, $"UPDATE `food_businesses` SET `Status` = 'Suspended' WHERE `OrganizationId` = '{place.Business}'"), HttpStatusCode.Conflict, "food_quote_changed");
        await host.ExecuteAsync($"UPDATE `food_businesses` SET `Status` = 'Approved' WHERE `OrganizationId` = '{place.Business}'");
        // Nothing has changed: the order only waited.
        Created(await OrderWhileAsync(outlet, "DO 0"));
        // The account is deactivated after the host has accepted the token.
        Ok(await customer.Add(place.SamosaOf(1)));
        Refused(await OrderWhileAsync($"SELECT 1 FROM `users` WHERE `Id` = '{customer.Id}'", $"UPDATE `users` SET `IsActive` = 0 WHERE `Id` = '{customer.Id}'"), HttpStatusCode.Forbidden, "account_not_eligible");
        Assert.Equal("1", await OrdersOf(host, customer));
    }

    /// <summary>The last insert of the transaction fails, so everything before it must be undone.</summary>
    [Fact]
    public async Task AFailureInTheMiddle_LeavesNothingBehind()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        Ok(await customer.Add(place.ThaliOf("Full", 1, "Naan")));
        var (quote, key) = (Id(Ok(await Deliver(customer, address))), NewKey());
        var (rows, cart) = ((await host.RowsAsync(AllRows)).Single(), Ok(await customer.Get()).GetRawText());
        foreach (var table in new[] { "food_order_events", "food_order_item_addons", "food_order_contacts" })
        {
            await host.ExecuteAsync($"CREATE TRIGGER `test_failure` BEFORE INSERT ON `{table}` FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Invented failure'");
            try { Assert.Equal(HttpStatusCode.InternalServerError, (await Place(customer, quote, key)).Status); }
            finally { await host.ExecuteAsync("DROP TRIGGER `test_failure`"); }
            Assert.Equal(rows, (await host.RowsAsync(AllRows)).Single());
            Assert.Equal(cart, Ok(await customer.Get()).GetRawText());
            Assert.Equal("1", (await host.RowsAsync($"SELECT `ConsumedAtUtc` IS NULL FROM `food_quotes` WHERE `CustomerId` = '{customer.Id}'")).Single()[0]);
        }
        Created(await Place(customer, quote, key));
    }

    /// <summary>The connection breaks at the commit, once before and once after the database has saved. The customer cannot know which, and sends the same request again.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnconfirmedCommit_IsSolvedByTheSameRequestAgain(bool wasSaved)
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var broken = new BrokenCommit();
        await using var api = new CartHost(fixture.Database.Name) { Interceptor = broken };
        var (place, customer, address) = await ReadyAsync(host, api);
        Ok(await customer.Add(place.SamosaOf(1)));
        var (quote, key) = (Id(Ok(await Deliver(customer, address))), NewKey());
        broken.Once = async transaction =>
        {
            var connection = transaction.Connection!;
            if (wasSaved) await ShopMigrationKit.ExecuteAsync(connection, transaction, "COMMIT");
            await host.ExecuteAsync($"KILL {connection.ServerThread}");
        };
        Refused(await Place(customer, quote, key), HttpStatusCode.ServiceUnavailable, "food_order_outcome_unknown");
        Assert.Equal(wasSaved ? "1" : "0", await OrdersOf(host, customer));
        var order = Created(await Place(customer, quote, key));
        Assert.Equal("1", await OrdersOf(host, customer));
        Assert.Equal(order.GetRawText(), Ok(await Find(customer, OrderId(order))).GetRawText());
    }

    private sealed class BrokenCommit : DbTransactionInterceptor
    {
        public Func<MySqlTransaction, Task>? Once { get; set; }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Once is not { } act || transaction.IsolationLevel != System.Data.IsolationLevel.ReadCommitted) return result;
            Once = null;
            await act((MySqlTransaction)transaction);
            return result;
        }
    }

    [Fact]
    public async Task NobodyReachesTheOrderOrTheQuoteOfSomebodyElse()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, asha, address) = await ReadyAsync(host, api);
        var ravi = await SignInAsync(api);
        Ok(await asha.Add(place.SamosaOf(1)));
        Ok(await ravi.Add(place.SamosaOf(1)));
        var hers = Id(Ok(await Deliver(asha, address)));
        await RefusedAsync(host, asha, () => Place(ravi, hers), HttpStatusCode.NotFound, "food_quote_not_found");
        Ok(await Collect(ravi));
        await RefusedAsync(host, asha, () => Place(ravi, hers), HttpStatusCode.NotFound, "food_quote_not_found");
        var order = OrderId(Created(await Place(asha, hers)));

        var (foreign, unknown) = (await Find(ravi, order), await Find(ravi, Guid.NewGuid()));
        Refused(foreign, HttpStatusCode.NotFound, "food_order_not_found");
        Assert.Equal((unknown.Status, unknown.Code, unknown.Text("title")), (foreign.Status, foreign.Code, foreign.Text("title")));
        Assert.DoesNotContain("Test Lane", foreign.Body.GetRawText(), StringComparison.Ordinal);
        // The orders of Pooja Samagri do not know it either.
        Assert.Equal(HttpStatusCode.NotFound, (await TwoHosts.RequestAsync(asha.Client, HttpMethod.Get, $"/api/v1/orders/{order}", asha.Token)).Status);

        var user = new Dharma.Identity.Domain.User { Phone = new Dharma.Identity.Domain.PhoneNumber("+919100000000"), DisplayName = "Staff" };
        var session = new Dharma.Identity.Domain.Session { UserId = user.Id, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) };
        foreach (var token in new string?[] { null, "nonsense", AdminApiFactory.MintAccessToken(user, session, Dharma.Identity.Application.AuthPolicyOptions.AdminAudience, "ADMIN") })
        {
            var nobody = asha with { Token = token! };
            Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), ((await Place(nobody, hers)).Status, (await Find(nobody, order)).Status));
        }

        using (var request = new HttpRequestMessage(HttpMethod.Get, $"{Url}/{order}"))
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", asha.Token);
            request.Headers.TryAddWithoutValidation("Accept-Encoding", "br, gzip");
            using var response = await asha.Client.SendAsync(request);
            Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.Empty(response.Content.Headers.ContentEncoding);
        }
        // What only the server or the partner needs is not in the answer.
        foreach (var name in new[] { "businessId", "idempotencyKey", "quoteId", "variantId", "cartVersion", "customerId", "version" })
            Assert.DoesNotContain($"\"{name}\"", Ok(await Find(asha, order)).GetRawText(), StringComparison.OrdinalIgnoreCase);

        // A deactivated account: the host refuses the token already, and the order service checks for itself.
        Ok(await asha.Add(place.SamosaOf(1)));
        var current = Id(Ok(await Collect(asha)));
        await host.DeactivateAsync(asha.Id);
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), ((await Place(asha, current)).Status, (await Find(asha, order)).Status));
        await using var scope = api.Services.CreateAsyncScope();
        var orders = scope.ServiceProvider.GetRequiredService<IFoodOrderService>();
        var refusal = await Assert.ThrowsAsync<FoodCartException>(() => orders.PlaceAsync(asha.Id, new PlaceFoodOrder(current, "cod"), "k", "c"));
        Assert.Equal(("account_not_eligible", 403), (refusal.Code, refusal.Status));
        Assert.Equal("1", await OrdersOf(host, asha));
    }

    private static Task<ApiReply> List(Customer customer, string query = "") => TwoHosts.RequestAsync(customer.Client, HttpMethod.Get, Url + query, customer.Token);

    [Fact]
    public async Task TheList_HasOnlyTheCustomersOwnOrders_TheNewestFirst_InPages_AndNoPersonalData()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, asha, address) = await ReadyAsync(host, api);
        var ravi = await SignInAsync(api);
        var empty = Ok(await List(asha));
        Assert.Equal((0, 0L), (empty.GetProperty("items").GetArrayLength(), Minor(empty, "totalCount")));

        var placed = new List<JsonElement>();
        for (var units = 1; units <= 3; units++)
        {
            Ok(await asha.Add(place.SamosaOf(units)));
            Ok(await asha.Add(place.ThaliOf("Full", 2, "Naan")));
            placed.Add(Created(await Place(asha, Id(Ok(units == 2 ? await Collect(asha) : await Deliver(asha, address))), method: units == 3 ? "online" : "cod")));
        }
        Ok(await ravi.Add(place.SamosaOf(1)));
        var his = OrderId(Created(await Place(ravi, Id(Ok(await Collect(ravi))))));
        // Two orders of the same moment always come in the same order.
        await host.RowsAsync($"UPDATE `food_orders` SET `CreatedAtUtc` = '2026-01-01 10:00:00' WHERE `Id` IN ('{OrderId(placed[0])}', '{OrderId(placed[1])}')");

        var all = Ok(await List(asha));
        Assert.Equal((3L, 1L, 20L), (Minor(all, "totalCount"), Minor(all, "page"), Minor(all, "pageSize")));
        var items = all.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(OrderId(placed[2]), OrderId(items[0]));
        Assert.Equal(placed.Select(OrderId).Order(), items.Select(OrderId).Order());
        Assert.DoesNotContain(his, items.Select(OrderId));
        foreach (var item in items)
        {
            var order = Ok(await Find(asha, OrderId(item)));
            foreach (var name in new[] { "reference", "status", "paymentMethod", "paymentStatus", "paymentInReview", "createdAt", "currency", "fulfilment", "totalMinor" })
                Assert.Equal(order.GetProperty(name).GetRawText(), item.GetProperty(name).GetRawText());
            Assert.Equal(order.GetProperty("outlet").GetProperty("name").GetString(), item.GetProperty("outletName").GetString());
            Assert.Equal(order.GetProperty("items").EnumerateArray().Sum(line => line.GetProperty("quantity").GetInt32()), item.GetProperty("itemCount").GetInt32());
            Assert.Equal(["createdAt", "currency", "endReason", "fulfilment", "id", "itemCount", "outletName", "paymentInReview", "paymentMethod", "paymentStatus", "reference", "status", "totalMinor"],
                item.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));
        }

        var pages = new[] { Ok(await List(asha, "?page=1&pageSize=2")), Ok(await List(asha, "?page=2&pageSize=2")), Ok(await List(asha, "?page=3&pageSize=2")) };
        Assert.Equal(items.Select(OrderId), pages.SelectMany(page => page.GetProperty("items").EnumerateArray()).Select(OrderId));
        Assert.All(pages, page => Assert.Equal(3L, Minor(page, "totalCount")));
        Assert.Equal([his], Ok(await List(ravi)).GetProperty("items").EnumerateArray().Select(OrderId));
        // Nobody can ask for somebody else's list.
        Assert.Equal([his], Ok(await List(ravi, $"?customerId={asha.Id}")).GetProperty("items").EnumerateArray().Select(OrderId));
        foreach (var query in new[] { "?page=0", "?page=-1", "?pageSize=0", "?pageSize=51", "?page=2147483647&pageSize=50" }) Refused(await List(asha, query), HttpStatusCode.BadRequest, "food_order_page_invalid");
        Assert.Equal(HttpStatusCode.BadRequest, (await List(asha, "?page=two")).Status);
        foreach (var token in new string?[] { null, "nonsense" }) Assert.Equal(HttpStatusCode.Unauthorized, (await List(asha with { Token = token! })).Status);
    }

    /// <summary>The names of a tax come from the tax model, and are kept with the order.</summary>
    [Fact]
    public async Task TheTaxesOfTheQuote_AreKept()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name) { Taxes = new InventedTax() };
        var (place, customer, address) = await ReadyAsync(host, api);
        Ok(await customer.Add(place.SamosaOf(2)));
        var quote = Ok(await Deliver(customer, address));
        var order = Created(await Place(customer, Id(quote)));
        Assert.Equal((7577L, quote.GetProperty("taxes").GetRawText()), (Minor(order, "totalMinor"), order.GetProperty("taxes").GetRawText()));
        api.Taxes = null;
        Assert.Equal(order.GetRawText(), Ok(await Find(customer, OrderId(order))).GetRawText());
    }

    /// <summary>EF refuses to save a change of anything but the states and times of the order.</summary>
    [Fact]
    public async Task TheApplicationCannotSaveAChangeOfTheCopies()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        Ok(await customer.Add(place.SamosaOf(1)));
        var id = OrderId(Created(await Place(customer, Id(Ok(await Deliver(customer, address))))));
        var saved = await SavedAsync(host, id);
        // The payment moves the next two (doc 35 §4), and the outlet the last four (doc 38 §2). The time that the customer was given to pay stays as it was.
        string[] changeable = ["Status", "PaymentStatus", "Version", "UpdatedAtUtc", "NextPaymentCheckAtUtc", "PaymentNeedsReview", "ReceivedAtUtc", "AcceptBeforeUtc", "EndedAtUtc", "EndReason"];
        await using (var model = fixture.Database.CreateContext())
        {
            foreach (var property in model.Model.FindEntityType(typeof(FoodOrderRecord))!.GetProperties().Where(property => !property.IsPrimaryKey() && !changeable.Contains(property.Name)))
            {
                await using var db = fixture.Database.CreateContext();
                var entry = db.Entry(await db.FoodOrders.SingleAsync(order => order.Id == id));
                entry.Property(property.Name).IsModified = true;
                await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            }
        }
        Assert.Equal(saved, await SavedAsync(host, id));
    }

    /// <summary>An order for food changes neither the cart, the orders, the stock nor the payments of Pooja Samagri.</summary>
    [Fact]
    public async Task PoojaSamagri_IsNotTouched()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        var tables = (await host.RowsAsync("SELECT `TABLE_NAME` FROM information_schema.TABLES WHERE `TABLE_SCHEMA` = DATABASE() AND (`TABLE_NAME` LIKE 'cart%' OR `TABLE_NAME` LIKE 'order%' OR `TABLE_NAME` LIKE 'inventory%' OR `TABLE_NAME` LIKE 'payment%') ORDER BY 1"))
            .Select(row => row[0]).ToArray();
        Assert.Superset(new HashSet<string> { "carts", "cart_items", "orders", "order_items", "order_status_history", "order_idempotency_records", "inventory_movements", "inventory_reservations" }, tables.ToHashSet());
        var state = "SELECT " + string.Join(", ", tables.Select(table => $"(SELECT COUNT(*) FROM `{table}`)"));
        Task<ApiReply> Retail(string path) => TwoHosts.RequestAsync(customer.Client, HttpMethod.Get, path, customer.Token);
        var before = ((await host.RowsAsync(state)).Single(), Ok(await Retail("/api/v1/cart")).GetRawText(), Ok(await Retail("/api/v1/orders")).GetRawText());
        Ok(await customer.Add(place.SamosaOf(2)));
        Created(await Place(customer, Id(Ok(await Deliver(customer, address)))));
        Assert.Equal(before.Item1, (await host.RowsAsync(state)).Single());
        Assert.Equal((before.Item2, before.Item3), (Ok(await Retail("/api/v1/cart")).GetRawText(), Ok(await Retail("/api/v1/orders")).GetRawText()));
    }
}
