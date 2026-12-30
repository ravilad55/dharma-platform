extern alias CustomerApi;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Dharma.Infrastructure.Media;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Dharma.Tests.Food;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using static Dharma.Admin.Api.Tests.CatalogueInMemory;

namespace Dharma.Admin.Api.Tests;

/// <summary>The public food catalogue over HTTP, in the real customer API without a database. No request signs in.</summary>
public sealed class FoodCatalogueApiTests : IDisposable
{
    private const string Url = "/api/v1/food/outlets";
    private static readonly string[] SharedProperties = ["code", "detail", "title", "type"];
    private readonly CatalogueInMemory source = new();
    private readonly TempDirectoryFoodImageStorage images = new();
    private readonly CatalogueHost host;
    private readonly HttpClient client;

    public FoodCatalogueApiTests()
    {
        host = new CatalogueHost(source) { Images = images };
        host.Clock.Now = Noon;
        client = host.CreateClient();
    }

    public void Dispose()
    {
        host.Dispose();
        images.Dispose();
    }

    private async Task<JsonElement> GetAsync(string url, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await client.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task<string[]> NamesAsync(string query = "") => [.. (await GetAsync(Url + query)).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()!)];

    private static OutletOperatingState Offering(bool dineIn, bool takeaway, bool delivery) => Ready with { Services = OutletServices.Create(OutletKind.Restaurant, dineIn, takeaway, delivery) };

    [Fact]
    public async Task TheAnswers_HaveExactlyThePublicProperties()
    {
        var id = source.Add("Annapurna", Ready with { Closures = [new TemporaryClosure(Noon.AddDays(2), Noon.AddDays(3))] });
        var category = Category("Thalis");
        var dish = Dish(category.Id, "Thali") with { ImageKey = $"food-items/{Guid.NewGuid():D}/{Guid.NewGuid():D}.jpg" };
        var sized = MenuItem.Create(Guid.NewGuid(), category.Id, "Dal", "Slow cooked", VegetarianDeclaration.Confirm(true, Guid.NewGuid(), Noon),
            [new MenuVariant(Guid.NewGuid(), "Half", FoodMoney.FromMinorUnits(15050)), new MenuVariant(Guid.NewGuid(), "Full", FoodMoney.FromMinorUnits(26000), Noon)],
            [new MenuAddOnGroup(Guid.NewGuid(), "Extras", 0, 1, [new MenuAddOn(Guid.NewGuid(), "Papad", FoodMoney.Zero)])]);
        source.Publish(id, [category], [dish, sized]);

        Assert.Equal(["area", "city", "closesAt", "delivery", "description", "dineIn", "id", "isOpen", "items", "kind", "name", "opening", "opensAt", "page", "pageSize", "services", "state", "takeaway", "totalCount"],
            Names(await GetAsync(Url)));
        Assert.Equal(["address", "area", "city", "closesAt", "closure", "day", "delivery", "description", "dineIn", "from", "fssaiNumber", "hours", "id", "isOpen", "kind", "line1", "line2", "name", "opening", "opensAt",
            "postalCode", "services", "state", "takeaway", "timeZone", "until"], Names(await GetAsync($"{Url}/{id}")));
        source.Areas.Add(("560001", id));
        Assert.Equal(["delivery", "pin", "takeaway"], Names(await GetAsync($"{Url}/{id}/serviceability?pin=560001")));
        // A PIN code adds no property, and the answer does not contain the area.
        Assert.Equal(Names(await GetAsync($"{Url}/{id}")), Names(await GetAsync($"{Url}/{id}?pin=560001")));
        Assert.Equal(Names(await GetAsync(Url)), Names(await GetAsync($"{Url}?pin=560001")));
        Assert.DoesNotContain("560001", (await GetAsync(Url)).GetRawText() + (await GetAsync($"{Url}/{id}")).GetRawText() + (await GetAsync($"{Url}/{id}/serviceability?pin=560002")).GetRawText(), StringComparison.Ordinal);
        var menu = await GetAsync($"{Url}/{id}/menu");
        Assert.Equal(["categories", "currency", "description", "dietaryMark", "hasAddOns", "id", "imageUrl", "isSoldOut", "items", "name", "outletId", "priceMinor", "sizes"], Names(menu));
        var details = await GetAsync($"{Url}/{id}/menu/items/{sized.Id}");
        Assert.Equal(["addOnGroups", "addOns", "categoryId", "currency", "description", "dietaryMark", "dish", "hasAddOns", "id", "imageUrl", "isSoldOut", "maxChoices", "minChoices", "name", "outletId", "priceMinor", "sizes"], Names(details));

        var items = menu.GetProperty("categories")[0].GetProperty("items");
        Assert.Equal((12000L, 0), (items[0].GetProperty("priceMinor").GetInt64(), items[0].GetProperty("sizes").GetArrayLength()));
        Assert.Equal((JsonValueKind.Null, 15050L, true), (items[1].GetProperty("priceMinor").ValueKind, items[1].GetProperty("sizes")[0].GetProperty("priceMinor").GetInt64(), items[1].GetProperty("sizes")[1].GetProperty("isSoldOut").GetBoolean()));
        Assert.Equal(0, details.GetProperty("addOnGroups")[0].GetProperty("addOns")[0].GetProperty("priceMinor").GetInt64());
        // The first dish has an upload from before step 3C, the second has none: for customers that is the same.
        Assert.DoesNotContain("food-items", menu.GetRawText() + details.GetRawText(), StringComparison.Ordinal);
        Assert.All(items.EnumerateArray(), item => Assert.Equal(JsonValueKind.Null, item.GetProperty("imageUrl").ValueKind));
    }

