using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The menu service on MySQL: what is stored, people working on one menu at the same time, and commands that fail half way. In a race both calls wait for
/// the lock on the outlet before either of them gets it.
/// </summary>
public sealed class FoodMenuServiceMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    private sealed record World(FoodHost Host, Guid Business, FoodCaller Owner, FoodCaller Kitchen, Guid Outlet, FoodMenuCategory Category) : IAsyncDisposable
    {
        public Task<FoodMenu> MenuAsync(Guid? outlet = null) => Host.Menus(service => service.GetAsync(Owner, outlet ?? Outlet));
        public Task<FoodMenuItem> AddAsync(string name) => Host.Menus(service => service.AddItemAsync(Owner, Outlet, Dish(Category.Id, name)));
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private async Task<World> CreateAsync()
    {
        var host = await FoodHost.CreateAsync(fixture);
        var (business, owner, outlet) = await host.OpenAsync();
        var kitchen = await host.AddMemberAsync(outlet.BusinessId, FoodMemberRole.KitchenStaff, outlet.Id);
        var caller = FoodHost.CallerOf(owner.UserId);
        await host.Menus(service => service.CreateAsync(caller, outlet.Id));
        var category = await host.Menus(service => service.AddCategoryAsync(caller, outlet.Id, new FoodMenuCategoryInput("Starters", null, true)));
        return new World(host, business.Business.Id, caller, FoodHost.CallerOf(kitchen.UserId), outlet.Id, category);
    }

    /// <summary>With two sizes and a group of two.</summary>
    private static FoodMenuItemInput Dish(Guid category, string name, long price = 10000) => new(category, name, "Fresh", true, true, null,
        [new(null, "Half", price), new(null, "Full", price * 2)], [new(null, "Dips", 0, 2, [new(null, "Mint", 0), new(null, "Tamarind", 500)])]);

    /// <summary>The same dish as a form sends it back.</summary>
    private static FoodMenuItemInput Same(FoodMenuItem details)
    {
        var item = details.Item;
        return new FoodMenuItemInput(item.CategoryId, item.Name, item.Description, item.IsActive, true, item.HasSizes ? null : item.Variants[0].Price.MinorUnits,
            item.HasSizes ? [.. item.Variants.Select(variant => new FoodVariantInput(variant.Id, variant.Name!, variant.Price.MinorUnits))] : [],
            [.. item.AddOnGroups.Select(group => new FoodAddOnGroupInput(group.Id, group.Name, group.MinChoices, group.MaxChoices,
                [.. group.AddOns.Select(addOn => new FoodAddOnInput(addOn.Id, addOn.Name, addOn.Price.MinorUnits))]))]);
    }

    private static readonly long[] Prices = [1000, 3000];
    private static readonly string[] PossibleOutcomes = ["ok menu_category_not_empty", "food_request_invalid ok"];

    private static string Row(Guid outlet) => $"SELECT 1 FROM `food_outlets` WHERE `Id` = '{outlet}'";

    /// <summary>Everything that a record of this kind compares by reference.</summary>
    private static string Text(FoodMenu menu) => System.Text.Json.JsonSerializer.Serialize(menu);

    [Fact]
    public async Task ADish_IsReadAsItWasSaved_AndRemovedPartsAreKeptAsDeleted()
    {
        await using var world = await CreateAsync();
        var (host, owner, outlet) = (world.Host, world.Owner, world.Outlet);
        var created = await world.AddAsync("समोसा");
        var read = await host.Menus(service => service.GetItemAsync(owner, outlet, created.Item.Id));
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(created), System.Text.Json.JsonSerializer.Serialize(read));

        // Swap the sizes, delete one add-on, add another, change to one price afterwards.
        var input = Same(read);
        var changed = await host.Menus(service => service.UpdateItemAsync(owner, outlet, created.Item.Id,
            input with { Variants = [input.Variants[1] with { Name = "Half" }, input.Variants[0] with { Name = "Full" }], AddOnGroups = [input.AddOnGroups[0] with { AddOns = [input.AddOnGroups[0].AddOns[1], new(null, "Garlic", 700)] }] }, read.ETag));
        read = await host.Menus(service => service.GetItemAsync(owner, outlet, created.Item.Id));
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(changed), System.Text.Json.JsonSerializer.Serialize(read));
        Assert.Equal([("Half", 20000L), ("Full", 10000L)], read.Item.Variants.Select(variant => (variant.Name!, variant.Price.MinorUnits)));
        Assert.Equal(["Tamarind", "Garlic"], read.Item.AddOnGroups[0].AddOns.Select(addOn => addOn.Name));

        foreach (var price in new[] { 500, 600 }) // to one price, then another one: there is always exactly one
            read = await host.Menus(service => service.UpdateItemAsync(owner, outlet, created.Item.Id, Same(read) with { PriceMinor = price, Variants = [], AddOnGroups = [] }, read.ETag));
        Assert.Equal([["Full", "1"], ["Half", "1"], ["none", "0"]],
            await host.RowsAsync($"SELECT COALESCE(`Name`, 'none'), CAST(`DeletedAtUtc` IS NOT NULL AS CHAR) FROM `food_item_variants` WHERE `ItemId` = '{created.Item.Id}' ORDER BY COALESCE(`Name`, 'zzz')"));
        Assert.Equal([["1", "3"]], await host.RowsAsync("SELECT CAST(COUNT(DISTINCT g.`Id`) AS CHAR), CAST(COUNT(a.`Id`) AS CHAR) FROM `food_addon_groups` g JOIN `food_addons` a ON a.`GroupId` = g.`Id` " +
            $"WHERE g.`ItemId` = '{created.Item.Id}' AND g.`DeletedAtUtc` IS NOT NULL"));
        Assert.Equal([[owner.Actor.UserId.ToString(), "vegetarian"]], await host.RowsAsync($"SELECT `DietaryConfirmedByUserId`, `DietaryMark` FROM `food_menu_items` WHERE `Id` = '{created.Item.Id}'"));
        string[] audit = ["food.menu.item_create Succeeded", .. Enumerable.Repeat("food.menu.item_update Succeeded", 3)];
        Assert.Equal(audit, await host.AuditAsync(created.Item.Id));
    }

    [Fact]
    public async Task KitchenAndManager_AtTheSameTime_BothSucceed_AndKeepEachOther()
    {
        await using var world = await CreateAsync();
        var host = world.Host;
        var dish = await world.AddAsync("Samosa");
        var half = dish.Item.Variants[0].Id;
        var outcomes = await host.RaceAsync(Row(world.Outlet),
            () => host.Menus(service => service.UpdateItemAsync(world.Owner, world.Outlet, dish.Item.Id, Same(dish) with { Name = "Kachori" }, dish.ETag)),
            () => host.Menus(service => service.SetAvailabilityAsync(world.Kitchen, world.Outlet, dish.Item.Id, MenuPart.Variant, half, true, dish.AvailabilityETag)));
        Assert.Equal(["ok", "ok"], outcomes);
        var stored = Assert.Single((await world.MenuAsync()).Items);
        Assert.Equal(("Kachori", 2L, 2L), (stored.Item.Name, stored.Version, stored.AvailabilityVersion));
        Assert.Equal([true, false], stored.Item.Variants.Select(variant => variant.SoldOutAtUtc is not null));
    }

    [Fact]
    public async Task TwoManagers_OnOneDish_OneWins_AndTheDishIsNeverMixed()
    {
        await using var world = await CreateAsync();
        var host = world.Host;
        var dish = await world.AddAsync("Samosa");
        var outcomes = await host.RaceAsync(Row(world.Outlet), [.. Prices.Select(price => (Func<Task>)(() => host.Menus(service =>
            service.UpdateItemAsync(world.Owner, world.Outlet, dish.Item.Id, Dish(world.Category.Id, $"Price {price}", price), dish.ETag))))]);
        Assert.Equal(["ok", "version_mismatch"], outcomes.Order());
        var stored = Assert.Single((await world.MenuAsync()).Items).Item;
        var winner = outcomes[0] == "ok" ? 1000L : 3000L;
        Assert.Equal(($"Price {winner}", winner, winner * 2, 2), (stored.Name, stored.Variants[0].Price.MinorUnits, stored.Variants[1].Price.MinorUnits, stored.Variants.Count));
    }

    [Fact]
    public async Task RacesAboutTheSetOfRecords_AreDecidedOneAfterTheOther()
    {
        await using var world = await CreateAsync();
        var host = world.Host;
        // The same name twice.
        Assert.Equal(["menu_name_taken", "ok"], (await host.RaceAsync(Row(world.Outlet), () => world.AddAsync("Samosa"), () => world.AddAsync("SAMOSA"))).Order());
        // A dish into a category that is being deleted, and the other way round: never a dish in a deleted category.
        var mains = await host.Menus(service => service.AddCategoryAsync(world.Owner, world.Outlet, new FoodMenuCategoryInput("Mains", null, true)));
        var outcomes = await host.RaceAsync(Row(world.Outlet),
            () => host.Menus(service => service.AddItemAsync(world.Owner, world.Outlet, Dish(mains.Id, "Dal"))),
            () => host.Menus(service => service.DeleteCategoryAsync(world.Owner, world.Outlet, mains.Id, mains.ETag)));
        Assert.Contains(string.Join(' ', outcomes), PossibleOutcomes);
        // The last place under the limit.
        await FillAsync(world, MenuLimits.Items - 1);
        Assert.Equal(["menu_limit_reached", "ok"], (await host.RaceAsync(Row(world.Outlet), () => world.AddAsync("One"), () => world.AddAsync("Two"))).Order());
        Assert.Equal(MenuLimits.Items, (await world.MenuAsync()).Items.Count);
        // Two orders of the same menu.
        var menu = await world.MenuAsync();
        Guid[] ids = [.. menu.Categories.Select(category => category.Id)];
        Assert.Equal(["ok", "version_mismatch"], (await host.RaceAsync(Row(world.Outlet), [.. new[] { ids, [.. ids.Reverse()] }.Select(order =>
            (Func<Task>)(() => host.Menus(service => service.OrderCategoriesAsync(world.Owner, world.Outlet, order, menu.Head.ETag))))])).Order());
    }

    /// <summary>Until the menu has this many dishes, with plain SQL.</summary>
    private static async Task FillAsync(World world, int count)
    {
        var missing = count - (await world.MenuAsync()).Items.Count;
        var items = Enumerable.Range(1, missing).Select(number => (Id: Guid.NewGuid(), Name: $"Filler {number}")).ToArray();
        static string Values(string insert) => insert[(insert.IndexOf("VALUES", StringComparison.Ordinal) + 6)..];
        static string Many(IEnumerable<string> inserts) => inserts.Aggregate((all, next) => $"{all},{Values(next)}");
        await world.Host.ExecuteAsync(Many(items.Select(item => FoodMenuSchemaMySqlTests.Item(item.Id, world.Outlet, world.Category.Id, item.Name, world.Owner.Actor.UserId))));
        await world.Host.ExecuteAsync(Many(items.Select(item => FoodMenuSchemaMySqlTests.Variant(item.Id, null))));
    }

    [Fact]
    public async Task ReadingAFullMenu_TakesFewStatements_AndNoLock()
    {
        await using var world = await CreateAsync();
        await world.AddAsync("Samosa");
        await FillAsync(world, MenuLimits.Items);
        world.Host.Sql.Clear();
        Assert.Equal(MenuLimits.Items, (await world.MenuAsync()).Items.Count);
        var menuStatements = world.Host.Sql.Where(sql => sql.Contains("`food_menu", StringComparison.Ordinal)).ToArray();
        Assert.Equal(6, menuStatements.Length); // one for each table, however long the menu is
        Assert.DoesNotContain(world.Host.Sql, sql => sql.Contains("FOR UPDATE", StringComparison.Ordinal) || sql.Contains("FOR SHARE", StringComparison.Ordinal));
    }

    /// <summary>A change that is saved between two queries of a reader is either completely in the answer or not at all.</summary>
    [Fact]
    public async Task AReader_NeverSeesHalfAChange()
    {
        await using var world = await CreateAsync();
        var dish = await world.AddAsync("Samosa");
        await using var writer = await FoodHost.CreateAsync(fixture);
        var changed = 0;
        world.Host.Executing = sql =>
        {
            if (!sql.Contains("FROM `food_item_variants`", StringComparison.Ordinal) || Interlocked.Exchange(ref changed, 1) == 1) return;
            // After the dish was read and before its sizes are.
            Task.Run(() => writer.Menus(service => service.UpdateItemAsync(world.Owner, world.Outlet, dish.Item.Id, Dish(world.Category.Id, "Changed", 900), dish.ETag))).GetAwaiter().GetResult();
        };
        var seen = Assert.Single((await world.MenuAsync()).Items).Item;
        Assert.Equal((1, "Samosa", 10000L, 2), (changed, seen.Name, seen.Variants[0].Price.MinorUnits, seen.Variants.Count));
        var next = Assert.Single((await world.MenuAsync()).Items).Item;
        Assert.Equal(("Changed", 900L), (next.Name, next.Variants[0].Price.MinorUnits));
    }

    // ---- copying ----

    private static async Task<Guid> SecondOutletAsync(World world) => (await world.Host.AddOutletAsync(world.Business, OutletKind.CloudKitchen)).Id;

    private static string[] FilesOf(string key) => [FoodImageKeys.FileOf(key, FoodImageSize.Large), FoodImageKeys.FileOf(key, FoodImageSize.Small)];

    private static FoodImageUpload Picture() => new(new MemoryStream(FoodMenuApiKit.Png), FoodMenuApiKit.Png.Length, "image/png");

    [Fact]
    public async Task ACopyThatFailsAnywhere_ChangesNothing_AndLeavesNoFile()
    {
        await using var world = await CreateAsync();
        var (host, owner) = (world.Host, world.Owner);
        var dish = await world.AddAsync("Samosa");
        await host.Menus(service => service.SetImageAsync(owner, world.Outlet, dish.Item.Id, Picture(), dish.ETag));
        var source = Text(await world.MenuAsync());
        var target = await SecondOutletAsync(world);
        var files = host.Images.Keys.ToArray();
        // EF Core sends the rows of a save in several statements; each of these tables is hit once.
        foreach (var table in new[] { "food_menus", "food_menu_categories", "food_menu_items", "food_item_variants", "food_addon_groups", "food_addons", "admin_audit_events" })
        {
            var failed = false;
            host.Executing = sql =>
            {
                if (failed || !sql.Contains($"INSERT INTO `{table}`", StringComparison.Ordinal)) return;
                failed = true;
                throw new InvalidOperationException("Simulated failure.");
            };
            await Assert.ThrowsAnyAsync<Exception>(() => host.Menus(service => service.CopyAsync(owner, target, world.Outlet, true)));
            Assert.True(failed, table);
            host.Executing = null;
            await FoodHost.RefusedAsync("menu_not_found", 404, () => world.MenuAsync(target));
            Assert.Equal(files, host.Images.Keys);
        }
        Assert.Equal([["0"]], await host.RowsAsync($"SELECT CAST(COUNT(*) AS CHAR) FROM `food_menu_items` WHERE `OutletId` = '{target}'"));
        Assert.Equal(source, Text(await world.MenuAsync()));

        await host.Menus(service => service.CopyAsync(owner, target, world.Outlet, true));
        var copy = await world.MenuAsync(target);
        Assert.Equal(source, Text(await world.MenuAsync()));
        Assert.Equal(["Samosa"], copy.Items.Select(item => item.Item.Name));
        Assert.Equal(4, host.Images.Keys.Count);
        Assert.Equal(FilesOf(copy.Items[0].Item.ImageKey!), host.Images.Keys.Except(files).Order());
    }

    [Fact]
    public async Task TwoCopiesIntoOneOutlet_OneWins_AndNoFileIsLeftBehind()
    {
        await using var world = await CreateAsync();
        var (host, owner) = (world.Host, world.Owner);
        var dish = await world.AddAsync("Samosa");
        var target = await SecondOutletAsync(world);
        // Both pass the first check before either copies.
        await host.Menus(service => service.SetImageAsync(owner, world.Outlet, dish.Item.Id, Picture(), dish.ETag));
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => FoodHost.OutcomeAsync(() => host.Menus(service => service.CopyAsync(owner, target, world.Outlet, true)))));
        Assert.Equal(["menu_not_empty", "ok"], outcomes.Order());
        Assert.Single((await world.MenuAsync(target)).Items);
        Assert.Equal(4, host.Images.Keys.Count);
    }

    [Fact]
    public async Task CopiesInBothDirections_DoNotBlockEachOther()
    {
        await using var world = await CreateAsync();
        var (host, owner) = (world.Host, world.Owner);
        await world.AddAsync("Samosa");
        var target = await SecondOutletAsync(world);
        var (first, second) = world.Outlet.CompareTo(target) < 0 ? (world.Outlet, target) : (target, world.Outlet);
        // Both outlets are locked in one order, whatever is copied where: while a copy waits for the first one, the second is free.
        foreach (var (to, from, expected) in new[] { (target, world.Outlet, "ok"), (world.Outlet, target, "menu_not_empty") })
        {
            await using var holder = await host.ConnectAsync();
            await using var transaction = await holder.BeginTransactionAsync();
            await ShopMigrationKit.ExecuteAsync(holder, transaction, Row(first) + " FOR UPDATE");
            var copy = Task.Run(() => FoodHost.OutcomeAsync(() => host.Menus(service => service.CopyAsync(owner, to, from, true))));
            await host.WaitForWaitersAsync(1);
            await ShopMigrationKit.ExecuteAsync(holder, transaction, Row(second) + " FOR UPDATE NOWAIT");
            await transaction.RollbackAsync();
            Assert.Equal(expected, await copy);
        }
    }

    [Fact]
    public async Task APictureReplacedDuringACopy_StopsTheCopy()
    {
        await using var world = await CreateAsync();
        var (host, owner) = (world.Host, world.Owner);
        var dish = await world.AddAsync("Samosa");
        dish = await host.Menus(service => service.SetImageAsync(owner, world.Outlet, dish.Item.Id, Picture(), dish.ETag));
        var target = await SecondOutletAsync(world);
        await using var writer = await FoodHost.CreateAsync(fixture);
        var checks = 0;
        host.Executing = sql =>
        {
            // The second transaction of the copy, after the files were copied and before anything is locked.
            if (!sql.Contains("FROM `food_businesses`", StringComparison.Ordinal) || !sql.Contains("FOR SHARE", StringComparison.Ordinal) || Interlocked.Increment(ref checks) != 2) return;
            Task.Run(() => writer.Menus(service => service.SetImageAsync(owner, world.Outlet, dish.Item.Id, Picture(), dish.ETag))).GetAwaiter().GetResult();
        };
        await FoodHost.RefusedAsync("menu_changed", 409, () => host.Menus(service => service.CopyAsync(owner, target, world.Outlet, true)));
        host.Executing = null;
        await FoodHost.RefusedAsync("menu_not_found", 404, () => world.MenuAsync(target));
        Assert.Equal(FilesOf(dish.Item.ImageKey!), host.Images.Keys.Order()); // the copy that was made of it is gone; the new one is in the writer's storage
    }

    // ---- pictures ----

    [Fact]
    public async Task APicture_WhoseChangeFails_IsDeleted_ButNotIfTheResultIsUnknown()
    {
        await using var world = await CreateAsync();
        var (host, owner) = (world.Host, world.Owner);
        var dish = await world.AddAsync("Samosa");
        Task<FoodMenuItem> SetAsync() => host.Menus(service => service.SetImageAsync(owner, world.Outlet, dish.Item.Id, Picture(), dish.ETag));
        host.Executing = sql => { if (sql.Contains("UPDATE `food_menu_items`", StringComparison.Ordinal)) throw new InvalidOperationException("Simulated failure."); };
        await Assert.ThrowsAnyAsync<Exception>(SetAsync);
        host.Executing = null;
        Assert.Empty(host.Images.Keys);

        // The connection breaks during the commit of the change itself: the dish may use the file.
        var commits = 0;
        host.Committing = connection => { if (++commits == 2) connection.Close(); };
        await FoodHost.RefusedAsync("food_outcome_unknown", 503, SetAsync);
        host.Committing = null;
        Assert.Equal(2, host.Images.Keys.Count);
    }
}
