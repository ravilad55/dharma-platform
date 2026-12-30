extern alias CustomerApi;
using System.Net;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Infrastructure;
using Dharma.Infrastructure.Persistence;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Dharma.Tests.Isolation;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The food cart through the real customer API on MySQL (doc 32). Partners change their menus with the real services; customers sign in with a one-time
/// password and send HTTP requests. Only the clock of the cart can be moved.
/// </summary>
public sealed class FoodCartMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    private const string Url = "/api/v1/food/cart";
    private const string Items = Url + "/items";
    // Two test runs at the same time share one Redis, which remembers every number that has just asked for a password.
    private static int phones = Random.Shared.Next(90_000_000);

    internal sealed record Customer(HttpClient Client, string Token, Guid Id, string Phone)
    {
        public Task<ApiReply> Get() => TwoHosts.RequestAsync(Client, HttpMethod.Get, Url, Token);
        public Task<ApiReply> Add(object body) => TwoHosts.RequestAsync(Client, HttpMethod.Post, Items, Token, body);
        public Task<ApiReply> Set(Guid line, int quantity) => TwoHosts.RequestAsync(Client, HttpMethod.Put, $"{Items}/{line}", Token, new { quantity });
        public Task<ApiReply> Remove(Guid line) => TwoHosts.RequestAsync(Client, HttpMethod.Delete, $"{Items}/{line}", Token);
        public Task<ApiReply> Clear() => TwoHosts.RequestAsync(Client, HttpMethod.Delete, Url, Token);
    }

    /// <summary>An open outlet with a published menu: a thali with two sizes and bread, and a samosa with one price.</summary>
    internal sealed record Place(Guid Business, Guid Outlet, FoodCaller Owner, FoodMenuItem Thali, FoodMenuItem Samosa)
    {
        public Guid Size(string name) => Thali.Item.Variants.Single(size => size.Name == name).Id;
        public Guid AddOn(string name) => Thali.Item.AddOnGroups.SelectMany(group => group.AddOns).Single(addOn => addOn.Name == name).Id;
        public object SamosaOf(int quantity, long? replaceVersion = null) => new { outletId = Outlet, itemId = Samosa.Item.Id, quantity, replaceVersion };
        public object ThaliOf(string size, int quantity, params string[] addOns) =>
            new { outletId = Outlet, itemId = Thali.Item.Id, sizeId = Size(size), addOnIds = addOns.Select(AddOn).ToArray(), quantity };
    }

    internal static async Task<Place> OpenAsync(FoodHost host)
    {
        var (business, member, outlet) = await host.OpenAsync();
        var owner = FoodHost.CallerOf(member.UserId);
        await host.Menus(service => service.CreateAsync(owner, outlet.Id));
        var category = await host.Menus(service => service.AddCategoryAsync(owner, outlet.Id, new FoodMenuCategoryInput("Main", null, true)));
        var thali = await host.Menus(service => service.AddItemAsync(owner, outlet.Id, new FoodMenuItemInput(category.Id, "Thali", null, true, true, null,
            [new(null, "Half", 15050), new(null, "Full", 26000)],
            [new(null, "Bread", 1, 1, [new(null, "Roti", 0), new(null, "Naan", 4000)]), new(null, "Extras", 0, 2, [new(null, "Curd", 2005), new(null, "Papad", 1000), new(null, "Pickle", 500)])])));
        var samosa = await host.Menus(service => service.AddItemAsync(owner, outlet.Id, new FoodMenuItemInput(category.Id, "Samosa", null, true, true, 2000, [], [])));
        await host.Menus(async service => await service.PublishAsync(owner, outlet.Id, (await service.GetAsync(owner, outlet.Id)).Head.ETag));
        // Before phase 4D every outlet took cash. Now each one decides, and these do.
        await host.Outlets(async service => await service.SetCashTermsAsync(owner.Actor, outlet.Id, true, null, (await service.GetAsync(owner, outlet.Id))!.ETag));
        return new Place(business.Business.Id, outlet.Id, owner, thali, samosa);
    }

    internal static async Task<Customer> SignInAsync(CartHost api, string? knownPhone = null)
    {
        var client = api.CreateClient();
        var (number, device) = (Interlocked.Increment(ref phones), Guid.NewGuid().ToString("N"));
        var phone = knownPhone ?? $"+9191{number:00000000}";
        var challenge = (await TwoHosts.RequestAsync(client, HttpMethod.Post, "/api/v1/auth/request-otp", null, new { phoneNumber = phone, deviceId = device })).Body.GetProperty("challengeId").GetGuid();
        Assert.True(api.Otp.TryGetOtp(phone, out var otp));
        var session = TwoHosts.AssertOk(await TwoHosts.RequestAsync(client, HttpMethod.Post, "/api/v1/auth/verify-otp", null, new { challengeId = challenge, phoneNumber = phone, otp, deviceId = device })).Body;
        return new Customer(client, session.GetProperty("accessToken").GetString()!, session.GetProperty("user").GetProperty("id").GetGuid(), phone);
    }

    internal static JsonElement Ok(ApiReply reply) => TwoHosts.AssertOk(reply).Body;

    internal static void Refused(ApiReply reply, HttpStatusCode status, string code) => ShopApiDriver.AssertProblem(reply, status, code);

    private static JsonElement Line(JsonElement cart, int index = 0) => cart.GetProperty("items")[index];
    private static Guid LineId(JsonElement cart, int index = 0) => Line(cart, index).GetProperty("id").GetGuid();
    private static long Version(JsonElement cart) => cart.GetProperty("version").GetInt64();
    private static string? Problem(JsonElement line) => line.GetProperty("problem").GetString();

    /// <summary>Everything but the version, which is compared separately.</summary>
    private static (string? Status, int Count, long Subtotal, bool Ready) Sum(JsonElement cart) =>
        (cart.GetProperty("status").GetString(), cart.GetProperty("itemCount").GetInt32(), cart.GetProperty("subtotalMinor").GetInt64(), cart.GetProperty("isReady").GetBoolean());

    [Fact]
    public async Task ACart_IsStoredWithServerPrices_AndSurvivesAnotherHost()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var place = await OpenAsync(host);
        await using var api = new CartHost(fixture.Database.Name);
        var customer = await SignInAsync(api);

        var empty = Ok(await customer.Get());
        Assert.Equal((("empty", 0, 0L, false), 0L, JsonValueKind.Null), (Sum(empty), Version(empty), empty.GetProperty("outlet").ValueKind));
        Assert.Equal(0, empty.GetProperty("items").GetArrayLength());

        // Whatever the client claims about names and prices is ignored.
        var first = Ok(await customer.Add(new
        {
            outletId = place.Outlet, itemId = place.Thali.Item.Id, sizeId = place.Size("Full"), addOnIds = new[] { place.AddOn("Naan"), place.AddOn("Curd") }, quantity = 2,
            unitPriceMinor = 1, priceMinor = 1, name = "Free lunch", subtotalMinor = 1, outletName = "Elsewhere", customerId = Guid.NewGuid()
        }));
        Assert.Equal(("active", 2, 64010L, true), Sum(first));
        var line = Line(first);
        Assert.Equal(("Thali", "Full", 32005L, 64010L, (string?)null), (line.GetProperty("name").GetString(), line.GetProperty("sizeName").GetString(), line.GetProperty("unitPriceMinor").GetInt64(),
            line.GetProperty("lineTotalMinor").GetInt64(), Problem(line)));
        Assert.Equal(["Curd", "Naan"], line.GetProperty("addOns").EnumerateArray().Select(addOn => addOn.GetProperty("name").GetString()));
        var outlet = first.GetProperty("outlet");
        Assert.Equal(("Annapurna Kothrud", true, "available", "pin_required"), (outlet.GetProperty("name").GetString(), outlet.GetProperty("isListed").GetBoolean(),
            outlet.GetProperty("takeaway").GetString(), outlet.GetProperty("delivery").GetString()));

        // The same choice in another order joins its line. Another choice gets its own.
        Ok(await customer.Add(place.ThaliOf("Full", 1, "Curd", "Naan")));
        Ok(await customer.Add(place.ThaliOf("Half", 1, "Roti")));
        var three = Ok(await customer.Add(place.SamosaOf(3)));
        Assert.Equal((("active", 7, 96015L + 15050 + 6000, true), 4L), (Sum(three), Version(three)));
        Assert.Equal([3, 1, 3], three.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("quantity").GetInt32()));
        // A single price is no size, and its internal id stays internal.
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (Line(three, 2).GetProperty("sizeId").ValueKind, Line(three, 2).GetProperty("sizeName").ValueKind));
        Assert.DoesNotContain(place.Samosa.Item.Variants[0].Id.ToString(), three.GetRawText(), StringComparison.OrdinalIgnoreCase);

        await using var other = new CartHost(fixture.Database.Name);
        var elsewhere = await SignInAsync(other, customer.Phone);
        Assert.Equal(customer.Id, elsewhere.Id);
        var again = Ok(await elsewhere.Get());
        Assert.Equal(three.GetRawText(), again.GetRawText());

        var fewer = Ok(await customer.Set(LineId(three), 1));
        Assert.Equal(("active", 5, 32005L + 15050 + 6000, true), Sum(fewer));
        var removed = Ok(await customer.Remove(LineId(three, 1)));
        Assert.Equal(("active", 4, 32005L + 6000, true), Sum(removed));
        var cleared = Ok(await customer.Clear());
        Assert.Equal((("empty", 0, 0L, false), 7L), (Sum(cleared), Version(cleared)));
        Assert.Equal(7L, Version(Ok(await customer.Clear())));
        Assert.Equal(["0", "0"], (await host.RowsAsync($"SELECT (SELECT COUNT(*) FROM `food_cart_items` i JOIN `food_carts` c ON c.`Id` = i.`CartId` WHERE c.`CustomerId` = '{customer.Id}'), " +
            $"(SELECT COUNT(*) FROM `food_carts` WHERE `CustomerId` = '{customer.Id}' AND `OutletId` IS NOT NULL)")).Single());
    }

    [Fact]
    public async Task WhatCannotBeOrdered_IsRefused_AndChangesNothing()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (place, other) = (await OpenAsync(host), await OpenAsync(host));
        await using var api = new CartHost(fixture.Database.Name);
        var customer = await SignInAsync(api);
        object Dish(object? size, object? addOns, int quantity = 1) => new { outletId = place.Outlet, itemId = place.Thali.Item.Id, sizeId = size, addOnIds = addOns, quantity };
        var (full, roti) = (place.Size("Full"), new[] { place.AddOn("Roti") });

        foreach (var quantity in new[] { 0, -1, 100, int.MaxValue }) Refused(await customer.Add(Dish(full, roti, quantity)), HttpStatusCode.UnprocessableEntity, "food_cart_quantity_invalid");
        Refused(await customer.Add(Dish(null, roti)), HttpStatusCode.UnprocessableEntity, "size_required");
        Refused(await customer.Add(Dish(other.Size("Full"), roti)), HttpStatusCode.UnprocessableEntity, "size_unavailable");
        Refused(await customer.Add(Dish(full, null)), HttpStatusCode.UnprocessableEntity, "choices_invalid");
        Refused(await customer.Add(Dish(full, new[] { place.AddOn("Roti"), place.AddOn("Naan") })), HttpStatusCode.UnprocessableEntity, "choices_invalid");
        Refused(await customer.Add(Dish(full, new[] { place.AddOn("Roti"), place.AddOn("Roti") })), HttpStatusCode.UnprocessableEntity, "choices_invalid");
        Refused(await customer.Add(Dish(full, Enumerable.Range(0, 301).Select(_ => Guid.NewGuid()))), HttpStatusCode.UnprocessableEntity, "choices_invalid");
        Refused(await customer.Add(Dish(full, new[] { place.AddOn("Roti"), other.AddOn("Curd") })), HttpStatusCode.UnprocessableEntity, "add_on_unavailable");
        Refused(await customer.Add(new { outletId = place.Outlet, itemId = Guid.NewGuid(), quantity = 1 }), HttpStatusCode.NotFound, "dish_unavailable");
        // The dish of another outlet, and an unknown outlet.
        Refused(await customer.Add(new { outletId = place.Outlet, itemId = other.Samosa.Item.Id, quantity = 1 }), HttpStatusCode.NotFound, "dish_unavailable");
        Refused(await customer.Add(new { outletId = Guid.NewGuid(), itemId = place.Samosa.Item.Id, quantity = 1 }), HttpStatusCode.NotFound, "outlet_not_found");
        foreach (var body in new object[] { "{", "{\"outletId\":\"x\"}", "{\"quantity\":\"one\"}", "{\"quantity\":1.5}", "[]" }) Assert.Equal(HttpStatusCode.BadRequest, (await customer.Add(body)).Status);

        async Task CaseAsync(string change, string undo, HttpStatusCode status, string code)
        {
            await host.ExecuteAsync(change);
            Refused(await customer.Add(Dish(full, roti)), status, code);
            await host.ExecuteAsync(undo);
        }
        const string now = "UTC_TIMESTAMP(6)";
        string Item(string set) => $"UPDATE `food_menu_items` SET {set} WHERE `Id` = '{place.Thali.Item.Id}'";
        string Variant(string set) => $"UPDATE `food_item_variants` SET {set} WHERE `Id` = '{full}'";
        string AddOn(string set) => $"UPDATE `food_addons` SET {set} WHERE `Id` = '{roti[0]}'";
        string Outlet(string set) => $"UPDATE `food_outlets` SET {set} WHERE `Id` = '{place.Outlet}'";
        string Menu(string status) => $"UPDATE `food_menus` SET `Status` = '{status}' WHERE `OutletId` = '{place.Outlet}'";
        string Category(int active) => $"UPDATE `food_menu_categories` SET `IsActive` = {active} WHERE `OutletId` = '{place.Outlet}'";
        string Business(string status) => $"UPDATE `food_businesses` SET `Status` = '{status}' WHERE `OrganizationId` = '{place.Business}'";
        await CaseAsync(Item("`IsActive` = 0"), Item("`IsActive` = 1"), HttpStatusCode.NotFound, "dish_unavailable");
        await CaseAsync(Item($"`DeletedAtUtc` = {now}"), Item("`DeletedAtUtc` = NULL"), HttpStatusCode.NotFound, "dish_unavailable");
        await CaseAsync(Item($"`SoldOutAtUtc` = {now}"), Item("`SoldOutAtUtc` = NULL"), HttpStatusCode.Conflict, "dish_sold_out");
        await CaseAsync(Variant($"`SoldOutAtUtc` = {now}"), Variant("`SoldOutAtUtc` = NULL"), HttpStatusCode.Conflict, "size_sold_out");
        await CaseAsync(Variant($"`DeletedAtUtc` = {now}"), Variant("`DeletedAtUtc` = NULL"), HttpStatusCode.UnprocessableEntity, "size_unavailable");
        await CaseAsync(AddOn($"`SoldOutAtUtc` = {now}"), AddOn("`SoldOutAtUtc` = NULL"), HttpStatusCode.Conflict, "add_on_sold_out");
        await CaseAsync(AddOn($"`DeletedAtUtc` = {now}"), AddOn("`DeletedAtUtc` = NULL"), HttpStatusCode.UnprocessableEntity, "add_on_unavailable");
        await CaseAsync(Menu("Draft"), Menu("Published"), HttpStatusCode.NotFound, "outlet_not_found");
        await CaseAsync(Category(0), Category(1), HttpStatusCode.NotFound, "outlet_not_found");
        await CaseAsync(Business("Suspended"), Business("Approved"), HttpStatusCode.NotFound, "outlet_not_found");
        await CaseAsync(Outlet("`Status` = 'Deactivated'"), Outlet("`Status` = 'Active'"), HttpStatusCode.NotFound, "outlet_not_found");
        await CaseAsync(Outlet("`FssaiExpiresOn` = DATE_SUB(UTC_DATE(), INTERVAL 2 DAY)"), Outlet("`FssaiExpiresOn` = '2040-12-31'"), HttpStatusCode.NotFound, "outlet_not_found");
        await CaseAsync(Outlet("`OffersDineIn` = 1, `OffersTakeaway` = 0, `OffersDelivery` = 0"), Outlet("`OffersDineIn` = 0, `OffersTakeaway` = 1, `OffersDelivery` = 1"), HttpStatusCode.Conflict, "outlet_not_orderable");
        await CaseAsync(Outlet($"`PausedAtUtc` = {now}"), Outlet("`PausedAtUtc` = NULL"), HttpStatusCode.Conflict, "outlet_not_taking_orders");
        await CaseAsync($"INSERT INTO `food_outlet_closures` (`Id`, `OutletId`, `StartsAtUtc`, `EndsAtUtc`, `CreatedAtUtc`) VALUES (UUID(), '{place.Outlet}', DATE_SUB({now}, INTERVAL 1 HOUR), DATE_ADD({now}, INTERVAL 1 HOUR), {now})",
            $"DELETE FROM `food_outlet_closures` WHERE `OutletId` = '{place.Outlet}'", HttpStatusCode.Conflict, "outlet_closed");

        Assert.Equal("0", (await host.RowsAsync($"SELECT COUNT(*) FROM `food_carts` WHERE `CustomerId` = '{customer.Id}'")).Single()[0]);
        Assert.Equal(("active", 1, 26000L, true), Sum(Ok(await customer.Add(Dish(full, roti)))));
    }

    [Fact]
    public async Task ADishOfAnotherOutlet_NeedsTheConsentToExactlyThisCart()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (first, second) = (await OpenAsync(host), await OpenAsync(host));
        await host.ExecuteAsync($"UPDATE `food_outlets` SET `Name` = 'Second Kitchen' WHERE `Id` = '{second.Outlet}'");
        await using var api = new CartHost(fixture.Database.Name);
        var customer = await SignInAsync(api);
        var before = Ok(await customer.Add(first.SamosaOf(2)));

        var conflict = await customer.Add(second.SamosaOf(1));
        Refused(conflict, HttpStatusCode.Conflict, "food_cart_outlet_conflict");
        var cart = conflict.Body.GetProperty("cart");
        Assert.Equal((1L, first.Outlet, "Annapurna Kothrud", 2, false), (Version(cart), cart.GetProperty("outletId").GetGuid(), cart.GetProperty("outletName").GetString(),
            cart.GetProperty("itemCount").GetInt32(), cart.GetProperty("isExpired").GetBoolean()));
        // Any other number is no consent, also one for a cart that has changed since then.
        foreach (var version in new long[] { 0, 2, -1 }) Refused(await customer.Add(second.SamosaOf(1, version)), HttpStatusCode.Conflict, "food_cart_outlet_conflict");
        Assert.Equal(before.GetRawText(), Ok(await customer.Get()).GetRawText());
        Ok(await customer.Add(first.SamosaOf(1)));
        var newer = await customer.Add(second.SamosaOf(1, 1));
        Refused(newer, HttpStatusCode.Conflict, "food_cart_outlet_conflict");
        Assert.Equal((2L, 3), (Version(newer.Body.GetProperty("cart")), newer.Body.GetProperty("cart").GetProperty("itemCount").GetInt32()));

        // Consent does not help a dish that cannot be ordered: the old cart stays.
        Refused(await customer.Add(new { outletId = second.Outlet, itemId = second.Thali.Item.Id, quantity = 1, replaceVersion = 2 }), HttpStatusCode.UnprocessableEntity, "size_required");
        Assert.Equal(3, Ok(await customer.Get()).GetProperty("itemCount").GetInt32());

        var replaced = Ok(await customer.Add(second.SamosaOf(1, 2)));
        Assert.Equal((("active", 1, 2000L, true), 3L, "Second Kitchen"), (Sum(replaced), Version(replaced), replaced.GetProperty("outlet").GetProperty("name").GetString()));
        // In the same outlet the number means nothing, so a repeated request cannot throw the cart away.
        Assert.Equal(2, Ok(await customer.Add(second.SamosaOf(1, 3))).GetProperty("itemCount").GetInt32());
        // An emptied cart belongs to no outlet.
        Ok(await customer.Remove(LineId(replaced)));
        Ok(await customer.Add(first.SamosaOf(1)));
        Assert.Equal("1", (await host.RowsAsync($"SELECT COUNT(*) FROM `food_carts` WHERE `CustomerId` = '{customer.Id}'")).Single()[0]);
    }

    [Fact]
    public async Task AnExpiredCart_IsShown_ButOnlyEmptiedOrReplaced()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var place = await OpenAsync(host);
        await using var api = new CartHost(fixture.Database.Name);
        var customer = await SignInAsync(api);
        var start = new DateTimeOffset(2026, 12, 28, 6, 0, 0, TimeSpan.Zero);
        api.Clock.Now = start;
        var cart = Ok(await customer.Add(place.SamosaOf(2)));
        Assert.Equal(start.AddMinutes(30), cart.GetProperty("expiresAt").GetDateTimeOffset());

        // A change extends the time. Looking does not.
        api.Clock.Now = start.AddMinutes(29);
        Assert.Equal(start.AddMinutes(30), Ok(await customer.Get()).GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Equal(start.AddMinutes(59), Ok(await customer.Set(LineId(cart), 3)).GetProperty("expiresAt").GetDateTimeOffset());
        api.Clock.Now = start.AddMinutes(59).AddTicks(-10);
        Assert.Equal(("active", 3, 6000L, true), Sum(Ok(await customer.Get())));

        api.Clock.Now = start.AddMinutes(59);
        var expired = Ok(await customer.Get());
        Assert.Equal((("expired", 3, 6000L, false), 2L), (Sum(expired), Version(expired)));
        foreach (var reply in new[] { await customer.Set(LineId(cart), 1), await customer.Remove(LineId(cart)), await customer.Add(place.SamosaOf(1)) })
        {
            Refused(reply, HttpStatusCode.Conflict, "food_cart_expired");
            Assert.True(reply.Body.GetProperty("cart").GetProperty("isExpired").GetBoolean());
        }
        Assert.Equal(expired.GetRawText(), Ok(await customer.Get()).GetRawText());

        // With consent, the same dish starts again and joins nothing.
        var fresh = Ok(await customer.Add(place.SamosaOf(1, 2)));
        Assert.Equal((("active", 1, 2000L, true), 3L), (Sum(fresh), Version(fresh)));
        api.Clock.Now = start.AddMinutes(200);
        Assert.Equal("empty", Ok(await customer.Clear()).GetProperty("status").GetString());
    }

    [Fact]
    public async Task TheCart_FollowsMenuAndOutlet_WithoutLosingAnything()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var place = await OpenAsync(host);
        await using var api = new CartHost(fixture.Database.Name);
        var customer = await SignInAsync(api);
        var cart = Ok(await customer.Add(place.ThaliOf("Full", 1, "Roti")));
        cart = Ok(await customer.Add(place.SamosaOf(2)));

        // The catalogue would show the old price for up to 30 seconds. The cart does not.
        await host.ExecuteAsync($"UPDATE `food_item_variants` SET `PriceMinor` = 2500 WHERE `ItemId` = '{place.Samosa.Item.Id}'");
        var dearer = Ok(await customer.Get());
        Assert.Equal(("active", 3, 31000L, true), Sum(dearer));
        Assert.Equal((2500L, 2000L), (Line(dearer, 1).GetProperty("unitPriceMinor").GetInt64(), Line(dearer, 1).GetProperty("previousUnitPriceMinor").GetInt64()));
        Assert.Equal(JsonValueKind.Null, Line(dearer).GetProperty("previousUnitPriceMinor").ValueKind);

        await host.Menus(service => service.SetAvailabilityAsync(place.Owner, place.Outlet, place.Thali.Item.Id, MenuPart.Item, place.Thali.Item.Id, true, place.Thali.AvailabilityETag));
        var soldOut = Ok(await customer.Get());
        Assert.Equal((("active", 3, 5000L, false), "dish_sold_out", JsonValueKind.Null), (Sum(soldOut), Problem(Line(soldOut)), Line(soldOut).GetProperty("lineTotalMinor").ValueKind));
        Refused(await customer.Set(LineId(cart), 2), HttpStatusCode.Conflict, "dish_sold_out");

        // A deleted dish keeps its name, so that the customer knows what to remove.
        var dish = await host.Menus(service => service.GetItemAsync(place.Owner, place.Outlet, place.Thali.Item.Id));
        await host.Menus(async service => { await service.DeleteItemAsync(place.Owner, place.Outlet, place.Thali.Item.Id, dish.ETag); return 0; });
        var gone = Ok(await customer.Get());
        Assert.Equal(("Thali", "Full", "dish_unavailable"), (Line(gone).GetProperty("name").GetString(), Line(gone).GetProperty("sizeName").GetString(), Problem(Line(gone))));

        // A closed outlet: fewer units and removals are possible, more units are not.
        await host.ExecuteAsync($"UPDATE `food_outlets` SET `PausedAtUtc` = UTC_TIMESTAMP(6) WHERE `Id` = '{place.Outlet}'");
        Refused(await customer.Set(LineId(cart, 1), 3), HttpStatusCode.Conflict, "outlet_not_taking_orders");
        Ok(await customer.Set(LineId(cart, 1), 1));
        Assert.Equal(("active", 1, 2500L, true), Sum(Ok(await customer.Remove(LineId(cart)))));

        await host.ExecuteAsync($"UPDATE `food_businesses` SET `Status` = 'Suspended' WHERE `OrganizationId` = '{place.Business}'");
        var hidden = Ok(await customer.Get());
        Assert.Equal((("active", 1, 0L, false), false, "Annapurna Kothrud", "not_taking_orders"), (Sum(hidden), hidden.GetProperty("outlet").GetProperty("isListed").GetBoolean(),
            hidden.GetProperty("outlet").GetProperty("name").GetString(), hidden.GetProperty("outlet").GetProperty("delivery").GetString()));
        Ok(await customer.Clear());
    }

    [Fact]
    public async Task Limits_HoldForALineAndForTheCart()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var place = await OpenAsync(host);
        var category = place.Samosa.Item.CategoryId;
        var dishes = new List<Guid>();
        for (var index = 0; index < 50; index++)
            dishes.Add((await host.Menus(service => service.AddItemAsync(place.Owner, place.Outlet, new FoodMenuItemInput(category, $"Dish {index}", null, true, true, 100, [], [])))).Item.Id);
        await using var api = new CartHost(fixture.Database.Name);
        var customer = await SignInAsync(api);
        object Dish(Guid id, int quantity = 1) => new { outletId = place.Outlet, itemId = id, quantity };
        Ok(await customer.Add(Dish(dishes[0], 60)));
        Refused(await customer.Add(Dish(dishes[0], 40)), HttpStatusCode.UnprocessableEntity, "food_cart_limit_reached");
        var full = Ok(await customer.Add(Dish(dishes[0], 39)));
        foreach (var quantity in new[] { 0, 100 }) Refused(await customer.Set(LineId(full), quantity), HttpStatusCode.UnprocessableEntity, "food_cart_quantity_invalid");
        foreach (var dish in dishes.Skip(1)) Ok(await customer.Add(Dish(dish)));
        Refused(await customer.Add(place.SamosaOf(1)), HttpStatusCode.UnprocessableEntity, "food_cart_limit_reached");
        var cart = Ok(await customer.Get());
        Assert.Equal((("active", 148, 14800L, true), 50), (Sum(cart), cart.GetProperty("items").GetArrayLength()));
        Assert.Equal(Enumerable.Range(0, 50).Select(index => $"Dish {index}"), cart.GetProperty("items").EnumerateArray().Select(line => line.GetProperty("name").GetString()));
    }

    /// <summary>Nobody reaches the cart of somebody else, and nobody learns whether a line exists.</summary>
    [Fact]
    public async Task OnlyTheSignedInCustomer_ReachesTheCart()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var place = await OpenAsync(host);
        await using var api = new CartHost(fixture.Database.Name);
        var (asha, ravi) = (await SignInAsync(api), await SignInAsync(api));
        var hers = Ok(await asha.Add(place.SamosaOf(2)));
        Ok(await ravi.Add(place.SamosaOf(1)));
        var (foreign, unknown) = (await ravi.Set(LineId(hers), 9), await ravi.Set(Guid.NewGuid(), 9));
        Refused(foreign, HttpStatusCode.NotFound, "food_cart_item_not_found");
        Assert.Equal((unknown.Status, unknown.Code, unknown.Text("detail")), (foreign.Status, foreign.Code, foreign.Text("detail")));
        Refused(await ravi.Remove(LineId(hers)), HttpStatusCode.NotFound, "food_cart_item_not_found");
        Ok(await ravi.Clear());
        Assert.Equal(hers.GetRawText(), Ok(await asha.Get()).GetRawText());

        var user = new Dharma.Identity.Domain.User { Phone = new Dharma.Identity.Domain.PhoneNumber("+919100000000"), DisplayName = "Staff" };
        var session = new Dharma.Identity.Domain.Session { UserId = user.Id, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) };
        var staff = AdminApiFactory.MintAccessToken(user, session, AuthPolicyOptions.AdminAudience, "ADMIN");
        foreach (var token in new string?[] { null, "nonsense", staff })
        {
            var nobody = asha with { Token = token! };
            foreach (var reply in new[] { await nobody.Get(), await nobody.Add(place.SamosaOf(1)), await nobody.Set(LineId(hers), 1), await nobody.Remove(LineId(hers)), await nobody.Clear() })
                Assert.Equal(HttpStatusCode.Unauthorized, reply.Status);
        }

        // Every endpoint of the cart, read from the running host.
        var endpoints = api.Services.GetServices<EndpointDataSource>().SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.Contains("food/cart", StringComparison.Ordinal))
            .Select(endpoint => $"{endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single()} {endpoint.RoutePattern.RawText} " +
                $"{string.Join(',', endpoint.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>().Select(data => data.Policy))}{(endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is null ? "" : " ANONYMOUS")}");
        Assert.Equal(["DELETE api/v1/food/cart CustomerOnly", "DELETE api/v1/food/cart/items/{lineId:guid} CustomerOnly", "GET api/v1/food/cart CustomerOnly", "POST api/v1/food/cart/items CustomerOnly",
            "PUT api/v1/food/cart/items/{lineId:guid} CustomerOnly"], endpoints.Order(StringComparer.Ordinal));

        // Private answers are neither stored nor compressed.
        using var request = new HttpRequestMessage(HttpMethod.Get, Url);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", asha.Token);
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "br, gzip");
        using var response = await asha.Client.SendAsync(request);
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.Empty(response.Content.Headers.ContentEncoding);
    }

    [Fact]
    public async Task SimultaneousChanges_LoseNothing_AndMakeOneCart()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (first, second) = (await OpenAsync(host), await OpenAsync(host));
        await using var api = new CartHost(fixture.Database.Name);

        // The very first dish, several times at once: there is no row to lock yet.
        for (var round = 0; round < 5; round++)
        {
            var newcomer = await SignInAsync(api);
            var replies = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(() => newcomer.Add(first.SamosaOf(1)))));
            var saved = replies.Count(reply => reply.Status == HttpStatusCode.OK);
            Assert.All(replies.Where(reply => reply.Status != HttpStatusCode.OK), reply => Refused(reply, HttpStatusCode.Conflict, "food_cart_busy"));
            var cart = Ok(await newcomer.Get());
            Assert.True(saved >= 1);
            Assert.Equal((saved, 1), (cart.GetProperty("itemCount").GetInt32(), cart.GetProperty("items").GetArrayLength()));
        }

        var customer = await SignInAsync(api);
        Ok(await customer.Add(first.SamosaOf(1)));
        var row = $"SELECT 1 FROM `food_carts` WHERE `CustomerId` = '{customer.Id}'";
        async Task Added(object body) => Ok(await customer.Add(body));
        await host.RaceAsync(row, () => Added(first.SamosaOf(1)), () => Added(first.SamosaOf(2)), () => Added(first.ThaliOf("Full", 1, "Roti")));
        var after = Ok(await customer.Get());
        Assert.Equal((5, 2, 4L), (after.GetProperty("itemCount").GetInt32(), after.GetProperty("items").GetArrayLength(), Version(after)));

        // The customer agrees to lose this cart, while another device adds to it. Whoever comes second finds another version or another outlet.
        var (replaced, joined) = (new ApiReply[1], new ApiReply[1]);
        await host.RaceAsync(row, async () => replaced[0] = await customer.Add(second.SamosaOf(1, 4)), async () => joined[0] = await customer.Add(first.SamosaOf(1)));
        Assert.Single(new[] { replaced[0], joined[0] }, reply => reply.Status == HttpStatusCode.OK);
        Refused(new[] { replaced[0], joined[0] }.Single(reply => reply.Status != HttpStatusCode.OK), HttpStatusCode.Conflict, "food_cart_outlet_conflict");
        Assert.Equal(replaced[0].Status == HttpStatusCode.OK ? 1 : 6, Ok(await customer.Get()).GetProperty("itemCount").GetInt32());
    }

    /// <summary>The two carts of one customer know nothing of each other.</summary>
    [Fact]
    public async Task TheCartOfPoojaSamagri_IsNotTouched()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var place = await OpenAsync(host);
        await using var api = new CartHost(fixture.Database.Name);
        var customer = await SignInAsync(api);
        Task<ApiReply> Retail(HttpMethod method) => TwoHosts.RequestAsync(customer.Client, method, "/api/v1/cart", customer.Token);
        var before = Ok(await Retail(HttpMethod.Get)).GetRawText();
        var food = Ok(await customer.Add(place.SamosaOf(2))).GetRawText();
        Assert.Equal(before, Ok(await Retail(HttpMethod.Get)).GetRawText());
        Ok(await Retail(HttpMethod.Delete));
        Assert.Equal(food, Ok(await customer.Get()).GetRawText());
        Assert.Equal(["0", "0", "0"], (await host.RowsAsync($"SELECT (SELECT COUNT(*) FROM `carts` WHERE `CustomerId` = '{customer.Id}'), (SELECT COUNT(*) FROM `orders`), (SELECT COUNT(*) FROM `inventory_movements`)")).Single());
    }

    /// <summary>The customer API as it is, on this database, with a clock for the cart and its checkout.</summary>
    internal sealed class CartHost(string database) : WebApplicationFactory<CustomerApi::Program>
    {
        public CapturingOtpProvider Otp { get; } = new();
        public FoodClock Clock { get; } = new();
        public IFoodTaxCalculator? Taxes { get; set; }
        public FoodOrdering? Ordering { get; set; }
        /// <summary>The only payment provider there is. Null: a server without one, like every real one today.</summary>
        public TestPaymentGateway? Gateway { get; init; } = new();
        /// <summary>The worker of payments runs every second, as it does by itself on a real server.</summary>
        public bool WithPaymentWorker { get; init; }
        /// <summary>The same for the worker of orders that nobody accepts (doc 38 §4). It uses the clock of the system.</summary>
        public bool WithOrderWorker { get; init; }
        /// <summary>Of the database context.</summary>
        public Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor? Interceptor { get; init; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            var (mySql, redis) = IsolatedTestInfrastructure.Resolve(database);
            builder.UseEnvironment("Test");
            builder.UseSetting("ConnectionStrings:Default", mySql);
            builder.UseSetting("Redis:ConnectionString", redis);
            if (WithPaymentWorker)
            {
                builder.UseSetting("FoodPayments:WorkerEnabled", "true");
                builder.UseSetting("FoodPayments:IntervalSeconds", "1");
            }
            if (WithOrderWorker)
            {
                builder.UseSetting("FoodOrders:WorkerEnabled", "true");
                builder.UseSetting("FoodOrders:IntervalSeconds", "1");
            }
            builder.ConfigureTestServices(services =>
            {
                if (Interceptor is not null)
                {
                    var options = services.Single(service => service.ServiceType == typeof(DbContextOptions<DharmaDbContext>));
                    services.Replace(new ServiceDescriptor(options.ServiceType,
                        provider => new DbContextOptionsBuilder<DharmaDbContext>((DbContextOptions<DharmaDbContext>)options.ImplementationFactory!(provider)).AddInterceptors(Interceptor).Options, options.Lifetime));
                }
                services.AddSingleton<IOtpProvider>(Otp);
                services.AddSingleton<IAuthRateLimiter, NoOpAuthRateLimiter>();
                services.Replace(ServiceDescriptor.Scoped<IFoodCartService>(provider => new FoodCartService(provider.GetRequiredService<IFoodCartTransactions>(), Clock)));
                services.Replace(ServiceDescriptor.Scoped<IFoodCheckoutService>(provider =>
                    new FoodCheckoutService(provider.GetRequiredService<IFoodCartTransactions>(), Taxes ?? provider.GetRequiredService<IFoodTaxCalculator>(), Clock, provider.GetRequiredService<FoodPaymentGateways>())));
                services.Replace(ServiceDescriptor.Scoped<IFoodOrderService>(provider => new FoodOrderService(provider.GetRequiredService<IFoodCartTransactions>(),
                    provider.GetRequiredService<IFoodOrderStore>(), Taxes ?? provider.GetRequiredService<IFoodTaxCalculator>(), Clock, Ordering ?? provider.GetRequiredService<FoodOrdering>(), provider.GetRequiredService<FoodPaymentGateways>())));
                if (Gateway is not null) services.AddSingleton<Dharma.SharedKernel.Abstractions.IPaymentGateway>(Gateway);
                services.Replace(ServiceDescriptor.Scoped<IFoodPaymentService>(provider => new FoodPaymentService(provider.GetRequiredService<IFoodCartTransactions>(), provider.GetRequiredService<IFoodOrderStore>(),
                    provider.GetRequiredService<IFoodPaymentStore>(), provider.GetRequiredService<FoodPaymentGateways>(), Ordering ?? provider.GetRequiredService<FoodOrdering>(), Clock, provider.GetRequiredService<IFoodPaymentLog>())));
            });
        }
    }
}