    // ---- pictures ----

    /// <summary>A processed picture, as an upload leaves it.</summary>
    private async Task<string> StorePictureAsync()
    {
        using var processor = new FoodImageProcessor();
        var upload = FoodPhotos.JpegWithEverything();
        var key = FoodImageKeys.New(Guid.NewGuid());
        await images.SaveAsync(key, await processor.ProcessAsync(new FoodImageUpload(new MemoryStream(upload), upload.Length, "image/jpeg"), default), default);
        return key;
    }

    [Fact]
    public async Task APicture_IsSentInTwoSizes_WithoutAnythingHidden()
    {
        var category = Category("Thalis");
        var key = await StorePictureAsync();
        var dish = Dish(category.Id, "Thali") with { ImageKey = key };
        var id = source.Add("Annapurna");
        source.Publish(id, [category], [dish]);

        var menu = await GetAsync($"{Url}/{id}/menu");
        var address = menu.GetProperty("categories")[0].GetProperty("items")[0].GetProperty("imageUrl").GetString()!;
        Assert.Matches($"^{Url}/{id}/menu/items/{dish.Id}/image\\?v=[0-9a-f]{{16}}$", address);
        Assert.Equal(address, (await GetAsync($"{Url}/{id}/menu/items/{dish.Id}")).GetProperty("dish").GetProperty("imageUrl").GetString());
        // The key of the storage is in no answer, also not in part.
        foreach (var part in key.Split('/')) Assert.DoesNotContain(part, menu.GetRawText(), StringComparison.Ordinal);

        foreach (var (query, size) in new[] { ("", FoodImageSize.Large), ("&size=large", FoodImageSize.Large), ("&size=small", FoodImageSize.Small) })
        {
            using var response = await client.GetAsync(address + query);
            var body = await response.Content.ReadAsByteArrayAsync();
            Assert.Equal((HttpStatusCode.OK, "image/webp", "public, max-age=300"), (response.StatusCode, response.Content.Headers.ContentType!.ToString(), response.Headers.CacheControl!.ToString()));
            Assert.Equal(("nosniff", "default-src 'none'; sandbox"), (response.Headers.GetValues("X-Content-Type-Options").Single(), response.Headers.GetValues("Content-Security-Policy").Single()));
            Assert.Null(response.Content.Headers.ContentDisposition);
            Assert.True(ProcessedWebP.Is(body, size));
            Assert.False(FoodPhotos.Contains(body, FoodPhotos.Hidden));
        }
        var refused = await GetAsync($"{Url}/{id}/menu/items/{dish.Id}/image?size=original", HttpStatusCode.BadRequest);
        Assert.Equal(["size"], refused.GetProperty("errors").EnumerateObject().Select(error => error.Name));
    }

