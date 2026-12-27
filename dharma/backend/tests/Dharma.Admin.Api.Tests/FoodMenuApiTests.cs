using System.Net;
using System.Text.Json;
using Dharma.Restaurant.Application;
using Dharma.Tests.Food;
using static Dharma.Admin.Api.Tests.FoodApiKit;
using static Dharma.Admin.Api.Tests.FoodMenuApiKit;

namespace Dharma.Admin.Api.Tests;

/// <summary>Menus over HTTP with every rule of doc 30. Who may call what is in <see cref="FoodEndpointPolicyTests"/>.</summary>
public sealed class FoodMenuApiTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    private sealed record World(FoodApiKit Kit, string Business, FoodUser Owner, string Outlet, string Category)
    {
        public string Url(string rest = "") => MenuUrl(Outlet, rest);

        public Task<ApiReply> RefusedAsync(HttpStatusCode status, string code, HttpMethod method, string rest, object? body = null, string? ifMatch = null) =>
            Kit.RefusedAsync(status, code, method, Url(rest), Owner, body, ifMatch);

        public Task<JsonElement> AddAsync(object dish) => Kit.AddItemAsync(Outlet, Owner, dish);
    }

    /// <summary>An outlet with a draft and one category.</summary>
    private async Task<World> CreateAsync()
    {
        var kit = await FoodApiKit.CreateAsync(factory);
        var (business, owner) = await kit.ApprovedAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        await kit.CreateMenuAsync(outlet, owner);
        return new World(kit, business, owner, outlet, await kit.AddCategoryAsync(outlet, owner));
    }

    private static string[] Names(JsonElement list) => [.. list.EnumerateArray().Select(item => item.GetProperty("name").GetString()!)];
    private static JsonElement Property(JsonElement item, string name) => item.GetProperty(name);

    // ---- lifecycle ----

    [Fact]
    public async Task ANewMenu_IsAnEmptyDraft_AndThereIsOnlyOne()
    {
        var kit = await FoodApiKit.CreateAsync(factory);
        var (business, owner) = await kit.ApprovedAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        await kit.RefusedAsync(HttpStatusCode.NotFound, "menu_not_found", HttpMethod.Get, MenuUrl(outlet), owner);
        await kit.RefusedAsync(HttpStatusCode.NotFound, "menu_not_found", HttpMethod.Post, MenuUrl(outlet, "/categories"), owner, Category());

        var created = await kit.SendAsync(HttpMethod.Post, MenuUrl(outlet), owner);
        Assert.Equal((HttpStatusCode.Created, "draft", "\"n1-1\""), (created.Status, created.Text("status"), created.ETag));
        await kit.RefusedAsync(HttpStatusCode.Conflict, "menu_exists", HttpMethod.Post, MenuUrl(outlet), owner);
        var menu = await kit.GetAsync(MenuUrl(outlet), owner);
        Assert.Equal((0, 0), (Property(menu, "categories").GetArrayLength(), Property(menu, "items").GetArrayLength()));
        Assert.Equal(["food.menu.create Succeeded", "food.menu.create Denied"], kit.Audit(outlet).Where(entry => entry.Action == "food.menu.create").Select(entry => $"{entry.Action} {entry.Outcome}"));
    }

    [Fact]
    public async Task Publishing_NeedsNoApproval_ButAnActiveDishInAnActiveCategory()
    {
        var world = await CreateAsync();
        var (kit, outlet, owner) = (world.Kit, world.Outlet, world.Owner);
        async Task NothingAsync() => await world.RefusedAsync(HttpStatusCode.Conflict, "menu_nothing_to_publish", HttpMethod.Post, "/publish", ifMatch: await kit.MenuVersionAsync(outlet));
        await NothingAsync();
        await world.AddAsync(Dish(world.Category, isActive: false));
        await NothingAsync();
        await world.AddAsync(Dish(await kit.AddCategoryAsync(outlet, owner, "Hidden", isActive: false)));
        await NothingAsync();
        await world.AddAsync(Dish(world.Category, "Samosa"));

        await world.RefusedAsync(HttpStatusCode.Conflict, "menu_status_conflict", HttpMethod.Post, "/unpublish", ifMatch: await kit.MenuVersionAsync(outlet));
        Assert.Equal("published", (await kit.PublishAsync(outlet, owner)).GetProperty("status").GetString());
        await world.RefusedAsync(HttpStatusCode.Conflict, "menu_status_conflict", HttpMethod.Post, "/publish", ifMatch: await kit.MenuVersionAsync(outlet));
        // A change of a published menu is live at once and does not make it a draft.
        await world.AddAsync(Dish(world.Category, "Kachori"));
        Assert.Equal("published", (await kit.MenuAsync(outlet)).GetProperty("status").GetString());
        Assert.Equal("draft", (await kit.OkAsync(HttpMethod.Post, world.Url("/unpublish"), owner, ifMatch: await kit.MenuVersionAsync(outlet))).GetProperty("status").GetString());
    }

    // ---- categories ----

    [Fact]
    public async Task Categories_AreAddedChangedOrderedAndDeleted()
    {
        var world = await CreateAsync();
        var (kit, outlet, owner) = (world.Kit, world.Outlet, world.Owner);
        var mains = await kit.AddCategoryAsync(outlet, owner, "  Mains  ");
        var sweets = await kit.AddCategoryAsync(outlet, owner, "Sweets");
        Assert.Equal(["Starters", "Mains", "Sweets"], Names(Property(await kit.MenuAsync(outlet), "categories")));

        foreach (var name in new[] { "MAINS", " mains ", "Màins" }) await world.RefusedAsync(HttpStatusCode.Conflict, "menu_name_taken", HttpMethod.Post, "/categories", Category(name));
        await world.RefusedAsync(HttpStatusCode.Conflict, "menu_name_taken", HttpMethod.Put, $"/categories/{sweets}", Category("Mains"), "\"c1-1\"");
        var changed = await kit.SendAsync(HttpMethod.Put, world.Url($"/categories/{mains}"), owner, Category("MAINS", false, "Filling"), "\"c1-1\"");
        Assert.Equal((HttpStatusCode.OK, "MAINS", "Filling", "\"c1-2\""), (changed.Status, changed.Text("name"), changed.Text("description"), changed.ETag));

        var version = await kit.MenuVersionAsync(outlet);
        foreach (var ids in new[] { new[] { mains, sweets }, [mains, sweets, sweets], [mains, sweets, world.Category, Guid.NewGuid().ToString()], [mains, sweets, Guid.NewGuid().ToString()] })
            await world.RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", HttpMethod.Put, "/category-order", new { ids }, version);
        await kit.OkAsync(HttpMethod.Put, world.Url("/category-order"), owner, new { ids = new[] { sweets, world.Category, mains } }, version);
        Assert.Equal(["Sweets", "Starters", "MAINS"], Names(Property(await kit.MenuAsync(outlet), "categories")));

        var dish = await world.AddAsync(Dish(sweets, "Kheer"));
        await world.RefusedAsync(HttpStatusCode.Conflict, "menu_category_not_empty", HttpMethod.Delete, $"/categories/{sweets}", ifMatch: "\"c1-1\"");
        await kit.OkAsync(HttpMethod.Delete, world.Url($"/items/{Id(dish)}"), owner, ifMatch: Version(dish));
        await kit.OkAsync(HttpMethod.Delete, world.Url($"/categories/{sweets}"), owner, ifMatch: "\"c1-1\"");
        await world.RefusedAsync(HttpStatusCode.NotFound, "menu_category_not_found", HttpMethod.Put, $"/categories/{sweets}", Category("Sweets"), "\"c1-1\"");
        await kit.AddCategoryAsync(outlet, owner, "Sweets"); // the name of a deleted one is free again
        Assert.Equal(["Starters", "MAINS", "Sweets"], Names(Property(await kit.MenuAsync(outlet), "categories")));
        Assert.True(factory.Food.Stored.Menus.Categories[Guid.Parse(sweets)].Deleted); // kept
        Assert.True(factory.Food.Stored.Menus.Items[Guid.Parse(Id(dish))].Deleted);
    }

    // ---- dishes ----

    [Fact]
    public async Task ADish_WithOnePrice_IsStoredInPaise_WithTheConfirmation()
    {
        var world = await CreateAsync();
        var created = await world.Kit.SendAsync(HttpMethod.Post, world.Url("/items"), world.Owner, Dish(world.Category));
        Assert.Equal((HttpStatusCode.Created, "\"i1-1\""), (created.Status, created.ETag));
        Assert.Equal((24050L, 0, "vegetarian", true), (Property(created.Body, "priceMinor").GetInt64(), Property(created.Body, "variants").GetArrayLength(), created.Text("dietaryMark"), Property(created.Body, "isOrderable").GetBoolean()));
        var stored = factory.Food.Stored.Menus.Items[Guid.Parse(Id(created.Body))].Item.Item.Declaration;
        Assert.Equal(world.Owner.Id, stored.ConfirmedByUserId);
        Assert.Equal(stored.ConfirmedAtUtc, Property(created.Body, "vegetarianConfirmedAt").GetDateTimeOffset());
        Assert.Equal(Id(created.Body), Id(await world.Kit.GetAsync(world.Url($"/items/{Id(created.Body)}"), world.Owner)));
        var audit = Assert.Single(world.Kit.Audit(Id(created.Body)));
        Assert.Equal(("food.menu.item_create", "24050", world.Business, world.Outlet), (audit.Action, audit.After!["prices"], audit.After["businessId"], audit.After["outletId"]));
    }

    [Fact]
    public async Task AWrongDish_IsRefusedWithTheReason_AndNothingIsStored()
    {
        var world = await CreateAsync();
        var category = world.Category;
        var before = factory.Food.Stored;
        object With(object? priceMinor = null, object? variants = null, object? addOnGroups = null, object? vegetarianConfirmed = null, string? dietaryMark = "vegetarian", string? name = "Dish", object? categoryId = null, object? isActive = null) =>
            new { categoryId = categoryId ?? category, name, isActive = isActive ?? true, dietaryMark, vegetarianConfirmed = vegetarianConfirmed ?? true, priceMinor, variants, addOnGroups };
        object Size(string? name, object? priceMinor) => new { name, priceMinor };
        foreach (var (body, code) in new (object?, string)[]
        {
            (With(0), "menu_price_invalid"), (With(-100), "menu_price_invalid"), (With(10_000_001), "menu_price_invalid"), (With(100.5), "food_request_invalid"), (With("a lot"), "food_request_invalid"),
            (With(), "menu_variants_invalid"), (With(100, new[] { Size("Half", 100) }), "menu_variants_invalid"), (With(variants: new[] { Size("Half", 0) }), "menu_price_invalid"),
            (With(variants: new[] { Size("Half", null) }), "food_request_invalid"), (With(variants: new[] { Size(" ", 100) }), "food_request_invalid"), (With(variants: new object?[] { null }), "food_request_invalid"),
            (With(variants: new[] { Size("Half", 100), Size("half", 200) }), "menu_variants_invalid"), (With(variants: Enumerable.Range(1, 11).Select(number => Size($"Size {number}", 100)).ToArray()), "menu_variants_invalid"),
            (With(variants: new[] { new { id = Guid.NewGuid(), name = "Half", priceMinor = 100 } }), "food_request_invalid"),
            (With(100, addOnGroups: new[] { Group(minChoices: 2, maxChoices: 1) }), "menu_add_ons_invalid"), (With(100, addOnGroups: new[] { Group(maxChoices: 3) }), "menu_add_ons_invalid"),
            (With(100, addOnGroups: new[] { Group(), Group() }), "menu_add_ons_invalid"), (With(100, addOnGroups: Enumerable.Range(1, 11).Select(number => Group($"Group {number}")).ToArray()), "menu_add_ons_invalid"),
            (With(100, addOnGroups: new[] { Group(addOns: [new { name = "Cheese", priceMinor = -1 }]) }), "menu_price_invalid"),
            (With(100, addOnGroups: new[] { Group(addOns: [.. Enumerable.Range(1, 31).Select(number => new { name = $"Add-on {number}", priceMinor = 0 })]) }), "menu_add_ons_invalid"),
            (With(100, vegetarianConfirmed: false), "vegetarian_confirmation_required"), (With(100, dietaryMark: "egg"), "food_request_invalid"), (With(100, dietaryMark: null), "food_request_invalid"),
            (With(100, name: " "), "food_request_invalid"), (With(100, name: new string('x', 151)), "food_request_invalid"), (With(100, categoryId: Guid.NewGuid()), "food_request_invalid"),
            (With(100, isActive: "yes"), "food_request_invalid"), (null, "food_request_invalid")
        })
            await world.RefusedAsync(HttpStatusCode.BadRequest, code, HttpMethod.Post, "/items", body);
        Assert.Same(before, factory.Food.Stored);
    }

    [Fact]
    public async Task AnUpdate_ReplacesTheWholeDish_AndKeepsWhatIsStillThere()
    {
        var world = await CreateAsync();
        var (kit, outlet, owner) = (world.Kit, world.Outlet, world.Owner);
        var dish = await world.AddAsync(SizedDish(world.Category, addOnGroups: [Group()]));
        var item = Id(dish);
        var (half, full) = (Id(Property(dish, "variants")[0]), Id(Property(dish, "variants")[1]));
        var group = Property(dish, "addOnGroups")[0];
        var naan = Id(Property(group, "addOns")[1]);
        await kit.SoldOutAsync(outlet, owner, item, "variant", half);
        await kit.SoldOutAsync(outlet, owner, item, "add_on", naan);

        // Order and price change, one size and one add-on are new, the bread "Roti" is gone.
        var changed = await kit.OkAsync(HttpMethod.Put, world.Url($"/items/{item}"), owner, SizedDish(world.Category, "Dal",
            [new { id = full, name = "Large", priceMinor = 30000 }, new { id = half, name = "Half", priceMinor = 16000 }, new { name = "Party", priceMinor = 90000 }],
            [new { id = Id(group), name = "Breads", minChoices = 0, maxChoices = 2, addOns = new object[] { new { id = naan, name = "Butter Naan", priceMinor = 5000 }, new { name = "Kulcha", priceMinor = 5000 } } }]), Version(dish));
        Assert.Equal(["Large", "Half", "Party"], Names(Property(changed, "variants")));
        Assert.Equal([full, half], Property(changed, "variants").EnumerateArray().Take(2).Select(Id));
        Assert.Equal([false, true, false], Property(changed, "variants").EnumerateArray().Select(variant => Property(variant, "isSoldOut").GetBoolean()));
        var breads = Property(Property(changed, "addOnGroups")[0], "addOns");
        Assert.Equal(["Butter Naan", "Kulcha"], Names(breads));
        Assert.Equal((true, false), (Property(breads[0], "isSoldOut").GetBoolean(), Property(breads[1], "isSoldOut").GetBoolean()));
        Assert.Equal(("\"i1-2\"", "\"s1-3\""), (Version(changed), Availability(changed)));

        // From sizes to one price and back: the old sizes are not revived.
        var single = await kit.OkAsync(HttpMethod.Put, world.Url($"/items/{item}"), owner, Dish(world.Category, "Dal", 100), Version(changed));
        Assert.Equal((100L, 0), (Property(single, "priceMinor").GetInt64(), Property(single, "variants").GetArrayLength()));
        await world.RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", HttpMethod.Put, $"/items/{item}", SizedDish(world.Category, "Dal", [new { id = half, name = "Half", priceMinor = 1 }]), Version(single));
        // Ids of another dish are not taken over.
        var other = await world.AddAsync(SizedDish(world.Category, "Rajma", addOnGroups: [Group()]));
        await world.RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", HttpMethod.Put, $"/items/{item}",
            SizedDish(world.Category, "Dal", [new { id = Id(Property(other, "variants")[0]), name = "Half", priceMinor = 1 }]), Version(single));
        await world.RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", HttpMethod.Put, $"/items/{item}",
            Dish(world.Category, "Dal", addOnGroups: [new { id = Id(Property(other, "addOnGroups")[0]), name = "Bread", minChoices = 0, maxChoices = 1, addOns = new[] { new { name = "Roti", priceMinor = 0 } } }]), Version(single));
        await world.RefusedAsync(HttpStatusCode.Conflict, "menu_name_taken", HttpMethod.Put, $"/items/{item}", Dish(world.Category, "RAJMA"), Version(single));
        await world.RefusedAsync(HttpStatusCode.BadRequest, "vegetarian_confirmation_required", HttpMethod.Put, $"/items/{item}",
            new { categoryId = world.Category, name = "Dal", isActive = true, dietaryMark = "vegetarian", priceMinor = 100 }, Version(single));
    }

    [Fact]
    public async Task Dishes_AreMovedOrderedAndDeleted()
    {
        var world = await CreateAsync();
        var (kit, outlet, owner) = (world.Kit, world.Outlet, world.Owner);
        var mains = await kit.AddCategoryAsync(outlet, owner, "Mains");
        var first = await world.AddAsync(Dish(world.Category, "First"));
        var second = await world.AddAsync(Dish(world.Category, "Second"));
        var third = await world.AddAsync(Dish(mains, "Third"));
        await world.AddAsync(Dish(mains, "Second")); // the same name in another category
        var version = await kit.MenuVersionAsync(outlet);
        await world.RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", HttpMethod.Put, $"/categories/{world.Category}/item-order", new { ids = new[] { Id(second), Id(first), Id(third) } }, version);
        await kit.OkAsync(HttpMethod.Put, world.Url($"/categories/{world.Category}/item-order"), owner, new { ids = new[] { Id(second), Id(first) } }, version);
        Assert.Equal(["Second", "First", "Third", "Second"], Names(Property(await kit.MenuAsync(outlet), "items")));

        version = await kit.MenuVersionAsync(outlet);
        await world.RefusedAsync(HttpStatusCode.Conflict, "menu_name_taken", HttpMethod.Put, $"/items/{Id(second)}", Dish(mains, "Second"), Version(second));
        await kit.OkAsync(HttpMethod.Put, world.Url($"/items/{Id(first)}"), owner, Dish(mains, "First"), Version(first));
        Assert.Equal(["Second", "Third", "Second", "First"], Names(Property(await kit.MenuAsync(outlet), "items")));
        // The order that somebody saw before the move is outdated.
        await world.RefusedAsync(HttpStatusCode.PreconditionFailed, "version_mismatch", HttpMethod.Put, "/category-order", new { ids = new[] { mains, world.Category } }, version);

        await kit.OkAsync(HttpMethod.Delete, world.Url($"/items/{Id(third)}"), owner, ifMatch: Version(third));
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Delete }) await world.RefusedAsync(HttpStatusCode.NotFound, "menu_item_not_found", method, $"/items/{Id(third)}", ifMatch: "\"i1-1\"");
        await world.AddAsync(Dish(mains, "Third"));
    }

    [Fact]
    public async Task TheLimits_CountWhatIsNotDeleted()
    {
        var world = await CreateAsync();
        var (kit, outlet, owner) = (world.Kit, world.Outlet, world.Owner);
        for (var number = 2; number <= 50; number++) await kit.AddCategoryAsync(outlet, owner, $"Category {number}", isActive: number % 2 == 0);
        await world.RefusedAsync(HttpStatusCode.Conflict, "menu_limit_reached", HttpMethod.Post, "/categories", Category("One more"));
        await kit.OkAsync(HttpMethod.Delete, world.Url($"/categories/{Id(Property(await kit.MenuAsync(outlet), "categories")[49])}"), owner, ifMatch: "\"c1-1\"");
        await kit.AddCategoryAsync(outlet, owner, "One more");

        JsonElement last = default;
        for (var number = 1; number <= 500; number++) last = await world.AddAsync(Dish(world.Category, $"Dish {number}", isActive: number % 2 == 0));
        await world.RefusedAsync(HttpStatusCode.Conflict, "menu_limit_reached", HttpMethod.Post, "/items", Dish(world.Category, "One more"));
        await kit.OkAsync(HttpMethod.Delete, world.Url($"/items/{Id(last)}"), owner, ifMatch: Version(last));
        await world.AddAsync(Dish(world.Category, "One more"));
    }

    // ---- availability ----

    [Fact]
    public async Task SoldOut_IsPerPart_AndHasAVersionOfItsOwn()
    {
        var world = await CreateAsync();
        var (kit, outlet, owner) = (world.Kit, world.Outlet, world.Owner);
        var (kitchen, _) = await kit.MemberAsync(world.Business, "kitchen_staff", outlet);
        var dish = await world.AddAsync(SizedDish(world.Category, addOnGroups: [Group()]));
        var item = Id(dish);
        var addOns = Property(Property(dish, "addOnGroups")[0], "addOns");

        var reply = await kit.SendAsync(HttpMethod.Put, world.Url($"/items/{item}/availability"), kitchen, new { target = "variant", id = Id(Property(dish, "variants")[0]), soldOut = true }, "\"s1-1\"");
        Assert.Equal((HttpStatusCode.OK, "\"s1-2\"", "i1-1"), (reply.Status, reply.ETag, reply.Text("version")));
        Assert.True(Property(reply.Body, "isOrderable").GetBoolean());
        // The manager's form was opened before; saving it is no conflict and does not undo the mark.
        var saved = await kit.OkAsync(HttpMethod.Put, world.Url($"/items/{item}"), owner, SizedDish(world.Category, "Dal",
            [.. Property(dish, "variants").EnumerateArray().Select(variant => new { id = Id(variant), name = variant.GetProperty("name").GetString(), priceMinor = 20000 })],
            [new { id = Id(Property(dish, "addOnGroups")[0]), name = "Bread", minChoices = 1, maxChoices = 1, addOns = addOns.EnumerateArray().Select(addOn => new { id = Id(addOn), name = addOn.GetProperty("name").GetString(), priceMinor = 0 }).ToArray() }]), Version(dish));
        Assert.True(Property(Property(saved, "variants")[0], "isSoldOut").GetBoolean());

        foreach (var addOn in addOns.EnumerateArray()) saved = await kit.SoldOutAsync(outlet, kitchen, item, "add_on", Id(addOn));
        Assert.False(Property(Property(saved, "addOnGroups")[0], "canBeSatisfied").GetBoolean());
        Assert.False(Property(saved, "isOrderable").GetBoolean());
        saved = await kit.SoldOutAsync(outlet, kitchen, item, "add_on", Id(addOns[0]), soldOut: false);
        Assert.True(Property(saved, "isOrderable").GetBoolean());
        saved = await kit.SoldOutAsync(outlet, kitchen, item, "item", item);
        Assert.Equal((true, false), (Property(saved, "isSoldOut").GetBoolean(), Property(saved, "isOrderable").GetBoolean()));

        await world.RefusedAsync(HttpStatusCode.PreconditionFailed, "version_mismatch", HttpMethod.Put, $"/items/{item}/availability", new { target = "item", id = item, soldOut = false }, "\"s1-1\"");
        foreach (var (target, id) in new[] { ("item", Guid.NewGuid().ToString()), ("variant", item), ("add_on", Id(Property(dish, "variants")[0])) })
            await world.RefusedAsync(HttpStatusCode.NotFound, "menu_part_not_found", HttpMethod.Put, $"/items/{item}/availability", new { target, id, soldOut = true }, Availability(saved));
        foreach (var body in new object[] { new { target = "menu", id = item, soldOut = true }, new { target = "item", soldOut = true }, new { target = "item", id = item } })
            await world.RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", HttpMethod.Put, $"/items/{item}/availability", body, Availability(saved));
    }

    // ---- isolation ----

    [Fact]
    public async Task RecordsOfAnotherOutlet_DoNotExistForThisOne()
    {
        var world = await CreateAsync();
        var (kit, owner) = (world.Kit, world.Owner);
        // Even for the owner of both.
        var second = await kit.AddOutletAsync(world.Business, owner, name: "Second");
        await kit.CreateMenuAsync(second, owner);
        var category = await kit.AddCategoryAsync(second, owner);
        var item = Id(await kit.AddItemAsync(second, owner, Dish(category)));
        await kit.SetImageAsync(second, owner, item);
        await world.RefusedAsync(HttpStatusCode.NotFound, "menu_category_not_found", HttpMethod.Put, $"/categories/{category}", Category("Mine"), "\"c1-1\"");
        await world.RefusedAsync(HttpStatusCode.NotFound, "menu_category_not_found", HttpMethod.Delete, $"/categories/{category}", ifMatch: "\"c1-1\"");
        await world.RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", HttpMethod.Post, "/items", Dish(category));
        foreach (var (method, rest, body, version) in new (HttpMethod, string, object?, string?)[]
        {
            (HttpMethod.Get, "", null, null), (HttpMethod.Put, "", Dish(world.Category), "\"i1-2\""), (HttpMethod.Delete, "", null, "\"i1-2\""), (HttpMethod.Get, "/image", null, null),
            (HttpMethod.Put, "/image", Upload(), "\"i1-2\""), (HttpMethod.Delete, "/image", null, "\"i1-2\""), (HttpMethod.Put, "/availability", new { target = "item", id = item, soldOut = true }, "\"s1-1\"")
        })
            await world.RefusedAsync(HttpStatusCode.NotFound, "menu_item_not_found", method, $"/items/{item}{rest}", body, version);
    }

    // ---- pictures ----

    [Fact]
    public async Task APicture_IsStoredReplacedAndRemoved_AndLeavesNoFile()
    {
        var world = await CreateAsync();
        var (kit, outlet, owner) = (world.Kit, world.Outlet, world.Owner);
        var item = Id(await world.AddAsync(Dish(world.Category)));
        string[] Files() => [.. factory.FoodImages.Keys.Where(key => key.Contains(item, StringComparison.Ordinal))];
        await world.RefusedAsync(HttpStatusCode.NotFound, "image_not_found", HttpMethod.Get, $"/items/{item}/image");
        await world.RefusedAsync(HttpStatusCode.NotFound, "image_not_found", HttpMethod.Delete, $"/items/{item}/image", ifMatch: "\"i1-1\"");

        var first = await kit.SetImageAsync(outlet, owner, item);
        var url = Property(first, "imageUrl").GetString()!;
        Assert.StartsWith($"/api/v1/partner/food/outlets/{outlet}/menu/items/{item}/image?v=", url, StringComparison.Ordinal);
        Assert.Equal("image/webp", (await kit.SendAsync(HttpMethod.Get, url, owner)).ContentType);
        var old = Files();
        Assert.Equal(2, old.Length);
        var second = await kit.SetImageAsync(outlet, owner, item, Jpeg, "image/jpeg");
        Assert.NotEqual(url, Property(second, "imageUrl").GetString());
        Assert.Equal((2, 0), (Files().Length, Files().Intersect(old).Count()));

        foreach (var (content, type, status, code) in new[]
        {
            ("<svg onload=alert(1)>"u8.ToArray(), "image/svg+xml", HttpStatusCode.UnsupportedMediaType, "image_type_unsupported"), (Png, "image/jpeg", HttpStatusCode.UnsupportedMediaType, "image_type_unsupported"),
            ([], "image/png", HttpStatusCode.BadRequest, "image_required"), ([.. Png, .. new byte[5 * 1024 * 1024]], "image/png", HttpStatusCode.RequestEntityTooLarge, "image_too_large"),
            (Png[..(Png.Length / 2)], "image/png", HttpStatusCode.BadRequest, "image_unreadable"), (FoodPhotos.PngClaiming(60_000, 50_000), "image/png", HttpStatusCode.BadRequest, "image_dimensions"),
            (FoodPhotos.PngClaiming(100, 100), "image/png", HttpStatusCode.BadRequest, "image_dimensions"), (FoodPhotos.MovingWebP(), "image/webp", HttpStatusCode.BadRequest, "image_animated")
        })
            await world.RefusedAsync(status, code, HttpMethod.Put, $"/items/{item}/image", Upload(content, type), Version(second));
        await world.RefusedAsync(HttpStatusCode.PreconditionFailed, "version_mismatch", HttpMethod.Put, $"/items/{item}/image", Upload(), Version(first));
        Assert.Equal(2, Files().Length);
        // The administrator reads it, so only the address before the version differs.
        Assert.EndsWith(Property(second, "imageUrl").GetString()!.Split("/partner/")[1], Property(await kit.ItemAsync(outlet, item), "imageUrl").GetString()!, StringComparison.Ordinal);

        // Saving the dish keeps its picture.
        var saved = await kit.OkAsync(HttpMethod.Put, world.Url($"/items/{item}"), owner, Dish(world.Category, "Renamed"), Version(second));
        Assert.Equal(Property(second, "imageUrl").GetString(), Property(saved, "imageUrl").GetString());
        var removed = await kit.OkAsync(HttpMethod.Delete, world.Url($"/items/{item}/image"), owner, ifMatch: Version(saved));
        Assert.Equal(JsonValueKind.Null, Property(removed, "imageUrl").ValueKind);
        Assert.Empty(Files());
    }

    [Fact]
    public async Task AnUploadWithAPlaceInIt_IsNowhereAfterwards()
    {
        var world = await CreateAsync();
        var (kit, outlet, owner) = (world.Kit, world.Outlet, world.Owner);
        var item = Id(await world.AddAsync(Dish(world.Category)));
        foreach (var (upload, type) in new[] { (FoodPhotos.JpegWithEverything(), "image/jpeg"), (FoodPhotos.PngWithEverything(), "image/png"), (FoodPhotos.WebPWithEverything(), "image/webp") })
        {
            await kit.SetImageAsync(outlet, owner, item, upload, type);
            var files = factory.FoodImages.Keys.Where(file => file.Contains(item, StringComparison.Ordinal)).ToArray();
            Assert.Equal(2, files.Length);
            foreach (var file in files)
            {
                var stored = await File.ReadAllBytesAsync(Path.Combine(factory.FoodImages.Root, file));
                Assert.False(FoodPhotos.Contains(stored, FoodPhotos.Hidden));
                Assert.True(ProcessedWebP.Is(stored, file.EndsWith("-small.webp", StringComparison.Ordinal) ? FoodImageSize.Small : FoodImageSize.Large));
            }
        }
    }

    /// <summary>Two files belong together: if the second cannot be written, the first goes too, and the dish keeps its picture.</summary>
    [Fact]
    public async Task AReplacementThatFailsHalfway_KeepsThePictureOfBefore()
    {
        await using var host = new AdminApiFactory();
        var kit = await FoodApiKit.CreateAsync(host);
        var (business, owner) = await kit.ApprovedAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        await kit.CreateMenuAsync(outlet, owner);
        var item = Id(await kit.AddItemAsync(outlet, owner, Dish(await kit.AddCategoryAsync(outlet, owner))));
        var before = await kit.SetImageAsync(outlet, owner, item);
        var files = host.FoodImages.Keys.Order().ToArray();
        host.FoodImages.WritesLeft = 1;
        await kit.RefusedAsync(HttpStatusCode.ServiceUnavailable, "image_storage_unavailable", HttpMethod.Put, MenuUrl(outlet, $"/items/{item}/image"), owner, Upload(), Version(before));
        host.FoodImages.WritesLeft = null;
        Assert.Equal(files, host.FoodImages.Keys.Order());
        Assert.Equal(before.GetRawText(), (await kit.ItemAsync(outlet, item)).GetRawText().Replace("/admin/", "/partner/", StringComparison.Ordinal));

        // A storage that does not answer, and a file that this server did not make, are no picture; the log says why.
        var url = Property(before, "imageUrl").GetString()!;
        host.FoodImages.ReadsFail = true;
        await kit.RefusedAsync(HttpStatusCode.NotFound, "image_not_found", HttpMethod.Get, url, owner);
        host.FoodImages.ReadsFail = false;
        host.FoodImages.Plant(files.Single(file => file.EndsWith("-large.webp", StringComparison.Ordinal)), FoodPhotos.WebPWithEverything());
        await kit.RefusedAsync(HttpStatusCode.NotFound, "image_not_found", HttpMethod.Get, url, owner);
        Assert.Equal(2, host.Logs.Entries.Count(entry => entry.Text.Contains("cannot be shown", StringComparison.Ordinal)));
    }

    /// <summary>Uploads from before step 3C may tell where they were taken.</summary>
    [Fact]
    public async Task AnUnprocessedOriginal_IsNotShownNorCopied_AndGoesWithTheNextChange()
    {
        await using var host = new AdminApiFactory();
        var kit = await FoodApiKit.CreateAsync(host);
        var (business, owner) = await kit.ApprovedAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        await kit.CreateMenuAsync(outlet, owner);
        var category = await kit.AddCategoryAsync(outlet, owner);
        var originals = new List<string>();
        foreach (var name in new[] { "First", "Second" })
        {
            var id = Id(await kit.AddItemAsync(outlet, owner, Dish(category, name)));
            var original = $"food-items/{id}/{Guid.NewGuid():D}.jpg";
            originals.Add(original);
            host.FoodImages.Plant(original, FoodPhotos.JpegWithEverything());
            host.Food.PlantImageKey(Guid.Parse(id), original);
        }
        var items = Property(await kit.MenuAsync(outlet), "items").EnumerateArray().ToArray();
        Assert.All(items, item => Assert.Equal(JsonValueKind.Null, Property(item, "imageUrl").ValueKind));
        await kit.RefusedAsync(HttpStatusCode.NotFound, "image_not_found", HttpMethod.Get, MenuUrl(outlet, $"/items/{Id(items[0])}/image"), owner);

        var target = await kit.AddOutletAsync(business, owner, name: "Second");
        await kit.OkAsync(HttpMethod.Post, MenuUrl(target, "/copy"), owner, new { sourceOutletId = outlet, vegetarianConfirmed = true });
        Assert.All(host.Food.Stored.Menus.Items.Values.Where(row => row.Outlet.ToString() == target), row => Assert.Null(row.Item.Item.ImageKey));
        Assert.Equal(originals.Order(), host.FoodImages.Keys.Order());

        await kit.SetImageAsync(outlet, owner, Id(items[0]));
        await kit.OkAsync(HttpMethod.Delete, MenuUrl(outlet, $"/items/{Id(items[1])}/image"), owner, ifMatch: Version(items[1]));
        Assert.Equal(2, host.FoodImages.Keys.Count);
        Assert.All(host.FoodImages.Keys, file => Assert.StartsWith($"food-pictures/{Id(items[0])}/", file, StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithoutStorage_OnlyPicturesFail()
    {
        await using var host = new AdminApiFactory();
        host.FoodImages.IsAvailable = false;
        var kit = await FoodApiKit.CreateAsync(host);
        var (business, owner) = await kit.ApprovedAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        await kit.CreateMenuAsync(outlet, owner);
        var dish = await kit.AddItemAsync(outlet, owner, Dish(await kit.AddCategoryAsync(outlet, owner)));
        await kit.RefusedAsync(HttpStatusCode.ServiceUnavailable, "image_storage_unavailable", HttpMethod.Put, MenuUrl(outlet, $"/items/{Id(dish)}/image"), owner, Upload(), Version(dish));
        Assert.Equal(Version(dish), Version(await kit.ItemAsync(outlet, Id(dish))));
        await kit.PublishAsync(outlet, owner);
        // A full disk is the same for the caller, and nothing stays behind.
        (host.FoodImages.IsAvailable, host.FoodImages.WritesLeft) = (true, 0);
        await kit.RefusedAsync(HttpStatusCode.ServiceUnavailable, "image_storage_unavailable", HttpMethod.Put, MenuUrl(outlet, $"/items/{Id(dish)}/image"), owner, Upload(), Version(dish));
        Assert.Empty(host.FoodImages.Keys);
    }

    // ---- copying ----

    [Fact]
    public async Task ACopy_IsAnIndependentDraft_WithItsOwnPictures()
    {
        var world = await CreateAsync();
        var (kit, outlet, owner) = (world.Kit, world.Outlet, world.Owner);
        var dish = await world.AddAsync(SizedDish(world.Category, addOnGroups: [Group()]));
        var plain = await world.AddAsync(Dish(world.Category, "Samosa"));
        await world.AddAsync(Dish(await kit.AddCategoryAsync(outlet, owner, "Hidden", isActive: false), "Kheer", isActive: false));
        await kit.SetImageAsync(outlet, owner, Id(dish));
        await kit.SoldOutAsync(outlet, owner, Id(plain), "item", Id(plain));
        await kit.PublishAsync(outlet, owner);
        var source = await kit.MenuAsync(outlet);

        var target = await kit.AddOutletAsync(world.Business, owner, "cloud_kitchen", "Second");
        var (manager, _) = await kit.MemberAsync(world.Business, "manager", outlet, target);
        var head = await kit.OkAsync(HttpMethod.Post, MenuUrl(target, "/copy"), manager, new { sourceOutletId = outlet, vegetarianConfirmed = true });
        Assert.Equal("draft", head.GetProperty("status").GetString());
        var copy = await kit.MenuAsync(target);
        Assert.Equal(Names(Property(source, "categories")), Names(Property(copy, "categories")));
        Assert.Equal(Names(Property(source, "items")), Names(Property(copy, "items")));
        Assert.All(Property(copy, "items").EnumerateArray(), item => Assert.False(Property(item, "isSoldOut").GetBoolean()));
        Assert.Equal([true, true, false], Property(copy, "items").EnumerateArray().Select(item => Property(item, "isActive").GetBoolean()));
        var copied = Property(copy, "items")[0];
        Assert.Equal(["Half", "Full"], Names(Property(copied, "variants")));
        Assert.Equal(["Roti", "Naan"], Names(Property(Property(copied, "addOnGroups")[0], "addOns")));
        Assert.All(factory.Food.Stored.Menus.Items.Values.Where(row => row.Outlet.ToString() == target), row => Assert.Equal(manager.Id, row.Item.Item.Declaration.ConfirmedByUserId));

        // Nothing is shared: the source's dish and picture can go.
        await kit.OkAsync(HttpMethod.Delete, world.Url($"/items/{Id(dish)}/image"), owner, ifMatch: Version(await kit.ItemAsync(outlet, Id(dish))));
        Assert.Equal("image/webp", (await kit.SendAsync(HttpMethod.Get, MenuUrl(target, $"/items/{Id(copied)}/image"), manager)).ContentType);
        // The new menu is never overwritten.
        await kit.RefusedAsync(HttpStatusCode.Conflict, "menu_not_empty", HttpMethod.Post, MenuUrl(target, "/copy"), manager, new { sourceOutletId = outlet, vegetarianConfirmed = true });
    }

    [Fact]
    public async Task ACopy_NeedsAnEmptyTarget_ASource_AndBothOutlets()
    {
        var world = await CreateAsync();
        var (kit, outlet, owner) = (world.Kit, world.Outlet, world.Owner);
        await world.AddAsync(Dish(world.Category));
        var target = await kit.AddOutletAsync(world.Business, owner, name: "Second");
        object From(string source, bool vegetarianConfirmed = true) => new { sourceOutletId = source, vegetarianConfirmed };
        Task RefusedAsync(HttpStatusCode status, string code, FoodUser user, string to, object? body) => kit.RefusedAsync(status, code, HttpMethod.Post, MenuUrl(to, "/copy"), user, body);
        await RefusedAsync(HttpStatusCode.BadRequest, "vegetarian_confirmation_required", owner, target, From(outlet, false));
        await RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", owner, target, From(target));
        await RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", owner, target, null);
        await RefusedAsync(HttpStatusCode.Conflict, "menu_source_empty", owner, target, From(await kit.AddOutletAsync(world.Business, owner, name: "Third")));

        // A manager of one of the two, in both directions, and an outlet of somebody else also for an owner.
        var other = await CreateAsync();
        await other.AddAsync(Dish(other.Category));
        foreach (var assigned in new[] { outlet, target })
            await RefusedAsync(HttpStatusCode.NotFound, "outlet_not_found", (await kit.MemberAsync(world.Business, "manager", assigned)).User, target, From(outlet));
        await RefusedAsync(HttpStatusCode.Forbidden, "permission_denied", (await kit.MemberAsync(world.Business, "kitchen_staff", outlet, target)).User, target, From(outlet));
        await RefusedAsync(HttpStatusCode.NotFound, "outlet_not_found", owner, target, From(other.Outlet));
        await kit.RefusedAsync(HttpStatusCode.NotFound, "menu_not_found", HttpMethod.Get, MenuUrl(target), owner);

        // An empty menu is a possible target. Its version goes on, so nobody confuses the two.
        await kit.CreateMenuAsync(target, owner);
        Assert.Equal("n1-2", (await kit.OkAsync(HttpMethod.Post, MenuUrl(target, "/copy"), owner, From(outlet))).GetProperty("version").GetString());
    }

    [Fact]
    public async Task ACopy_ThatFails_LeavesNeitherAMenuNorAFile()
    {
        var world = await CreateAsync();
        var (kit, outlet, owner) = (world.Kit, world.Outlet, world.Owner);
        foreach (var name in new[] { "First", "Second" }) await kit.SetImageAsync(outlet, owner, Id(await world.AddAsync(Dish(world.Category, name))));
        var target = await kit.AddOutletAsync(world.Business, owner, name: "Second");
        var files = factory.FoodImages.Keys.Order().ToArray();
        factory.FoodImages.WritesLeft = 3; // the second picture fails at its second file
        try
        {
            await kit.RefusedAsync(HttpStatusCode.ServiceUnavailable, "image_storage_unavailable", HttpMethod.Post, MenuUrl(target, "/copy"), owner, new { sourceOutletId = outlet, vegetarianConfirmed = true });
        }
        finally { factory.FoodImages.WritesLeft = null; }
        Assert.Equal(files, factory.FoodImages.Keys.Order());
        await kit.RefusedAsync(HttpStatusCode.NotFound, "menu_not_found", HttpMethod.Get, MenuUrl(target), owner);
        // A picture whose file is missing does not stop the copy.
        await factory.FoodImages.DeleteAsync(FoodImageKeys.FileOf(factory.Food.Stored.Menus.Items.Values.First(row => row.Outlet.ToString() == outlet).Item.Item.ImageKey!, FoodImageSize.Large));
        await kit.OkAsync(HttpMethod.Post, MenuUrl(target, "/copy"), owner, new { sourceOutletId = outlet, vegetarianConfirmed = true });
        Assert.Single(Property(await kit.MenuAsync(target), "items").EnumerateArray(), item => Property(item, "imageUrl").ValueKind == JsonValueKind.String);
    }
}
