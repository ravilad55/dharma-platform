using System.Net;
using System.Text.Json;
using static Dharma.Admin.Api.Tests.FoodApiKit;

namespace Dharma.Admin.Api.Tests;

/// <summary>Minimum order, delivery fee and collection instructions over HTTP (doc 33 §2). Who may call the endpoint is swept in FoodEndpointPolicyTests.</summary>
public sealed class FoodOrderTermsApiTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    private static (long Minimum, long Fee, string? Instructions) Terms(JsonElement outlet)
    {
        var terms = outlet.GetProperty("outlet").GetProperty("orderTerms");
        return (terms.GetProperty("minimumOrderMinor").GetInt64(), terms.GetProperty("deliveryFeeMinor").GetInt64(), terms.GetProperty("collectionInstructions").GetString());
    }

    private static object Body(object? minimum, object? fee, object? instructions = null) => new { minimumOrderMinor = minimum, deliveryFeeMinor = fee, collectionInstructions = instructions };

    [Fact]
    public async Task TheOwnerAndAnAssignedManager_SetAllThree_AndEverybodyInvolvedSeesThem()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var (outlet, other) = (await kit.AddOutletAsync(business, owner), await kit.AddOutletAsync(business, owner));
        var (manager, _) = await kit.MemberAsync(business, "manager", outlet);
        var (cook, _) = await kit.MemberAsync(business, "kitchen_staff", outlet);
        var url = $"{PartnerRoot}/outlets/{outlet}";
        Assert.Equal((0L, 0L, null), Terms(await kit.GetAsync(url, owner)));

        var first = await kit.OkAsync(HttpMethod.Put, url + "/order-terms", owner, Body(19900, 3500, "  Ring the bell at the back door.  "), "\"o1-1\"");
        Assert.Equal((19900L, 3500L, "Ring the bell at the back door."), Terms(first));
        Assert.Equal("\"o1-2\"", Version(first));
        var second = await kit.OkAsync(HttpMethod.Put, url + "/order-terms", manager, Body(0, 4000, " "), Version(first));
        foreach (var (root, user) in new[] { (PartnerRoot, owner), (PartnerRoot, manager), (PartnerRoot, cook), (AdminRoot, kit.Admin) })
            Assert.Equal((0L, 4000L, null), Terms(await kit.GetAsync($"{root}/outlets/{outlet}", user)));
        Assert.Equal((0L, 0L, null), Terms(await kit.GetAsync($"{PartnerRoot}/outlets/{other}", owner)));
        // Other settings leave them alone.
        Assert.Equal((0L, 4000L, null), Terms(await kit.OkAsync(HttpMethod.Put, url + "/services", owner, new { dineIn = false, takeaway = true, delivery = false }, Version(second))));

        var record = kit.Audit(outlet).Single(entry => entry.Action == "food.outlet.order_terms" && entry.Actor.UserId == manager.Id);
        Assert.Equal(("19900", "3500", "Ring the bell at the back door."), (record.Before!["minimumOrderMinor"], record.Before["deliveryFeeMinor"], record.Before["collectionInstructions"]));
        Assert.Equal(("0", "4000", null, business), (record.After!["minimumOrderMinor"], record.After["deliveryFeeMinor"], record.After.GetValueOrDefault("collectionInstructions"), record.After["businessId"]));
    }

    [Fact]
    public async Task WrongValues_AreRefused_AndChangeNothing()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        var url = $"{PartnerRoot}/outlets/{outlet}/order-terms";
        var before = factory.Food.Stored;
        foreach (var (body, code) in new (object?, string)[]
        {
            (null, "food_request_invalid"), (new { }, "food_request_invalid"), (Body(100, null), "food_request_invalid"), (Body(null, 100), "food_request_invalid"),
            (Body(100.5, 0), "food_request_invalid"), (Body(0, "free"), "food_request_invalid"), (Body(0, 0, new string('x', 301)), "food_request_invalid"),
            (Body(0, 0, "a\u0000b"), "food_request_invalid"), (Body(-1, 0), "minimum_order_invalid"), (Body(1_000_001, 0), "minimum_order_invalid"), (Body(0, -1), "delivery_fee_invalid"),
            (Body(0, 100_001), "delivery_fee_invalid")
        })
            await kit.RefusedAsync(HttpStatusCode.BadRequest, code, HttpMethod.Put, url, owner, body, "\"o1-1\"");
        Assert.Same(before, factory.Food.Stored);
        Assert.Equal((1_000_000L, 100_000L, new string('x', 300)), Terms(await kit.OkAsync(HttpMethod.Put, url, owner, Body(1_000_000, 100_000, new string('x', 300)), "\"o1-1\"")));
    }

    private static (bool Enabled, long? Maximum) Cash(JsonElement outlet)
    {
        var cash = outlet.GetProperty("outlet").GetProperty("cashOnDelivery");
        return (cash.GetProperty("enabled").GetBoolean(), cash.GetProperty("maximumMinor") is { ValueKind: JsonValueKind.Number } maximum ? maximum.GetInt64() : null);
    }

    /// <summary>Doc 35 §2. It has a command of its own, so neither of the two settings can reset the other.</summary>
    [Fact]
    public async Task Cash_IsOffUntilOwnerOrManagerTurnsItOn_AndIsRecorded()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        var (manager, _) = await kit.MemberAsync(business, "manager", outlet);
        var url = $"{PartnerRoot}/outlets/{outlet}";
        Assert.Equal((false, null), Cash(await kit.GetAsync(url, owner)));
        var on = await kit.OkAsync(HttpMethod.Put, url + "/cash-on-delivery", owner, new { enabled = true, maximumMinor = 50000 }, "\"o1-1\"");
        Assert.Equal((true, 50000L), Cash(on));
        var terms = await kit.OkAsync(HttpMethod.Put, url + "/order-terms", owner, Body(100, 200, "x"), Version(on));
        Assert.Equal((true, 50000L), Cash(terms));
        var off = await kit.OkAsync(HttpMethod.Put, url + "/cash-on-delivery", manager, new { enabled = false }, Version(terms));
        Assert.Equal(((false, (long?)null), (100L, 200L, "x")), (Cash(off), Terms(off)));
        Assert.Equal((false, null), Cash(await kit.GetAsync($"{AdminRoot}/outlets/{outlet}", kit.Admin)));
        var record = kit.Audit(outlet).Single(entry => entry.Action == "food.outlet.cash_terms" && entry.Actor.UserId == manager.Id);
        Assert.Equal(("true", "50000", "false", null), (record.Before!["cashOnDelivery"], record.Before["cashMaximumMinor"], record.After!["cashOnDelivery"], record.After.GetValueOrDefault("cashMaximumMinor")));

        var before = factory.Food.Stored;
        foreach (var (body, code) in new (object?, string)[]
        {
            (null, "food_request_invalid"), (new { }, "food_request_invalid"), (new { maximumMinor = 1 }, "food_request_invalid"), (new { enabled = "yes" }, "food_request_invalid"), (new { enabled = true, maximumMinor = 1.5 }, "food_request_invalid"),
            (new { enabled = true, maximumMinor = 0 }, "cash_maximum_invalid"), (new { enabled = false, maximumMinor = -1 }, "cash_maximum_invalid"), (new { enabled = true, maximumMinor = 5_000_001 }, "cash_maximum_invalid")
        })
            await kit.RefusedAsync(HttpStatusCode.BadRequest, code, HttpMethod.Put, url + "/cash-on-delivery", owner, body, Version(off));
        Assert.Same(before, factory.Food.Stored);
    }

    [Fact]
    public async Task AnAdministrator_OnlySeesThem()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.SendAsync(HttpMethod.Put, $"{AdminRoot}/outlets/{outlet}/order-terms", kit.Admin, Body(1, 1), "\"o1-1\"")).Status);
        await kit.RefusedAsync(HttpStatusCode.NotFound, "outlet_not_found", HttpMethod.Put, $"{PartnerRoot}/outlets/{outlet}/order-terms", kit.Admin, Body(1, 1), "\"o1-1\"");
        Assert.Equal((0L, 0L, null), Terms(await kit.GetAsync($"{AdminRoot}/outlets/{outlet}", kit.Admin)));
    }
}
