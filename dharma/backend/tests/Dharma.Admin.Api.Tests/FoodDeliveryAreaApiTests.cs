using System.Net;
using System.Text.Json;
using static Dharma.Admin.Api.Tests.FoodApiKit;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The PIN codes to which an outlet delivers, over HTTP. Who may call the endpoint is swept in FoodEndpointPolicyTests; here are the rules of the list, what
/// administrators can do with it, and what is recorded.
/// </summary>
public sealed class FoodDeliveryAreaApiTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    private static string[] Area(JsonElement outlet) => [.. outlet.GetProperty("outlet").GetProperty("deliveryPostalCodes").EnumerateArray().Select(code => code.GetString()!)];

    private static object List(params string?[] codes) => new { postalCodes = codes };

    private static string[] Codes(int first, int count) => [.. Enumerable.Range(first, count).Select(code => $"{code}")];

    [Fact]
    public async Task TheOwnerAndAnAssignedManager_ReplaceTheWholeList_AndEverybodyInvolvedSeesIt()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var (outlet, other) = (await kit.AddOutletAsync(business, owner), await kit.AddOutletAsync(business, owner));
        var (manager, _) = await kit.MemberAsync(business, "manager", outlet);
        var (cook, _) = await kit.MemberAsync(business, "kitchen_staff", outlet);
        var url = $"{PartnerRoot}/outlets/{outlet}";
        // Not the PIN code of the address, and nothing by itself.
        Assert.Empty(Area(await kit.GetAsync(url, owner)));

        var first = await kit.OkAsync(HttpMethod.Put, url + "/delivery-area", owner, List("411038", "411004", "411001"), "\"o1-1\"");
        Assert.Equal(["411001", "411004", "411038"], Area(first));
        Assert.Equal("\"o1-2\"", Version(first));
        var second = await kit.OkAsync(HttpMethod.Put, url + "/delivery-area", manager, List("411004", "411052"), Version(first));
        Assert.Equal(["411004", "411052"], Area(second));
        foreach (var (root, user) in new[] { (PartnerRoot, owner), (PartnerRoot, manager), (PartnerRoot, cook), (AdminRoot, kit.Admin) })
            Assert.Equal(["411004", "411052"], Area(await kit.GetAsync($"{root}/outlets/{outlet}", user)));
        Assert.Empty(Area(await kit.GetAsync($"{PartnerRoot}/outlets/{other}", owner)));

        // Other settings leave the list alone.
        var services = await kit.OkAsync(HttpMethod.Put, url + "/services", owner, new { dineIn = false, takeaway = true, delivery = false }, Version(second));
        Assert.Equal(["411004", "411052"], Area(services));
        Assert.Empty(Area(await kit.OkAsync(HttpMethod.Put, url + "/delivery-area", owner, List(), Version(services))));
    }

    [Fact]
    public async Task AWrongList_IsRefusedAsAWhole()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        var url = $"{PartnerRoot}/outlets/{outlet}/delivery-area";
        var before = factory.Food.Stored;
        foreach (var (body, code) in new (object?, string)[]
        {
            (null, "food_request_invalid"), (new { }, "food_request_invalid"), (new { postalCodes = "411001" }, "food_request_invalid"), (new { postalCodes = new[] { 411001 } }, "food_request_invalid"),
            (List("411001", null), "pin_code_invalid"), (List("411001", "41100"), "pin_code_invalid"), (List("011001"), "pin_code_invalid"), (List("411001 "), "pin_code_invalid"),
            (List("411001", "411002", "411001"), "pin_code_repeated"), (List(Codes(411001, 201)), "delivery_area_too_large")
        })
            await kit.RefusedAsync(HttpStatusCode.BadRequest, code, HttpMethod.Put, url, owner, body, "\"o1-1\"");
        Assert.Same(before, factory.Food.Stored);
        Assert.Equal(200, Area(await kit.OkAsync(HttpMethod.Put, url, owner, List(Codes(411001, 200)), "\"o1-1\"")).Length);
    }

    /// <summary>Decision 1b of phase 3: owners and assigned managers edit the list, administrators see it.</summary>
    [Fact]
    public async Task AnAdministrator_HasNoWayToChangeTheList()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.SendAsync(HttpMethod.Put, $"{AdminRoot}/outlets/{outlet}/delivery-area", kit.Admin, List("411001"), "\"o1-1\"")).Status);
        await kit.RefusedAsync(HttpStatusCode.NotFound, "outlet_not_found", HttpMethod.Put, $"{PartnerRoot}/outlets/{outlet}/delivery-area", kit.Admin, List("411001"), "\"o1-1\"");
        Assert.Empty(Area(await kit.GetAsync($"{AdminRoot}/outlets/{outlet}", kit.Admin)));
    }

    [Fact]
    public async Task TheArea_ChangesNothingAboutTheOrderRules()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApprovedAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        await kit.OpenAsync(outlet);
        var orders = (await kit.GetAsync($"{PartnerRoot}/outlets/{outlet}", owner)).GetProperty("outlet").GetProperty("orders").GetRawText();
        Assert.Contains("\"delivery\":\"accepted\"", orders, StringComparison.Ordinal);
        var changed = await kit.OkAsync(HttpMethod.Put, $"{PartnerRoot}/outlets/{outlet}/delivery-area", owner, List("411001"), await kit.OutletVersionAsync(outlet));
        Assert.Equal(orders, changed.GetProperty("outlet").GetProperty("orders").GetRawText());
    }

    /// <summary>One audit value holds 500 characters and 200 PIN codes need 1,400: none may be cut off.</summary>
    [Fact]
    public async Task TheAuditRecord_HoldsEveryPinCodeBeforeAndAfter()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        var url = $"{PartnerRoot}/outlets/{outlet}/delivery-area";
        await kit.OkAsync(HttpMethod.Put, url, owner, List(Codes(411001, 200)), "\"o1-1\"");
        await kit.OkAsync(HttpMethod.Put, url, owner, List("560001"), "\"o1-2\"");
        var record = kit.Audit(outlet)[^1];
        Assert.Equal(("food.outlet.delivery_area", owner.Id), (record.Action, record.Actor.UserId));
        static string[] Recorded(IReadOnlyDictionary<string, string?> values) =>
            [.. values.Where(value => value.Key.StartsWith("deliveryPostalCodes", StringComparison.Ordinal) && value.Key != "deliveryPostalCodes").SelectMany(value => value.Value!.Split(' '))];
        Assert.Equal(Codes(411001, 200), Recorded(record.Before!));
        Assert.Equal(["560001"], Recorded(record.After!));
        Assert.Equal(("200", "1", business), (record.Before!["deliveryPostalCodes"], record.After!["deliveryPostalCodes"], record.After["businessId"]));
    }
}