    [Fact]
    public async Task OnlyThePicturesOfThePublicMenu_CanBeFetched()
    {
        var (thalis, hidden) = (Category("Thalis"), Category("Hidden", active: false));
        var key = await StorePictureAsync();
        MenuItem WithPicture(FoodMenuCategory category, string name) => Dish(category.Id, name) with { ImageKey = key };
        var (shown, inactive, inHidden, foreign, draft) = (WithPicture(thalis, "Shown"), WithPicture(thalis, "Inactive") with { IsActive = false }, WithPicture(hidden, "In hidden"),
            WithPicture(thalis, "Foreign"), WithPicture(thalis, "Draft"));
        var (outlet, other, unpublished) = (source.Add("Annapurna"), source.Add("Other"), source.Add("Unpublished"));
        source.Publish(outlet, [thalis, hidden], [shown, inactive, inHidden]);
        source.Publish(other, [thalis], [foreign]);
        source.Publish(unpublished, [thalis], [draft], MenuStatus.Draft);
        async Task<HttpStatusCode> Status(Guid at, Guid item)
        {
            using var response = await client.GetAsync($"{Url}/{at}/menu/items/{item}/image");
            if (response.StatusCode != HttpStatusCode.OK) Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
            return response.StatusCode;
        }

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (await Status(outlet, shown.Id), await Status(other, foreign.Id)));
        foreach (var (at, item) in new[] { (outlet, inactive.Id), (outlet, inHidden.Id), (outlet, foreign.Id), (other, shown.Id), (unpublished, draft.Id), (outlet, Guid.NewGuid()), (Guid.NewGuid(), shown.Id) })
            Assert.Equal(HttpStatusCode.NotFound, await Status(at, item));
        // The files themselves have no address.
        foreach (var path in new[] { $"/{key}-large.webp", $"/media/{key}-large.webp", $"/storage/food-images/{key}-large.webp" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task AMissingUnsafeOrUnreachableFile_IsNoPicture_AndTheMenuStays()
    {
        var category = Category("Thalis");
        var key = await StorePictureAsync();
        var original = $"food-items/{Guid.NewGuid():D}/{Guid.NewGuid():D}.jpg";
        images.Plant(original, FoodPhotos.JpegWithEverything());
        var (dish, old) = (Dish(category.Id, "Thali") with { ImageKey = key }, Dish(category.Id, "Old") with { ImageKey = original });
        var id = source.Add("Annapurna");
        source.Publish(id, [category], [dish, old]);
        var url = $"{Url}/{id}/menu/items/{dish.Id}/image";
        async Task RefusedAsync(string address) => Assert.Equal("image_not_found", (await GetAsync(address, HttpStatusCode.NotFound)).GetProperty("code").GetString());

        await RefusedAsync($"{Url}/{id}/menu/items/{old.Id}/image");
        images.ReadsFail = true;
        await RefusedAsync(url);
        images.ReadsFail = false;
        // Somebody puts other files in the place of the processed ones.
        var file = FoodImageKeys.FileOf(key, FoodImageSize.Large);
        foreach (var planted in new[] { FoodPhotos.WebPWithEverything(), FoodPhotos.JpegWithEverything(), "<script>alert(1)</script>"u8.ToArray(), [], new byte[ProcessedWebP.MaxBytes + 1] })
        {
            images.Plant(file, planted);
            await RefusedAsync(url);
        }
        await images.DeleteAsync(file);
        await RefusedAsync(url);
        Assert.Equal(2, (await GetAsync($"{Url}/{id}/menu")).GetProperty("categories")[0].GetProperty("items").GetArrayLength());
    }

    /// <summary>As in Production: no storage is configured there.</summary>
    [Fact]
    public async Task WithoutAStorage_NoAddressIsGiven()
    {
        await using var plain = new CatalogueHost(source);
        plain.Clock.Now = Noon;
        var category = Category("Thalis");
        var dish = Dish(category.Id, "Thali") with { ImageKey = await StorePictureAsync() };
        var id = source.Add("Annapurna");
        source.Publish(id, [category], [dish]);
        using var visitor = plain.CreateClient();
        Assert.Contains("\"imageUrl\":null", await visitor.GetStringAsync($"{Url}/{id}/menu"), StringComparison.Ordinal);
        using var response = await visitor.GetAsync($"{Url}/{id}/menu/items/{dish.Id}/image");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task TheAddress_IsShownForARestaurantOnly()
    {
        var restaurant = await GetAsync($"{Url}/{source.Add("Restaurant")}");
        Assert.Equal(("1 Temple Road", "411038"), (restaurant.GetProperty("address").GetProperty("line1").GetString(), restaurant.GetProperty("address").GetProperty("postalCode").GetString()));
        var kitchen = source.Add("Kitchen", Ready with { Services = OutletServices.Create(OutletKind.CloudKitchen, false, true, true) }, OutletKind.CloudKitchen);
        var answers = (await GetAsync($"{Url}/{kitchen}")).GetRawText() + (await GetAsync($"{Url}?kind=cloud_kitchen")).GetRawText();
        Assert.Contains("\"address\":null", answers, StringComparison.Ordinal);
        Assert.Contains("Pune", answers, StringComparison.Ordinal);
        foreach (var secret in new[] { "Temple Road", "Near the park", "411038" }) Assert.DoesNotContain(secret, answers, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhateverIsHidden_AnswersLikeWhatNeverExisted_OnEveryPath()
    {
        var category = Category("Thalis");
        var hidden = new Dictionary<string, OutletOperatingState>
        {
            ["suspended"] = Ready with { Business = BusinessStatus.Suspended },
            ["deactivated"] = Ready with { Outlet = OutletStatus.Deactivated },
            ["expired"] = Ready with { Licence = LicenceUntil(new DateOnly(2026, 12, 20)) },
            ["unverified"] = Ready with { Licence = OutletLicence.None }
        };
        async Task<string> Problem(Guid outlet, string rest)
        {
            var body = await GetAsync($"{Url}/{outlet}{rest}", HttpStatusCode.NotFound);
            Assert.Equal(["code", "detail", "instance", "status", "title", "traceId", "type"], Names(body));
            return string.Join('|', SharedProperties.Select(name => body.GetProperty(name).GetString()));
        }

        var dish = Dish(category.Id, "Thali");
        // The hidden outlets have a good picture, so that only the rules can be the reason.
        dish = dish with { ImageKey = await StorePictureAsync() };
        string[] paths = ["", "/menu", $"/menu/items/{dish.Id}", $"/menu/items/{dish.Id}/image"];
        var unknown = new List<string>();
        foreach (var path in paths) unknown.Add(await Problem(Guid.NewGuid(), path));
        Assert.StartsWith("outlet_not_found|", unknown[0], StringComparison.Ordinal);
        Assert.StartsWith("menu_item_not_found|", unknown[2], StringComparison.Ordinal);
        Assert.StartsWith("image_not_found|", unknown[3], StringComparison.Ordinal);
        foreach (var (name, state) in hidden)
        {
            var id = source.Add(name, state);
            source.Publish(id, [category], [dish]);
            for (var index = 0; index < paths.Length; index++) Assert.Equal(unknown[index], await Problem(id, paths[index]));
        }
        Assert.Empty(await NamesAsync());
        using var response = await client.GetAsync($"{Url}/{Guid.NewGuid()}");
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task ALicenceThatExpiresWhileTheDataAreKept_HidesTheOutletAtOnce()
    {
        var id = source.Add("Annapurna", Ready with { Licence = LicenceUntil(new DateOnly(2026, 12, 21)) });
        host.Clock.Now = new DateTimeOffset(2026, 12, 21, 23, 59, 59, TimeSpan.FromHours(5.5));
        await GetAsync($"{Url}/{id}");
        host.Clock.Now = host.Clock.Now.Value.AddSeconds(1);
        await GetAsync($"{Url}/{id}", HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task OnlyThePublishedMenu_AndOnlyItsActiveParts_AreShown()
    {
        var (thalis, snacks, empty) = (Category("Thalis"), Category("Snacks", active: false), Category("Empty"));
        var (shown, inactive, inHidden) = (Dish(thalis.Id, "Thali"), Dish(thalis.Id, "Secret") with { IsActive = false }, Dish(snacks.Id, "Samosa"));
        var (outlet, other) = (source.Add("Annapurna"), source.Add("Other"));
        source.Publish(outlet, [thalis, snacks, empty], [shown, inactive, inHidden]);
        var foreign = Dish(thalis.Id, "Foreign");
        source.Publish(other, [thalis], [foreign]);

        var categories = (await GetAsync($"{Url}/{outlet}/menu")).GetProperty("categories");
        Assert.Equal((1, 1), (categories.GetArrayLength(), categories[0].GetProperty("items").GetArrayLength()));
        foreach (var item in new[] { inactive, inHidden, foreign }) await GetAsync($"{Url}/{outlet}/menu/items/{item.Id}", HttpStatusCode.NotFound);
        await GetAsync($"{Url}/{other}/menu/items/{foreign.Id}");

        // Taken back, never written, or without anything to show.
        source.Publish(outlet, [thalis], [shown], MenuStatus.Draft);
        await GetAsync($"{Url}/{outlet}/menu", HttpStatusCode.NotFound);
        await GetAsync($"{Url}/{outlet}/menu/items/{shown.Id}", HttpStatusCode.NotFound);
        source.Publish(outlet, [thalis], [inactive]);
        await GetAsync($"{Url}/{outlet}/menu", HttpStatusCode.NotFound);
        source.Menus.Remove(outlet);
        await GetAsync($"{Url}/{outlet}/menu", HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SoldOut_CoversTheDish_AllItsSizes_AndAGroupWithTooFewLeft()
    {
        var category = Category("Thalis");
        MenuItem With(string name, bool sizesLeft, int least) => MenuItem.Create(Guid.NewGuid(), category.Id, name, null, VegetarianDeclaration.Confirm(true, Guid.NewGuid(), Noon),
            [new MenuVariant(Guid.NewGuid(), "Half", FoodMoney.FromMinorUnits(100), Noon), new MenuVariant(Guid.NewGuid(), "Full", FoodMoney.FromMinorUnits(200), sizesLeft ? null : Noon)],
            [new MenuAddOnGroup(Guid.NewGuid(), "Bread", least, 1, [new MenuAddOn(Guid.NewGuid(), "Roti", FoodMoney.Zero, Noon)])]);
        var outlet = source.Add("Annapurna");
        source.Publish(outlet, [category], [Dish(category.Id, "Plain"), Dish(category.Id, "Marked") with { SoldOutAtUtc = Noon }, With("One size left", true, 0), With("No size left", false, 0), With("No bread left", true, 1)]);
        var items = (await GetAsync($"{Url}/{outlet}/menu")).GetProperty("categories")[0].GetProperty("items").EnumerateArray();
        Assert.Equal([false, true, false, true, true], items.Select(item => item.GetProperty("isSoldOut").GetBoolean()));
    }

    [Fact]
    public async Task TheList_IsSearchedFilteredSortedAndCut()
    {
        source.Add("Zaika"); // takes orders now
        source.Add("Café Udupi", Ready with { Pause = OutletPause.UntilResumed }); // open, takes none
        source.Add("Annapurna", Ready with { Hours = Hours("18:00", "22:00") }); // closed
        source.Add("Bhoj", Offering(true, false, false)); // open, dine-in only
        source.Add("Masala Box", Ready with { Services = OutletServices.Create(OutletKind.CloudKitchen, false, false, true) }, OutletKind.CloudKitchen);
        source.Add("Rasoi", orderable: false); // open, everything sold out

        Assert.Equal(["Masala Box", "Zaika", "Bhoj", "Café Udupi", "Rasoi", "Annapurna"], await NamesAsync());
        Assert.Equal(["Café Udupi"], await NamesAsync("?search=CAFE"));
        Assert.Equal(["Café Udupi"], await NamesAsync("?search=%20udu%20"));
        Assert.Empty(await NamesAsync("?search=%25%25"));
        Assert.Equal(["Masala Box"], await NamesAsync("?kind=cloud_kitchen"));
        Assert.Equal(["Masala Box", "Zaika", "Café Udupi", "Rasoi", "Annapurna"], await NamesAsync("?service=delivery"));
        Assert.Equal(["Zaika", "Bhoj", "Café Udupi", "Rasoi", "Annapurna"], await NamesAsync("?service=dine_in&service=takeaway"));
        Assert.Equal(["Masala Box", "Zaika", "Bhoj", "Café Udupi", "Rasoi"], await NamesAsync("?openNow=true"));
        Assert.Equal(["Zaika", "Café Udupi", "Rasoi"], await NamesAsync("?openNow=true&service=takeaway&kind=restaurant"));

        var second = await GetAsync(Url + "?page=2&pageSize=4");
        Assert.Equal((2, 2, 4, 6), (second.GetProperty("items").GetArrayLength(), second.GetProperty("page").GetInt32(), second.GetProperty("pageSize").GetInt32(), second.GetProperty("totalCount").GetInt32()));
        Assert.Equal(0, (await GetAsync(Url + "?page=9")).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task EachState_IsToldWithoutItsInternalReason()
    {
        async Task<(string, string, bool?)> State(OutletOperatingState state, bool orderable = true)
        {
            var body = await GetAsync($"{Url}/{source.Add("Any", state, orderable: orderable)}");
            var open = body.GetProperty("opening").GetProperty("isOpen");
            return (body.GetProperty("takeaway").GetString()!, body.GetProperty("delivery").GetString()!, open.ValueKind == JsonValueKind.Null ? null : open.GetBoolean());
        }

        Assert.Equal(("available", "pin_required", true), await State(Ready));
        Assert.Equal(("not_taking_orders", "not_taking_orders", true), await State(Ready with { Pause = OutletPause.UntilResumed }));
        Assert.Equal(("not_taking_orders", "not_taking_orders", (bool?)null), await State(Ready with { Hours = null }));
        Assert.Equal(("not_taking_orders", "not_taking_orders", true), await State(Ready with { Services = null }));
        Assert.Equal(("closed", "closed", false), await State(Ready with { Hours = Hours("18:00", "22:00") }));
        Assert.Equal(("closed", "closed", false), await State(Ready with { Closures = [new TemporaryClosure(Noon.AddHours(-1), Noon.AddHours(1))] }));
        Assert.Equal(("not_offered", "not_offered", true), await State(Offering(true, false, false)));
        Assert.Equal(("sold_out", "sold_out", true), await State(Ready, orderable: false));
    }

    [Fact]
    public async Task TimesAreLocal_AndClosuresThatFollowEachOtherAreOne()
    {
        var id = source.Add("Annapurna", Ready with { Closures = [new TemporaryClosure(Noon.AddHours(1), Noon.AddHours(2)), new TemporaryClosure(Noon.AddHours(2), Noon.AddHours(4))] });
        var body = await GetAsync($"{Url}/{id}");
        Assert.Equal("2026-12-21T13:00:00+05:30", body.GetProperty("opening").GetProperty("closesAt").GetString());
        Assert.Equal(("2026-12-21T13:00:00+05:30", "2026-12-21T16:00:00+05:30"), (body.GetProperty("closure").GetProperty("from").GetString(), body.GetProperty("closure").GetProperty("until").GetString()));
        Assert.Equal((7, "sunday", "10:00", "22:00"), (body.GetProperty("hours").GetArrayLength(), body.GetProperty("hours")[0].GetProperty("day").GetString(),
            body.GetProperty("hours")[0].GetProperty("opensAt").GetString(), body.GetProperty("hours")[0].GetProperty("closesAt").GetString()));
        var far = source.Add("Far", Ready with { Closures = [new TemporaryClosure(Noon.AddDays(8), Noon.AddDays(9))] });
        Assert.Equal(JsonValueKind.Null, (await GetAsync($"{Url}/{far}")).GetProperty("closure").ValueKind);
    }

    [Theory]
    [InlineData("search=a", "search")]
    [InlineData("kind=bakery", "kind")]
    [InlineData("service=delivery&service=drone", "service")]
    [InlineData("openNow=perhaps", "openNow")]
    [InlineData("page=0", "page")]
    [InlineData("page=2147483647&pageSize=50", "page")]
    [InlineData("pageSize=51", "pageSize")]
    [InlineData("pageSize=x", "pageSize")]
    [InlineData("pin=56000", "pin")]
    [InlineData("pin=060001", "pin")]
    [InlineData("pin=56000x", "pin")]
    [InlineData("deliversToPin=true", "pin")]
    [InlineData("deliversToPin=perhaps&pin=560001", "deliversToPin")]
    public async Task AWrongParameter_Is400AndNamed(string query, string field)
    {
        var body = await GetAsync($"{Url}?{query}", HttpStatusCode.BadRequest);
        Assert.Equal([field], body.GetProperty("errors").EnumerateObject().Select(error => error.Name));
    }

    /// <summary>The same two states in the list, in the details and in the short answer.</summary>
    [Fact]
    public async Task ThePinCode_DecidesAboutDelivery_AndOnlyIfNothingElsePreventsIt()
    {
        async Task<(string, string)> State(OutletOperatingState state, bool serves = true, bool orderable = true)
        {
            var id = source.Add("Any", state, orderable: orderable);
            if (serves) source.Areas.Add(("560001", id));
            static (string, string) Of(JsonElement body) => (body.GetProperty("takeaway").GetString()!, body.GetProperty("delivery").GetString()!);
            var answer = await GetAsync($"{Url}/{id}/serviceability?pin=560001");
            Assert.Equal("560001", answer.GetProperty("pin").GetString());
            Assert.Equal(Of(answer), Of(await GetAsync($"{Url}/{id}?pin=560001")));
            Assert.Equal(Of(answer), Of((await GetAsync(Url + "?pin=560001&pageSize=50")).GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == id)));
            return Of(answer);
        }

        Assert.Equal(("available", "available"), await State(Ready));
        // The PIN code of its own address, 411038, is no delivery area.
        Assert.Equal(("available", "pin_not_served"), await State(Ready, serves: false));
        Assert.Equal("pin_not_served", (await GetAsync($"{Url}/{source.Outlets[0].Id}?pin=411038")).GetProperty("delivery").GetString());
        foreach (var serves in new[] { true, false })
        {
            Assert.Equal(("available", "not_offered"), await State(Offering(false, true, false), serves));
            Assert.Equal(("closed", "closed"), await State(Ready with { Hours = Hours("18:00", "22:00") }, serves));
            Assert.Equal(("not_taking_orders", "not_taking_orders"), await State(Ready with { Pause = OutletPause.UntilResumed }, serves));
            Assert.Equal(("sold_out", "sold_out"), await State(Ready, serves, orderable: false));
        }
    }

    [Fact]
    public async Task WithAPinCode_WhatIsAvailableForItComesFirst_AndTheFilterKeepsWhatDeliversThere()
    {
        var deliveryOnly = Ready with { Services = OutletServices.Create(OutletKind.CloudKitchen, false, false, true) };
        source.Add("Annapurna", deliveryOnly, OutletKind.CloudKitchen); // open, but not for this PIN code
        source.Add("Bhoj"); // takeaway
        var served = new[]
        {
            source.Add("Masala Box", deliveryOnly, OutletKind.CloudKitchen), source.Add("Closed", Ready with { Hours = Hours("18:00", "22:00") }),
            source.Add("No delivery", Offering(false, true, false)) // the list stays when the partner switches delivery off
        };
        foreach (var id in served) source.Areas.Add(("560001", id));

        Assert.Equal(["Annapurna", "Bhoj", "Masala Box", "No delivery", "Closed"], await NamesAsync());
        Assert.Equal(["Bhoj", "Masala Box", "No delivery", "Annapurna", "Closed"], await NamesAsync("?pin=560001"));
        Assert.Equal(["Masala Box", "Closed"], await NamesAsync("?pin=560001&deliversToPin=true"));
        Assert.Equal(["Masala Box"], await NamesAsync("?pin=560001&deliversToPin=true&openNow=true"));
        Assert.Empty(await NamesAsync("?pin=560002&deliversToPin=true"));
        Assert.Equal(5, (await NamesAsync("?pin=560001&deliversToPin=false")).Length);
        Assert.Equal(5, (await NamesAsync("?pin=")).Length);
    }

    [Fact]
    public async Task AWrongPinCode_Is400_AndAHiddenOutletStaysHidden()
    {
        var (shown, hidden) = (source.Add("Annapurna"), source.Add("Suspended", Ready with { Business = BusinessStatus.Suspended }));
        source.Areas.Add(("560001", hidden));
        foreach (var query in new[] { "", "?pin=", "?pin=0", "?pin=060001", "?pin=560001x" })
            Assert.Equal("pin", Assert.Single((await GetAsync($"{Url}/{shown}/serviceability{query}", HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject()).Name);
        var wrong = await GetAsync($"{Url}/{shown}?pin=99999", HttpStatusCode.BadRequest);
        Assert.DoesNotContain("99999", wrong.GetRawText(), StringComparison.Ordinal);
        foreach (var id in new[] { hidden, Guid.NewGuid() })
            Assert.Equal("outlet_not_found", (await GetAsync($"{Url}/{id}/serviceability?pin=560001", HttpStatusCode.NotFound)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task CacheHeaders_AndConditionalRequests()
    {
        var category = Category("Thalis");
        var (id, dish) = (source.Add("Annapurna"), Dish(category.Id, "Thali"));
        source.Publish(id, [category], [dish]);
        foreach (var url in new[] { Url, $"{Url}/{id}", $"{Url}/{id}/serviceability?pin=560001" })
        {
            using var brief = await client.GetAsync(url);
            Assert.Equal("max-age=30, private", brief.Headers.CacheControl!.ToString());
        }

        foreach (var url in new[] { $"{Url}/{id}/menu", $"{Url}/{id}/menu/items/{dish.Id}" })
        {
            source.Publish(id, [category], [dish]);
            using var first = await client.GetAsync(url);
            Assert.Equal((true, true, true), (first.Headers.CacheControl!.Public, first.Headers.CacheControl.NoCache, first.Headers.ETag!.IsWeak));
            async Task<HttpResponseMessage> Again()
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.IfNoneMatch.Add(first.Headers.ETag);
                return await client.SendAsync(request);
            }

            using (var same = await Again())
            {
                Assert.Equal((HttpStatusCode.NotModified, string.Empty), (same.StatusCode, await same.Content.ReadAsStringAsync()));
                Assert.Equal(first.Headers.ETag, same.Headers.ETag);
            }
            // The version of the menu stays the same when only a price or a mark changes.
            source.Publish(id, [category], [dish with { SoldOutAtUtc = Noon }]);
            using (var changed = await Again()) Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
            // A tag that somebody still has does not open a menu that was taken back.
            source.Publish(id, [category], [dish], MenuStatus.Draft);
            using (var gone = await Again()) Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        }
    }

    [Fact]
    public async Task Answers_AreCompressedOnRequest_AndOnlyHere()
    {
        for (var index = 0; index < 20; index++) source.Add($"Outlet {index}");
        async Task<HttpResponseMessage> Compressed(string url)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
            return await client.SendAsync(request);
        }

        using var response = await Compressed(Url);
        Assert.Equal(["gzip"], response.Content.Headers.ContentEncoding);
        await using var plain = new GZipStream(await response.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
        Assert.Equal(20, (await JsonDocument.ParseAsync(plain)).RootElement.GetProperty("totalCount").GetInt32());
        using var elsewhere = await Compressed("/api/v1");
        Assert.Empty(elsewhere.Content.Headers.ContentEncoding);
    }

    [Fact]
    public async Task TooManyRequestsAtOnce_Are429_AndOtherEndpointsStillAnswer()
    {
        var gate = new TaskCompletionSource();
        var busy = new CatalogueInMemory { Gate = gate.Task };
        await using var small = new CatalogueHost(busy, null, ("FoodCatalogue:ConcurrentRequests", "1"), ("FoodCatalogue:WaitingRequests", "0"));
        var customers = small.CreateClient();
        var first = customers.GetAsync(Url);
        while (Volatile.Read(ref busy.Waiting) == 0) await Task.Delay(5);
        using (var refused = await customers.GetAsync(Url))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
            Assert.Equal("too_many_requests", JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString());
            Assert.Equal(TimeSpan.FromSeconds(1), refused.Headers.RetryAfter!.Delta);
            Assert.True(refused.Headers.Contains("X-Correlation-ID"));
        }
        using (var elsewhere = await customers.GetAsync("/api/v1")) Assert.Equal(HttpStatusCode.OK, elsewhere.StatusCode);
        gate.SetResult();
        using (var done = await first) Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        using (var after = await customers.GetAsync(Url)) Assert.Equal(HttpStatusCode.OK, after.StatusCode);
    }

    [Fact]
    public async Task AForeignOrBrokenToken_ChangesNothing()
    {
        source.Add("Annapurna");
        using var request = new HttpRequestMessage(HttpMethod.Get, Url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "not-a-token");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>The customer API must not get a partner endpoint by accident.</summary>
    [Fact]
    public void TheCustomerApi_HasOnlyTheseFoodRoutes_TheCatalogueAnonymousAndForReading_CartCheckoutOrdersAndPaymentsForCustomers()
    {
        var actions = host.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items.OfType<ControllerActionDescriptor>()
            .Where(action => action.AttributeRouteInfo!.Template!.Contains("food", StringComparison.OrdinalIgnoreCase) || action.ControllerName.Contains("Food", StringComparison.Ordinal)).ToArray();
        var cart = actions.Where(action => action.ControllerName is "FoodCart" or "FoodCheckout" or "FoodOrders" or "FoodPayments").ToArray();
        // The provider has no account. It signs what it sends.
        var webhook = cart.Single(action => action.ActionName == "Notify");
        Assert.Equal("api/v1/food/payments/webhooks/{provider}", webhook.AttributeRouteInfo!.Template);
        Assert.Contains(webhook.EndpointMetadata, metadata => metadata is IAllowAnonymous);
        actions = [.. actions.Where(action => action != webhook)];
        cart = [.. cart.Where(action => action != webhook)];
        Assert.Equal(["DELETE api/v1/food/cart", "DELETE api/v1/food/cart/items/{lineId:guid}", "GET api/v1/food/cart", "GET api/v1/food/orders", "GET api/v1/food/orders/{orderId:guid}", "POST api/v1/food/cart/items",
            "POST api/v1/food/checkout/quote", "POST api/v1/food/checkout/quotes/{quoteId:guid}/confirm", "POST api/v1/food/orders",
            "POST api/v1/food/orders/{orderId:guid}/payment", "POST api/v1/food/orders/{orderId:guid}/payment/check", "PUT api/v1/food/cart/items/{lineId:guid}"],
            cart.Select(action => $"{action.ActionConstraints!.OfType<HttpMethodActionConstraint>().Single().HttpMethods.Single()} {action.AttributeRouteInfo!.Template}").Order(StringComparer.Ordinal));
        Assert.All(cart, action =>
        {
            Assert.DoesNotContain(action.EndpointMetadata, metadata => metadata is IAllowAnonymous);
            Assert.Equal(["CustomerOnly"], action.EndpointMetadata.OfType<Microsoft.AspNetCore.Authorization.IAuthorizeData>().Select(data => data.Policy));
        });
        actions = [.. actions.Except(cart)];
        Assert.Equal(["api/v1/food/outlets", "api/v1/food/outlets/{outletId:guid}", "api/v1/food/outlets/{outletId:guid}/menu", "api/v1/food/outlets/{outletId:guid}/menu/items/{itemId:guid}",
            "api/v1/food/outlets/{outletId:guid}/menu/items/{itemId:guid}/image",
            "api/v1/food/outlets/{outletId:guid}/serviceability"],
            actions.Select(action => action.AttributeRouteInfo!.Template!).Order(StringComparer.Ordinal));
        Assert.All(actions, action =>
        {
            Assert.Equal(["GET"], action.ActionConstraints!.OfType<HttpMethodActionConstraint>().Single().HttpMethods);
            Assert.Contains(action.EndpointMetadata, metadata => metadata is IAllowAnonymous);
            Assert.Contains(action.EndpointMetadata, metadata => metadata is Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute);
        });
    }
}
