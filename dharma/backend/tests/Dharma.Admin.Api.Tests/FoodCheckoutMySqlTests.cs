using System.Net;
using System.Text.Json;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.Extensions.DependencyInjection;
using static Dharma.Admin.Api.Tests.FoodCartMySqlTests;

namespace Dharma.Admin.Api.Tests;

using Customer = FoodCartMySqlTests.Customer;

/// <summary>
/// The checkout quote through the real customer API on MySQL (doc 33). Partners change terms and menus with the real services; what no service can bring about in a
/// test, such as an expired licence, is written with SQL. Only the clock of cart and checkout can be moved.
/// </summary>
public sealed class FoodCheckoutMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    private const string Url = "/api/v1/food/checkout";
    internal const string Pin = "411004";

    internal static Task<ApiReply> Quote(Customer customer, object body) => TwoHosts.RequestAsync(customer.Client, HttpMethod.Post, Url + "/quote", customer.Token, body);
    internal static Task<ApiReply> Deliver(Customer customer, Guid address) => Quote(customer, new { fulfilment = "delivery", addressId = address });
    internal static Task<ApiReply> Collect(Customer customer) => Quote(customer, new { fulfilment = "takeaway" });
    internal static Task<ApiReply> Confirm(Customer customer, Guid quote) => TwoHosts.RequestAsync(customer.Client, HttpMethod.Post, $"{Url}/quotes/{quote}/confirm", customer.Token);

    internal static async Task<Guid> AddressAsync(Customer customer, string pin = Pin) => Ok(await TwoHosts.RequestAsync(customer.Client, HttpMethod.Post, "/api/v1/addresses", customer.Token, AddressOf(pin))).GetProperty("id").GetGuid();

    internal static object AddressOf(string pin) => new
    {
        label = "Home", contactName = "Test Customer", contactPhone = "+919100000099", addressLine1 = "2 Test Lane", city = "Pune", state = "MH", postalCode = pin, country = "IN", isDefault = false
    };

    internal static Task<FoodOutletDetails> SetTermsAsync(FoodHost host, Place place, long minimum, long fee, string? instructions = null) => host.Outlets(async service =>
        await service.SetOrderTermsAsync(place.Owner.Actor, place.Outlet, minimum, fee, instructions, (await service.GetAsync(place.Owner, place.Outlet))!.ETag));

    internal static Task<FoodOutletDetails> ServeAsync(FoodHost host, Place place, params string[] pins) => host.Outlets(async service =>
        await service.SetDeliveryAreaAsync(place.Owner.Actor, place.Outlet, pins, (await service.GetAsync(place.Owner, place.Outlet))!.ETag));

    internal static string? Status(JsonElement quote) => quote.GetProperty("status").GetString();
    internal static Guid Id(JsonElement quote) => quote.GetProperty("quoteId").GetGuid();
    internal static long? Minor(JsonElement of, string name) => of.GetProperty(name) is { ValueKind: JsonValueKind.Number } value ? value.GetInt64() : null;
    private static string[] Texts(JsonElement quote, string name) => [.. quote.GetProperty(name).EnumerateArray().Select(text => text.GetString()!)];
    internal static (long? Items, long? Fee, long? Total) Sums(JsonElement quote) => (Minor(quote, "itemsMinor"), Minor(quote, "deliveryFeeMinor"), Minor(quote, "totalMinor"));

    /// <summary>Cannot be ordered, for exactly these reasons, and there is nothing that could be ordered.</summary>
    private static JsonElement Blocked(ApiReply reply, params string[] reasons)
    {
        var quote = Ok(reply);
        Assert.Equal(("blocked", JsonValueKind.Null, JsonValueKind.Null, JsonValueKind.Null), (Status(quote), quote.GetProperty("quoteId").ValueKind, quote.GetProperty("totalMinor").ValueKind, quote.GetProperty("expiresAt").ValueKind));
        Assert.Equal(reasons, Texts(quote, "blockers"));
        return quote;
    }

    /// <summary>An open outlet that delivers to <see cref="Pin"/>, and a customer with an address there.</summary>
    internal static async Task<(Place Place, Customer Customer, Guid Address)> ReadyAsync(FoodHost host, CartHost api, long minimum = 0, long fee = 3500)
    {
        var place = await OpenAsync(host);
        await SetTermsAsync(host, place, minimum, fee, "Ring at the back door");
        await ServeAsync(host, place, Pin, "411038");
        var customer = await SignInAsync(api);
        return (place, customer, await AddressAsync(customer));
    }

    [Fact]
    public async Task AQuoteForDelivery_IsItemised_AndMadeOfServerPricesOnly()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api, minimum: 60000);
        Ok(await customer.Add(place.ThaliOf("Full", 2, "Naan", "Curd")));
        var cart = Ok(await customer.Add(place.SamosaOf(3)));
        var now = new DateTimeOffset(2026, 12, 28, 7, 0, 0, TimeSpan.Zero);
        api.Clock.Now = now;
        await host.ExecuteAsync($"UPDATE `food_carts` SET `LastActivityAtUtc` = '2026-12-28 07:00' WHERE `CustomerId` = '{customer.Id}'");

        // Whatever a client claims about amounts is ignored.
        var quote = Ok(await Quote(customer, new { fulfilment = "delivery", addressId = address, totalMinor = 1, itemsMinor = 1, deliveryFeeMinor = 0, customerId = Guid.NewGuid(), outletId = Guid.NewGuid() }));
        Assert.Equal(("ready", "delivery", "INR", cart.GetProperty("version").GetInt64()), (Status(quote), quote.GetProperty("fulfilment").GetString(), quote.GetProperty("currency").GetString(), Minor(quote, "cartVersion")));
        Assert.Equal((64010L + 6000, 3500L, 73510L), Sums(quote));
        Assert.Equal((12010L, 60000L, null), (Minor(quote, "addOnsMinor"), Minor(quote, "minimumOrderMinor"), Minor(quote, "previousTotalMinor")));
        Assert.Equal(now.AddMinutes(10), quote.GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Equal((address, Pin), (quote.GetProperty("address").GetProperty("id").GetGuid(), quote.GetProperty("address").GetProperty("postalCode").GetString()));
        Assert.Equal(("Annapurna Kothrud", "restaurant", JsonValueKind.Null), (quote.GetProperty("outlet").GetProperty("name").GetString(), quote.GetProperty("outlet").GetProperty("kind").GetString(), quote.GetProperty("collection").ValueKind));
        var thali = quote.GetProperty("items")[0];
        Assert.Equal(("Thali", "Full", 26000L, 6005L, 32005L, 64010L), (thali.GetProperty("name").GetString(), thali.GetProperty("sizeName").GetString(), Minor(thali, "basePriceMinor"), Minor(thali, "addOnsMinor"),
            Minor(thali, "unitPriceMinor"), Minor(thali, "lineTotalMinor")));
        Assert.Equal([("Curd", 2005L), ("Naan", 4000L)], thali.GetProperty("addOns").EnumerateArray().Select(addOn => (addOn.GetProperty("name").GetString()!, Minor(addOn, "priceMinor")!.Value)));
        Assert.Empty(Texts(quote, "blockers"));
        Assert.Empty(Texts(quote, "warnings"));
        // No rate and no share of a tax is claimed.
        Assert.Equal(("included_in_prices", 0L, 0), (quote.GetProperty("taxes").GetProperty("mode").GetString(), Minor(quote.GetProperty("taxes"), "addedMinor"), quote.GetProperty("taxes").GetProperty("components").GetArrayLength()));

        // The row says the same, and there is no order and no change of the cart.
        Assert.Equal([Id(quote).ToString(), "70010", "3500", "0", "73510", "0"], (await host.RowsAsync("SELECT `QuoteId`, `ItemsMinor`, `DeliveryFeeMinor`, `AddedTaxMinor`, `TotalMinor`, `NeedsConfirmation` " +
            $"FROM `food_quotes` WHERE `CustomerId` = '{customer.Id}'")).Single());
        Assert.Equal(["0", "0"], (await host.RowsAsync("SELECT (SELECT COUNT(*) FROM `orders`), (SELECT COUNT(*) FROM `inventory_movements`)")).Single());
        Assert.Equal(Minor(cart, "version"), Minor(Ok(await customer.Get()), "version"));
        // Nothing to agree to: the same answer again.
        Assert.Equal(quote.GetRawText(), Ok(await Confirm(customer, Id(quote))).GetRawText());
    }

    [Fact]
    public async Task Takeaway_NeedsNoPin_HasNoFeeAndNoMinimum_AndSaysWhereToCollect()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api, minimum: 500000);
        await ServeAsync(host, place);
        Ok(await customer.Add(place.SamosaOf(1)));

        // An address that is sent along means nothing, not even a wrong one.
        foreach (var body in new object[] { new { fulfilment = "takeaway" }, new { fulfilment = "takeaway", addressId = address }, new { fulfilment = "takeaway", addressId = Guid.NewGuid() } })
        {
            var quote = Ok(await Quote(customer, body));
            Assert.Equal(("ready", (2000L, 0L, 2000L), 0L, JsonValueKind.Null), (Status(quote), Sums(quote), Minor(quote, "minimumOrderMinor"), quote.GetProperty("address").ValueKind));
            var collection = quote.GetProperty("collection");
            Assert.Equal(("1 Temple Road", "411038", "Ring at the back door"), (collection.GetProperty("address").GetProperty("line1").GetString(), collection.GetProperty("address").GetProperty("postalCode").GetString(),
                collection.GetProperty("instructions").GetString()));
        }
        // The street of a cloud kitchen is not shown before an order.
        await host.ExecuteAsync($"UPDATE `food_outlets` SET `Kind` = 'CloudKitchen', `CollectionInstructions` = NULL WHERE `Id` = '{place.Outlet}'");
        var kitchen = Ok(await Collect(customer));
        Assert.Equal(("ready", "cloud_kitchen", JsonValueKind.Null, JsonValueKind.Null), (Status(kitchen), kitchen.GetProperty("outlet").GetProperty("kind").GetString(),
            kitchen.GetProperty("collection").GetProperty("address").ValueKind, kitchen.GetProperty("collection").GetProperty("instructions").ValueKind));
        Assert.DoesNotContain("Temple Road", kitchen.GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>Everything that can stand in the way, one after the other. The quote that was made before never survives it, and afterwards a new one is possible.</summary>
    [Fact]
    public async Task WhatStandsInTheWay_BlocksANewQuote_AndEndsTheOldOne()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api, minimum: 20000);
        Ok(await customer.Add(place.ThaliOf("Full", 1, "Roti")));
        const string now = "UTC_TIMESTAMP(6)";
        string Item(string set) => $"UPDATE `food_menu_items` SET {set} WHERE `Id` = '{place.Thali.Item.Id}'";
        string Size(string set) => $"UPDATE `food_item_variants` SET {set} WHERE `Id` = '{place.Size("Full")}'";
        string AddOn(string set) => $"UPDATE `food_addons` SET {set} WHERE `Id` = '{place.AddOn("Roti")}'";
        string Bread(string set) => $"UPDATE `food_addon_groups` SET {set} WHERE `ItemId` = '{place.Thali.Item.Id}' AND `Name` = 'Bread'";
        string Outlet(string set) => $"UPDATE `food_outlets` SET {set} WHERE `Id` = '{place.Outlet}'";
        string Business(string status) => $"UPDATE `food_businesses` SET `Status` = '{status}' WHERE `OrganizationId` = '{place.Business}'";
        string Menu(string status) => $"UPDATE `food_menus` SET `Status` = '{status}' WHERE `OutletId` = '{place.Outlet}'";
        string HisAddress(string set) => $"UPDATE `customer_addresses` SET {set} WHERE `Id` = '{address}'";
        var closure = $"INSERT INTO `food_outlet_closures` (`Id`, `OutletId`, `StartsAtUtc`, `EndsAtUtc`, `CreatedAtUtc`) VALUES (UUID(), '{place.Outlet}', DATE_SUB({now}, INTERVAL 1 HOUR), DATE_ADD({now}, INTERVAL 1 HOUR), {now})";
        var hours = await host.RowsAsync($"SELECT `DayOfWeek` FROM `food_outlet_hours` WHERE `OutletId` = '{place.Outlet}'");
        Assert.Equal(7, hours.Count);

        foreach (var (change, undo, reasons, problem) in new (string, string, string[], string?)[]
                 {
                     // The outlet.
                     (Outlet("`Status` = 'Deactivated'"), Outlet("`Status` = 'Active'"), ["outlet_unavailable", "items_unavailable"], "dish_unavailable"),
                     (Business("Suspended"), Business("Approved"), ["outlet_unavailable", "items_unavailable"], "dish_unavailable"),
                     (Outlet("`FssaiExpiresOn` = DATE_SUB(UTC_DATE(), INTERVAL 2 DAY)"), Outlet("`FssaiExpiresOn` = '2040-12-31'"), ["outlet_unavailable", "items_unavailable"], "dish_unavailable"),
                     (Menu("Draft"), Menu("Published"), ["outlet_unavailable", "items_unavailable"], "dish_unavailable"),
                     (closure, $"DELETE FROM `food_outlet_closures` WHERE `OutletId` = '{place.Outlet}'", ["outlet_closed"], null),
                     // One minute a day, long ago today or still to come: never the minute of this test.
                     ($"UPDATE `food_outlet_hours` SET `OpensAt` = TIME(DATE_ADD({now}, INTERVAL 690 MINUTE)), `ClosesAt` = TIME(DATE_ADD({now}, INTERVAL 691 MINUTE)) WHERE `OutletId` = '{place.Outlet}'",
                         $"UPDATE `food_outlet_hours` SET `OpensAt` = '00:00', `ClosesAt` = '00:00' WHERE `OutletId` = '{place.Outlet}'", ["outlet_closed"], null),
                     (Outlet($"`PausedAtUtc` = {now}"), Outlet("`PausedAtUtc` = NULL"), ["outlet_not_taking_orders"], null),
                     (Outlet("`OffersDelivery` = 0"), Outlet("`OffersDelivery` = 1"), ["fulfilment_not_offered"], null),
                     // The address and its PIN code.
                     ($"DELETE FROM `food_outlet_service_areas` WHERE `OutletId` = '{place.Outlet}' AND `PostalCode` = '{Pin}'",
                         $"INSERT INTO `food_outlet_service_areas` (`OutletId`, `PostalCode`, `CreatedAtUtc`, `CreatedByUserId`) VALUES ('{place.Outlet}', '{Pin}', {now}, '{place.Owner.Actor.UserId}')", ["pin_not_served"], null),
                     (HisAddress("`PostalCode` = '560001'"), HisAddress($"`PostalCode` = '{Pin}'"), ["pin_not_served"], null),
                     (HisAddress("`PostalCode` = '4110'"), HisAddress($"`PostalCode` = '{Pin}'"), ["address_invalid"], null),
                     (HisAddress("`Country` = 'NP'"), HisAddress("`Country` = 'IN'"), ["address_invalid"], null),
                     // The dish, its size and its add-ons.
                     (Item($"`SoldOutAtUtc` = {now}"), Item("`SoldOutAtUtc` = NULL"), ["items_unavailable"], "dish_sold_out"),
                     (Item("`IsActive` = 0"), Item("`IsActive` = 1"), ["items_unavailable"], "dish_unavailable"),
                     (Item($"`DeletedAtUtc` = {now}"), Item("`DeletedAtUtc` = NULL"), ["items_unavailable"], "dish_unavailable"),
                     (Size($"`SoldOutAtUtc` = {now}"), Size("`SoldOutAtUtc` = NULL"), ["items_unavailable"], "size_sold_out"),
                     (Size($"`DeletedAtUtc` = {now}"), Size("`DeletedAtUtc` = NULL"), ["items_unavailable"], "size_unavailable"),
                     (AddOn($"`SoldOutAtUtc` = {now}"), AddOn("`SoldOutAtUtc` = NULL"), ["items_unavailable"], "add_on_sold_out"),
                     (AddOn($"`DeletedAtUtc` = {now}"), AddOn("`DeletedAtUtc` = NULL"), ["items_unavailable"], "add_on_unavailable"),
                     (Bread("`MinChoices` = 2, `MaxChoices` = 2"), Bread("`MinChoices` = 1, `MaxChoices` = 1"), ["items_unavailable"], "choices_invalid"),
                     // The amount.
                     (Outlet("`MinimumOrderMinor` = 26001"), Outlet("`MinimumOrderMinor` = 26000"), ["minimum_not_reached"], null),
                     // Several at once.
                     (Outlet($"`PausedAtUtc` = {now}, `MinimumOrderMinor` = 26001"), Outlet("`PausedAtUtc` = NULL, `MinimumOrderMinor` = 26000"), ["outlet_not_taking_orders", "minimum_not_reached"], null)
                 })
        {
            var good = Ok(await Deliver(customer, address));
            Assert.True(Status(good) == "ready", $"before {change}: {good}");
            await host.ExecuteAsync(change);
            var blocked = Blocked(await Deliver(customer, address), reasons);
            Assert.Equal(problem, blocked.GetProperty("items")[0].GetProperty("problem").GetString());
            // The last quote is still there, but nobody can use it: only what is true now counts.
            Refused(await Confirm(customer, Id(good)), HttpStatusCode.Conflict, "food_quote_changed");
            Assert.Equal(Id(good).ToString(), (await host.RowsAsync($"SELECT `QuoteId` FROM `food_quotes` WHERE `CustomerId` = '{customer.Id}'")).Single()[0]);
            await host.ExecuteAsync(undo);
        }

        // Without delivery, the customer can still collect, and the other way round.
        await host.ExecuteAsync(Outlet("`OffersDelivery` = 0"));
        Assert.Equal("ready", Status(Ok(await Collect(customer))));
        await host.ExecuteAsync(Outlet("`OffersDelivery` = 1, `OffersTakeaway` = 0"));
        Assert.Equal("ready", Status(Ok(await Deliver(customer, address))));
        var none = Blocked(await Collect(customer), "fulfilment_not_offered");
        Assert.Equal("Ring at the back door", none.GetProperty("collection").GetProperty("instructions").GetString());
    }

    [Fact]
    public async Task ARequestThatNamesNothingValid_IsRefused_AndStoresNothing()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        Refused(await Collect(customer), HttpStatusCode.Conflict, "food_cart_empty");
        Ok(await customer.Add(place.SamosaOf(1)));

        foreach (var way in new object?[] { null, "", "dine_in", "Delivery", "TAKEAWAY", "courier", "1" })
            Refused(await Quote(customer, new { fulfilment = way, addressId = address }), HttpStatusCode.UnprocessableEntity, "fulfilment_invalid");
        foreach (var body in new object[] { "{", "[]", "{\"fulfilment\":\"delivery\",\"addressId\":\"home\"}", "{\"fulfilment\":7}" }) Assert.Equal(HttpStatusCode.BadRequest, (await Quote(customer, body)).Status);
        Refused(await Quote(customer, new { fulfilment = "delivery" }), HttpStatusCode.UnprocessableEntity, "address_required");
        var unknown = await Deliver(customer, Guid.NewGuid());
        Refused(unknown, HttpStatusCode.NotFound, "address_not_found");
        // The address of somebody else looks as if there were none.
        var foreign = await Deliver(customer, await AddressAsync(await SignInAsync(api)));
        Assert.Equal((unknown.Status, unknown.Code, unknown.Text("detail")), (foreign.Status, foreign.Code, foreign.Text("detail")));
        Assert.Equal("0", (await host.RowsAsync($"SELECT COUNT(*) FROM `food_quotes` WHERE `CustomerId` = '{customer.Id}'")).Single()[0]);

        // Deleted or changed after the quote was made.
        var quote = Ok(await Deliver(customer, address));
        Ok(await TwoHosts.RequestAsync(customer.Client, HttpMethod.Put, $"/api/v1/addresses/{address}", customer.Token, AddressOf("411038")));
        Refused(await Confirm(customer, Id(quote)), HttpStatusCode.Conflict, "food_quote_changed");
        quote = Ok(await Deliver(customer, address));
        Assert.Equal(HttpStatusCode.NoContent, (await TwoHosts.RequestAsync(customer.Client, HttpMethod.Delete, $"/api/v1/addresses/{address}", customer.Token)).Status);
        Refused(await Confirm(customer, Id(quote)), HttpStatusCode.Conflict, "food_quote_changed");
        Refused(await Deliver(customer, address), HttpStatusCode.NotFound, "address_not_found");
    }

    [Fact]
    public async Task ANewPrice_MustBeConfirmed_AndTheConsentIsForExactlyThisQuote()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        Ok(await customer.Add(place.ThaliOf("Full", 1, "Naan")));
        Ok(await customer.Add(place.SamosaOf(2)));
        string Samosa(long price) => $"UPDATE `food_item_variants` SET `PriceMinor` = {price} WHERE `ItemId` = '{place.Samosa.Item.Id}'";
        string Naan(long price) => $"UPDATE `food_addons` SET `PriceMinor` = {price} WHERE `Id` = '{place.AddOn("Naan")}'";
        var first = Ok(await Deliver(customer, address));
        Assert.Equal(("ready", (34000L, 3500L, 37500L)), (Status(first), Sums(first)));

        // A dish is dearer. The old quote is over, and the new one names both amounts.
        await host.ExecuteAsync(Samosa(2500));
        Refused(await Confirm(customer, Id(first)), HttpStatusCode.Conflict, "food_quote_changed");
        var dearer = Ok(await Deliver(customer, address));
        Assert.Equal(("needs_confirmation", (35000L, 3500L, 38500L), 37500L), (Status(dearer), Sums(dearer), Minor(dearer, "previousTotalMinor")));
        Assert.Equal(["price_changed", "total_changed"], Texts(dearer, "warnings"));
        Assert.Equal((null, 2000L, 2500L), (Minor(dearer.GetProperty("items")[0], "previousUnitPriceMinor"), Minor(dearer.GetProperty("items")[1], "previousUnitPriceMinor"), Minor(dearer.GetProperty("items")[1], "unitPriceMinor")));
        // A second look is no consent, and it ends the first look.
        var again = Ok(await Deliver(customer, address));
        Assert.Equal(("needs_confirmation", 37500L), (Status(again), Minor(again, "previousTotalMinor")));
        Refused(await Confirm(customer, Id(dearer)), HttpStatusCode.NotFound, "food_quote_not_found");
        Refused(await Confirm(customer, Id(first)), HttpStatusCode.NotFound, "food_quote_not_found");

        var agreed = Ok(await Confirm(customer, Id(again)));
        Assert.Equal(("ready", Id(again), Sums(again), again.GetProperty("expiresAt").GetDateTimeOffset()), (Status(agreed), Id(agreed), Sums(agreed), agreed.GetProperty("expiresAt").GetDateTimeOffset()));
        Assert.Equal(agreed.GetRawText(), Ok(await Confirm(customer, Id(again))).GetRawText());
        // The same offer again keeps the consent.
        var same = Ok(await Deliver(customer, address));
        Assert.Equal(("ready", false), (Status(same), Id(same) == Id(agreed)));

        // An add-on is cheaper: again another offer, for which the consent does not count.
        await host.ExecuteAsync(Naan(3000));
        var cheaper = Ok(await Deliver(customer, address));
        Assert.Equal(("needs_confirmation", 37500L, 38500L), (Status(cheaper), Minor(cheaper, "totalMinor"), Minor(cheaper, "previousTotalMinor")));
        Ok(await Confirm(customer, Id(cheaper)));

        // Another fee is another total too, although no dish has changed since then.
        await SetTermsAsync(host, place, 0, 4000);
        Refused(await Confirm(customer, Id(cheaper)), HttpStatusCode.Conflict, "food_quote_changed");
        var fee = Ok(await Deliver(customer, address));
        Assert.Equal(("needs_confirmation", (34000L, 4000L, 38000L), 37500L), (Status(fee), Sums(fee), Minor(fee, "previousTotalMinor")));
    }

    /// <summary>The dish costs the same as in the cart, and only the fee is new.</summary>
    [Fact]
    public async Task AnotherFeeAlone_MustBeConfirmed_ButAnotherWayOrAnotherCartIsNoChangeOfPrice()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        Ok(await customer.Add(place.SamosaOf(2)));
        Assert.Equal("ready", Status(Ok(await Deliver(customer, address))));
        await SetTermsAsync(host, place, 0, 5000);
        var fee = Ok(await Deliver(customer, address));
        Assert.Equal(("needs_confirmation", 7500L, 9000L), (Status(fee), Minor(fee, "previousTotalMinor"), Minor(fee, "totalMinor")));
        Assert.Equal(["total_changed"], Texts(fee, "warnings"));
        // The customer has chosen these amounts, so nothing is a surprise.
        Assert.Equal(("ready", 4000L), (Status(Ok(await Collect(customer))), Minor(Ok(await Collect(customer)), "totalMinor")));
        Ok(await customer.Add(place.SamosaOf(1)));
        Assert.Equal(("ready", 6000L), (Status(Ok(await Collect(customer))), Minor(Ok(await Collect(customer)), "totalMinor")));
        // A name is part of the offer, but only another amount needs consent.
        var named = Ok(await Collect(customer));
        await host.ExecuteAsync($"UPDATE `food_menu_items` SET `Name` = 'Samosa Special' WHERE `Id` = '{place.Samosa.Item.Id}'");
        Refused(await Confirm(customer, Id(named)), HttpStatusCode.Conflict, "food_quote_changed");
        Assert.Equal(("ready", "Samosa Special"), (Status(Ok(await Collect(customer))), Ok(await Collect(customer)).GetProperty("items")[0].GetProperty("name").GetString()));
    }

    [Fact]
    public async Task AQuote_ExpiresAfterTenMinutes_OrWithItsCart()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        var start = new DateTimeOffset(2026, 12, 28, 7, 0, 0, TimeSpan.Zero);
        api.Clock.Now = start;
        Ok(await customer.Add(place.SamosaOf(1)));
        var quote = Ok(await Deliver(customer, address));
        api.Clock.Now = start.AddMinutes(10).AddTicks(-10);
        Assert.Equal(start.AddMinutes(10), Ok(await Confirm(customer, Id(quote))).GetProperty("expiresAt").GetDateTimeOffset());
        api.Clock.Now = start.AddMinutes(10);
        Refused(await Confirm(customer, Id(quote)), HttpStatusCode.Conflict, "food_quote_expired");

        // A quote does not extend the cart, so the last one ends with it.
        api.Clock.Now = start.AddMinutes(25);
        var last = Ok(await Deliver(customer, address));
        Assert.Equal(start.AddMinutes(30), last.GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Equal(start.AddMinutes(30), Ok(await customer.Get()).GetProperty("expiresAt").GetDateTimeOffset());
        api.Clock.Now = start.AddMinutes(30);
        Refused(await Confirm(customer, Id(last)), HttpStatusCode.Conflict, "food_quote_expired");
        var expired = await Deliver(customer, address);
        Refused(expired, HttpStatusCode.Conflict, "food_cart_expired");
        Assert.True(expired.Body.GetProperty("cart").GetProperty("isExpired").GetBoolean());
    }

    [Fact]
    public async Task AnyChangeOfTheCart_EndsTheQuote()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, _) = await ReadyAsync(host, api);
        var line = Ok(await customer.Add(place.SamosaOf(2))).GetProperty("items")[0].GetProperty("id").GetGuid();
        // Two and back to two: the same dishes, but the customer has changed the cart since then.
        var quote = Ok(await Collect(customer));
        Ok(await customer.Set(line, 3));
        Ok(await customer.Set(line, 2));
        Refused(await Confirm(customer, Id(quote)), HttpStatusCode.Conflict, "food_quote_changed");
        foreach (var change in new Func<Task<ApiReply>>[] { () => customer.Add(place.SamosaOf(1)), () => customer.Set(line, 1), () => customer.Clear() })
        {
            quote = Ok(await Collect(customer));
            Ok(await change());
            Refused(await Confirm(customer, Id(quote)), HttpStatusCode.Conflict, "food_quote_changed");
        }
        Refused(await Collect(customer), HttpStatusCode.Conflict, "food_cart_empty");
    }

    /// <summary>Requests of the same customer that really meet at the lock on the cart.</summary>
    [Fact]
    public async Task SimultaneousRequests_NeverSaveAQuoteForACartThatIsGone()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        var row = $"SELECT 1 FROM `food_carts` WHERE `CustomerId` = '{customer.Id}'";
        var line = Ok(await customer.Add(place.SamosaOf(1))).GetProperty("items")[0].GetProperty("id").GetGuid();

        // While the quote waits for the lock, another device has changed the cart: it must price the new cart.
        for (var round = 2; round < 8; round++)
        {
            ApiReply? quoted = null;
            await using (var holder = await host.ConnectAsync())
            {
                await using var transaction = await holder.BeginTransactionAsync();
                await ShopMigrationKit.ExecuteAsync(holder, transaction, row + " FOR UPDATE");
                var quoting = Task.Run(() => Deliver(customer, address));
                await host.WaitForWaitersAsync(1);
                await ShopMigrationKit.ExecuteAsync(holder, transaction, $"UPDATE `food_cart_items` SET `Quantity` = {round} WHERE `Id` = '{line}'");
                await ShopMigrationKit.ExecuteAsync(holder, transaction, $"UPDATE `food_carts` SET `Version` = `Version` + 1 WHERE `CustomerId` = '{customer.Id}'");
                await transaction.CommitAsync();
                quoted = await quoting;
            }
            var quote = Ok(quoted);
            Assert.Equal((round * 2000L + 3500, Minor(Ok(await customer.Get()), "version")), (Minor(quote, "totalMinor"), Minor(quote, "cartVersion")));
        }

        // Several quotes at once, also the very first ones: one row, and only its quote can be confirmed.
        for (var round = 0; round < 4; round++)
        {
            await host.ExecuteAsync($"DELETE FROM `food_quotes` WHERE `CustomerId` = '{customer.Id}'");
            var quotes = new ApiReply[3];
            await host.RaceAsync(row, [.. Enumerable.Range(0, 3).Select(index => (Func<Task>)(async () => quotes[index] = await Deliver(customer, address)))]);
            var ids = quotes.Select(reply => Id(Ok(reply))).ToArray();
            Assert.Equal(3, ids.Distinct().Count());
            var kept = Guid.Parse((await host.RowsAsync($"SELECT `QuoteId` FROM `food_quotes` WHERE `CustomerId` = '{customer.Id}'")).Single()[0]);
            foreach (var id in ids)
                if (id == kept) Ok(await Confirm(customer, id));
                else Refused(await Confirm(customer, id), HttpStatusCode.NotFound, "food_quote_not_found");
        }

        // Consent and a change of the cart at the same time: if the change came first, there is no consent.
        await host.ExecuteAsync($"UPDATE `food_item_variants` SET `PriceMinor` = 2500 WHERE `ItemId` = '{place.Samosa.Item.Id}'");
        var open = Ok(await Deliver(customer, address));
        Assert.Equal("needs_confirmation", Status(open));
        ApiReply? confirmed = null;
        await host.RaceAsync(row, async () => confirmed = await Confirm(customer, Id(open)), async () => Ok(await customer.Add(place.SamosaOf(1))));
        if (confirmed!.Status == HttpStatusCode.OK) Assert.Equal("ready", Status(confirmed.Body));
        else Refused(confirmed, HttpStatusCode.Conflict, "food_quote_changed");
        Refused(await Confirm(customer, Id(open)), HttpStatusCode.Conflict, "food_quote_changed");
    }

    [Fact]
    public async Task OnlyAnActiveSignedInCustomer_ReachesTheQuote()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, asha, address) = await ReadyAsync(host, api);
        var ravi = await SignInAsync(api);
        Ok(await asha.Add(place.SamosaOf(1)));
        Ok(await ravi.Add(place.SamosaOf(1)));
        var hers = Ok(await Deliver(asha, address));
        Refused(await Confirm(ravi, Id(hers)), HttpStatusCode.NotFound, "food_quote_not_found");
        Ok(await Collect(ravi));
        Refused(await Confirm(ravi, Id(hers)), HttpStatusCode.NotFound, "food_quote_not_found");
        Refused(await Deliver(ravi, address), HttpStatusCode.NotFound, "address_not_found");

        foreach (var token in new string?[] { null, "nonsense" })
        {
            var nobody = asha with { Token = token! };
            Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), ((await Collect(nobody)).Status, (await Confirm(nobody, Id(hers))).Status));
        }

        // Private answers are neither stored nor compressed.
        using var request = new HttpRequestMessage(HttpMethod.Post, Url + "/quote") { Content = System.Net.Http.Json.JsonContent.Create(new { fulfilment = "takeaway" }) };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", asha.Token);
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "br, gzip");
        using (var response = await asha.Client.SendAsync(request))
        {
            Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.Empty(response.Content.Headers.ContentEncoding);
        }

        // An account that was deactivated after the sign-in. The host refuses the token already.
        var current = Id(Ok(await Collect(asha)));
        await host.DeactivateAsync(asha.Id);
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), ((await Collect(asha)).Status, (await Confirm(asha, current)).Status));
        // The checkout does not rely on that. Without HTTP, its own check answers.
        await using var scope = api.Services.CreateAsyncScope();
        var checkout = scope.ServiceProvider.GetRequiredService<IFoodCheckoutService>();
        foreach (var call in new Func<Task>[] { () => checkout.QuoteAsync(asha.Id, new FoodQuoteRequest("takeaway", null)), () => checkout.ConfirmAsync(asha.Id, current) })
        {
            var refusal = await Assert.ThrowsAsync<FoodCartException>(call);
            Assert.Equal(("account_not_eligible", 403), (refusal.Code, refusal.Status));
        }
    }

    /// <summary>The boundary for a later tax model (doc 33 §5). The amounts are invented for this test and stand for no tax.</summary>
    [Fact]
    public async Task AnotherTaxModel_ReachesTheTotal_AndEndsQuotesOfTheOldOne()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        Ok(await customer.Add(place.SamosaOf(2)));
        var old = Ok(await Deliver(customer, address));
        api.Taxes = new InventedTax();
        Refused(await Confirm(customer, Id(old)), HttpStatusCode.Conflict, "food_quote_changed");
        var quote = Ok(await Deliver(customer, address));
        Assert.Equal(("needs_confirmation", (4000L, 3500L, 7577L), 7500L), (Status(quote), Sums(quote), Minor(quote, "previousTotalMinor")));
        Assert.Equal(("invented", 77L, "Test share"), (quote.GetProperty("taxes").GetProperty("mode").GetString(), Minor(quote.GetProperty("taxes"), "addedMinor"),
            quote.GetProperty("taxes").GetProperty("components")[0].GetProperty("name").GetString()));
        Assert.Equal(["77", "7577"], (await host.RowsAsync($"SELECT `AddedTaxMinor`, `TotalMinor` FROM `food_quotes` WHERE `CustomerId` = '{customer.Id}'")).Single());
    }

    internal sealed class InventedTax : IFoodTaxCalculator
    {
        public FoodTaxes Calculate(FoodTaxBase taxable) => new("invented", 77, [new FoodTaxComponent("Test share", 77, false)]);
    }

    /// <summary>A quote for food changes neither the cart nor the checkout of Pooja Samagri.</summary>
    [Fact]
    public async Task PoojaSamagri_IsNotTouched()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        await using var api = new CartHost(fixture.Database.Name);
        var (place, customer, address) = await ReadyAsync(host, api);
        const string state = "SELECT (SELECT COUNT(*) FROM `carts`), (SELECT COUNT(*) FROM `cart_items`), (SELECT COUNT(*) FROM `orders`), (SELECT COUNT(*) FROM `inventory_movements`)";
        var retail = Ok(await TwoHosts.RequestAsync(customer.Client, HttpMethod.Get, "/api/v1/cart", customer.Token)).GetRawText();
        var before = (await host.RowsAsync(state)).Single();
        Ok(await customer.Add(place.SamosaOf(2)));
        Ok(await Confirm(customer, Id(Ok(await Deliver(customer, address)))));
        Assert.Equal(before, (await host.RowsAsync(state)).Single());
        Assert.Equal(retail, Ok(await TwoHosts.RequestAsync(customer.Client, HttpMethod.Get, "/api/v1/cart", customer.Token)).GetRawText());
    }
}
