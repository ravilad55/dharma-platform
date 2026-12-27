using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Dharma.Infrastructure.Media;
using Dharma.Infrastructure.Persistence;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Dharma.Tests.Food;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The public catalogue on MySQL: partners and administrators change their data with the real services, and customers read them through the real customer
/// API. Each test has a host of its own, and so an empty copy of the data.
/// </summary>
public sealed class FoodCatalogueMySqlTests(FoodFixture fixture, ITestOutputHelper output) : IClassFixture<FoodFixture>
{
    private const string Url = "/api/v1/food/outlets";

    private sealed record Place(Guid Business, Guid Outlet, FoodCaller Owner, FoodMenuCategory Category, FoodMenuItem Dish);

    /// <summary>An open outlet with a published menu of one dish.</summary>
    private static async Task<Place> PublishAsync(FoodHost host, bool publish = true)
    {
        var (business, member, outlet) = await host.OpenAsync();
        var owner = FoodHost.CallerOf(member.UserId);
        await host.Menus(service => service.CreateAsync(owner, outlet.Id));
        var category = await host.Menus(service => service.AddCategoryAsync(owner, outlet.Id, new FoodMenuCategoryInput("Thalis", null, true)));
        var dish = await host.Menus(service => service.AddItemAsync(owner, outlet.Id, Dish(category.Id, "Thali")));
        var place = new Place(business.Business.Id, outlet.Id, owner, category, dish);
        if (publish) await host.Menus(async service => await service.PublishAsync(owner, outlet.Id, (await service.GetAsync(owner, outlet.Id)).Head.ETag));
        return place;
    }

    private static FoodMenuItemInput Dish(Guid category, string name, int least = 0) => new(category, name, "Fresh", true, true, null,
        [new(null, "Half", 15050), new(null, "Full", 26000)], [new(null, "Bread", least, 1, [new(null, "Roti", 0), new(null, "Naan", 4000)])]);

    private CatalogueHost Customers(IFoodImageStorage? images = null) => new(null, fixture.Database.Name) { Images = images };

    private static async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode < 500, text);
        return (response.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
    }

    private static async Task<Guid[]> ListedAsync(HttpClient client) =>
        [.. (await GetAsync(client, Url + "?pageSize=50")).Body.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())];

    [Fact]
    public async Task CustomersSeeWhatPartnersPublished_WithoutAnythingInternal()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var place = await PublishAsync(host);
        var closure = await host.Outlets(async service => await service.AddClosureAsync(host.AsAdmin, place.Outlet, DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(2), "Family wedding",
            (await service.GetAsync(host.AsAdmin, place.Outlet))!.ETag));
        Assert.Single(closure.Closures);
        await host.Menus(service => service.SetAvailabilityAsync(place.Owner, place.Outlet, place.Dish.Item.Id, MenuPart.Variant, place.Dish.Item.Variants[0].Id, true, place.Dish.AvailabilityETag));
        await using var api = Customers();
        var client = api.CreateClient();

        Assert.Contains(place.Outlet, await ListedAsync(client));
        var outlet = (await GetAsync(client, $"{Url}/{place.Outlet}")).Body;
        Assert.Equal(("Annapurna Kothrud", "10012345678901", "available", "pin_required"), (outlet.GetProperty("name").GetString(), outlet.GetProperty("fssaiNumber").GetString(),
            outlet.GetProperty("takeaway").GetString(), outlet.GetProperty("delivery").GetString()));
        Assert.True(outlet.GetProperty("opening").GetProperty("isOpen").GetBoolean());
        Assert.Equal(JsonValueKind.Object, outlet.GetProperty("closure").ValueKind);
        var menu = (await GetAsync(client, $"{Url}/{place.Outlet}/menu")).Body;
        var sizes = menu.GetProperty("categories")[0].GetProperty("items")[0].GetProperty("sizes");
        Assert.Equal([(15050L, true), (26000L, false)], sizes.EnumerateArray().Select(size => (size.GetProperty("priceMinor").GetInt64(), size.GetProperty("isSoldOut").GetBoolean())));
        var dish = (await GetAsync(client, $"{Url}/{place.Outlet}/menu/items/{place.Dish.Item.Id}")).Body;
        Assert.Equal(["Roti", "Naan"], dish.GetProperty("addOnGroups")[0].GetProperty("addOns").EnumerateArray().Select(addOn => addOn.GetProperty("name").GetString()));

        var everything = outlet.GetRawText() + menu.GetRawText() + dish.GetRawText();
        foreach (var secret in new[] { "Family wedding", "+912012345679", "+912012345678", "kitchen@example.com", "27ABCDE1234F1Z5", "18.507351", "73.807650", "Annapurna Foods LLP", "2040-12-31",
                     place.Business.ToString(), place.Owner.Actor.UserId.ToString(), host.Admin.UserId.ToString() })
            Assert.DoesNotContain(secret, everything, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EachConditionOfThePublicList_HidesTheOutletOnEveryPath()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var control = await PublishAsync(host);
        // Every dish gets a real picture, uploaded by its partner.
        async Task PhotographAsync(Place place)
        {
            var dish = await host.Menus(service => service.GetItemAsync(place.Owner, place.Outlet, place.Dish.Item.Id));
            var upload = FoodPhotos.JpegWithEverything(800, 600);
            await host.Menus(service => service.SetImageAsync(place.Owner, place.Outlet, place.Dish.Item.Id, new FoodImageUpload(new MemoryStream(upload), upload.Length, "image/jpeg"), dish.ETag));
        }
        await PhotographAsync(control);
        string Of(string table, Place place, string key = "OutletId") => $"UPDATE `{table}` SET {{0}} WHERE `{key}` = '{(key == "OrganizationId" ? place.Business : place.Outlet)}'";
        async Task<Place> Changed(string table, string key, string set)
        {
            var place = await PublishAsync(host);
            await PhotographAsync(place);
            await host.ExecuteAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, Of(table, place, key), set));
            return place;
        }

        var hidden = new Dictionary<string, Place>
        {
            ["draft menu"] = await PublishAsync(host, publish: false),
            ["suspended business"] = await Changed("food_businesses", "OrganizationId", "`Status` = 'Suspended'"),
            ["deactivated outlet"] = await Changed("food_outlets", "Id", "`Status` = 'Deactivated'"),
            ["expired licence"] = await Changed("food_outlets", "Id", "`FssaiExpiresOn` = DATE_SUB(UTC_DATE(), INTERVAL 2 DAY)"),
            ["no active dish"] = await Changed("food_menu_items", "OutletId", "`IsActive` = 0"),
            ["no active category"] = await Changed("food_menu_categories", "OutletId", "`IsActive` = 0"),
            ["dishes deleted"] = await Changed("food_menu_items", "OutletId", "`DeletedAtUtc` = UTC_TIMESTAMP(6)")
        };
        // An active outlet without a verified licence cannot even be stored.
        var refused = await Assert.ThrowsAsync<MySqlConnector.MySqlException>(() => Changed("food_outlets", "Id",
            "`FssaiNumber` = NULL, `FssaiExpiresOn` = NULL, `FssaiVerifiedAtUtc` = NULL, `FssaiVerifiedByUserId` = NULL"));
        Assert.Contains("CK_food_outlets_licence_status", refused.Message, StringComparison.Ordinal);
        var shown = new Dictionary<string, Place>
        {
            ["control"] = control,
            ["paused"] = await Changed("food_outlets", "Id", "`PausedAtUtc` = UTC_TIMESTAMP(6)"),
            ["dine-in only"] = await Changed("food_outlets", "Id", "`OffersDineIn` = 1, `OffersTakeaway` = 0, `OffersDelivery` = 0"),
            ["no hours"] = await PublishAsync(host)
        };
        await host.ExecuteAsync($"DELETE FROM `food_outlet_hours` WHERE `OutletId` = '{shown["no hours"].Outlet}'");
        // Its last owner can no longer sign in: that changes nothing for customers.
        await host.DeactivateAsync(control.Owner.Actor.UserId);

        await PhotographAsync(hidden["draft menu"]);
        await PhotographAsync(shown["no hours"]);
        await using var api = Customers(host.Images);
        var client = api.CreateClient();
        var listed = await ListedAsync(client);
        async Task<HttpStatusCode> PictureAsync(Guid outlet, Guid dish)
        {
            using var response = await client.GetAsync($"{Url}/{outlet}/menu/items/{dish}/image?size=small");
            if (response.IsSuccessStatusCode) Assert.True(ProcessedWebP.Is(await response.Content.ReadAsByteArrayAsync(), FoodImageSize.Small));
            return response.StatusCode;
        }
        foreach (var (name, place) in shown)
        {
            Assert.Equal((name, HttpStatusCode.OK), (name, await PictureAsync(place.Outlet, place.Dish.Item.Id)));
            Assert.True(listed.Contains(place.Outlet), name);
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(client, $"{Url}/{place.Outlet}/menu")).Status);
        }
        foreach (var (name, place) in hidden)
        {
            Assert.False(listed.Contains(place.Outlet), name);
            foreach (var path in new[] { "", "/menu", $"/menu/items/{place.Dish.Item.Id}" })
                Assert.True((await GetAsync(client, $"{Url}/{place.Outlet}{path}")).Status == HttpStatusCode.NotFound, name + path);
            Assert.Equal((name, HttpStatusCode.NotFound), (name, await PictureAsync(place.Outlet, place.Dish.Item.Id)));
        }
        // A dish through another outlet.
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(client, $"{Url}/{control.Outlet}/menu/items/{shown["paused"].Dish.Item.Id}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, await PictureAsync(control.Outlet, shown["paused"].Dish.Item.Id));
        // A picture that is taken away is gone at once: the file is deleted, whatever the catalogue still remembers.
        var paused = shown["paused"];
        var changed = await host.Menus(service => service.GetItemAsync(paused.Owner, paused.Outlet, paused.Dish.Item.Id));
        await host.Menus(service => service.RemoveImageAsync(paused.Owner, paused.Outlet, paused.Dish.Item.Id, changed.ETag));
        Assert.Equal(HttpStatusCode.NotFound, await PictureAsync(paused.Outlet, paused.Dish.Item.Id));
    }

    [Fact]
    public async Task AChangeInTheOtherProcess_IsSeenAfterAtMost30Seconds()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var place = await PublishAsync(host);
        var clock = new FoodClock { Now = DateTimeOffset.UtcNow };
        var source = new CachedSource(this, clock);
        var catalogue = new FoodCatalogue(source, new UnavailableFoodImageStorage(), clock);
        Assert.NotNull(await catalogue.FindMenuAsync(place.Outlet, default));
        await host.Menus(async service => await service.UnpublishAsync(place.Owner, place.Outlet, (await service.GetAsync(place.Owner, place.Outlet)).Head.ETag));
        clock.Now = clock.Now.Value.AddSeconds(29);
        Assert.NotNull(await catalogue.FindMenuAsync(place.Outlet, default));
        clock.Now = clock.Now.Value.AddSeconds(1);
        Assert.Null(await catalogue.FindMenuAsync(place.Outlet, default));
        Assert.Null(await catalogue.FindOutletAsync(place.Outlet, null, default));
    }

    /// <summary>The database and the domain must agree on what can be ordered.</summary>
    [Fact]
    public async Task TheQueryForOrderableDishes_AgreesWithTheDomain()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var places = new Dictionary<string, (Place Place, bool Orderable)>();
        async Task Case(string name, bool orderable, params string[] changes)
        {
            var place = await PublishAsync(host);
            await host.Menus(service => service.UpdateItemAsync(place.Owner, place.Outlet, place.Dish.Item.Id, Dish(place.Category.Id, "Thali", least: 1), place.Dish.ETag));
            var item = $"`ItemId` = '{place.Dish.Item.Id}' AND `DeletedAtUtc` IS NULL";
            foreach (var change in changes)
                await host.ExecuteAsync(change.Replace("{item}", item, StringComparison.Ordinal).Replace("{id}", place.Dish.Item.Id.ToString(), StringComparison.Ordinal));
            places[name] = (place, orderable);
        }

        const string addOns = "UPDATE `food_addons` SET `SoldOutAtUtc` = UTC_TIMESTAMP(6) WHERE `GroupId` IN (SELECT `Id` FROM `food_addon_groups` WHERE {item})";
        await Case("all available", true);
        await Case("dish sold out", false, "UPDATE `food_menu_items` SET `SoldOutAtUtc` = UTC_TIMESTAMP(6) WHERE `Id` = '{id}'");
        await Case("one size left", true, "UPDATE `food_item_variants` SET `SoldOutAtUtc` = UTC_TIMESTAMP(6) WHERE {item} AND `Name` = 'Half'");
        await Case("no size left", false, "UPDATE `food_item_variants` SET `SoldOutAtUtc` = UTC_TIMESTAMP(6) WHERE {item}");
        await Case("one add-on left", true, addOns + " AND `Name` = 'Roti'");
        await Case("no add-on left", false, addOns);
        await Case("no add-on left, group optional", true, addOns, "UPDATE `food_addon_groups` SET `MinChoices` = 0 WHERE {item}");

        await using var context = Context();
        var outlets = (await Reader(context).ReadOutletsAsync(default)).ToDictionary(outlet => outlet.Id);
        foreach (var (name, (place, orderable)) in places)
        {
            var item = Assert.Single((await Reader(context).ReadMenuAsync(place.Outlet, default))!.Items).Item;
            Assert.True(orderable == item.IsOrderable && orderable == outlets[place.Outlet].HasOrderableDish, name);
        }
    }

    [Fact]
    public async Task TheAddressOfACloudKitchen_IsNotEvenRead_AndOneBrokenOutletHidesOnlyItself()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (kitchen, broken, restaurant) = (await PublishAsync(host), await PublishAsync(host), await PublishAsync(host));
        await host.ExecuteAsync($"UPDATE `food_outlets` SET `Kind` = 'CloudKitchen' WHERE `Id` = '{kitchen.Outlet}'");
        await host.ExecuteAsync($"UPDATE `food_outlets` SET `TimeZoneId` = 'Nowhere/City' WHERE `Id` = '{broken.Outlet}'");
        await using var context = Context();
        var log = new Messages();
        var outlets = await Reader(context, log).ReadOutletsAsync(default);
        Assert.Null(outlets.Single(outlet => outlet.Id == kitchen.Outlet).Address);
        Assert.Equal("1 Temple Road", outlets.Single(outlet => outlet.Id == restaurant.Outlet).Address!.Line1);
        Assert.DoesNotContain(outlets, outlet => outlet.Id == broken.Outlet);
        Assert.Contains(broken.Outlet.ToString(), Assert.Single(log.All), StringComparison.Ordinal);
        await host.ExecuteAsync($"UPDATE `food_outlets` SET `TimeZoneId` = 'Asia/Kolkata' WHERE `Id` = '{broken.Outlet}'");
    }

    /// <summary>From the partner's list to the customer's answer, through both hosts' real code, and without a trace in the log of the customer API.</summary>
    [Fact]
    public async Task ThePinCodesOfAPartner_DecideAboutDelivery_AndAreNeverLogged()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (place, other) = (await PublishAsync(host), await PublishAsync(host));
        await host.Outlets(async service => await service.SetDeliveryAreaAsync(place.Owner.Actor, place.Outlet, ["734001", "734002"], (await service.GetAsync(place.Owner, place.Outlet))!.ETag));
        var log = new Everything();
        await using var customers = Customers();
        await using var api = customers.WithWebHostBuilder(builder => builder.ConfigureLogging(logging => logging.AddProvider(log)));
        var client = api.CreateClient();
        async Task<string> Delivery(Guid outlet, string pin) => (await GetAsync(client, $"{Url}/{outlet}/serviceability?pin={pin}")).Body.GetProperty("delivery").GetString()!;

        Assert.Equal(["available", "available", "pin_not_served"], new[] { await Delivery(place.Outlet, "734001"), await Delivery(place.Outlet, "734002"), await Delivery(place.Outlet, "734003") });
        // The address of both is in 411038.
        Assert.Equal(["pin_not_served", "pin_not_served"], new[] { await Delivery(place.Outlet, "411038"), await Delivery(other.Outlet, "734001") });
        var (_, list) = await GetAsync(client, Url + "?pin=734001&deliversToPin=true&search=annapurna");
        Assert.Equal(place.Outlet, Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        await GetAsync(client, Url + "?pin=73400&search=annapurna");

        Assert.Contains(log.All, line => line.Contains("food_outlet_service_areas", StringComparison.Ordinal));
        Assert.All(log.All, line => Assert.DoesNotMatch("73400|annapurna", line));
    }

    /// <summary>1,000 copies of one outlet with ten dishes: the same three queries as for one. The times are only written to the output.</summary>
    [Fact]
    public async Task TheNumberOfQueries_DoesNotGrowWithTheOutlets_AndNothingIsWrittenOrLocked()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var place = await PublishAsync(host);
        await host.Outlets(async service => await service.SetDeliveryAreaAsync(place.Owner.Actor, place.Outlet, [.. Enumerable.Range(744001, 200).Select(code => $"{code}")], (await service.GetAsync(place.Owner, place.Outlet))!.ETag));
        for (var number = 2; number <= 10; number++) await host.Menus(service => service.AddItemAsync(place.Owner, place.Outlet, Dish(place.Category.Id, $"Dish {number}", least: 1)));
        async Task<(string[] Sql, int Count)> Read()
        {
            var statements = new Statements();
            await using var context = Context(statements);
            var watch = Stopwatch.StartNew();
            var outlets = await Reader(context).ReadOutletsAsync(default);
            output.WriteLine($"{outlets.Count} outlets read in {watch.ElapsedMilliseconds} ms");
            return ([.. statements.Sql], outlets.Count);
        }

        await Read();
        var few = await Read();
        await CopyAsync(host, place.Outlet, 999);
        var many = await Read();
        await Read();
        Assert.True(many.Count >= few.Count + 999);
        Assert.Equal(few.Sql.Length, many.Sql.Length);
        Assert.Equal(3, many.Sql.Count(sql => sql.StartsWith("SELECT", StringComparison.Ordinal)));
        Assert.All(many.Sql, sql => Assert.Matches(@"^(?:SELECT|SET SESSION innodb_lock_wait_timeout)\b", sql));
        Assert.All(many.Sql, sql => Assert.DoesNotMatch(@"FOR (?:UPDATE|SHARE)|ContactPhone|Latitude|Longitude|`Reason`|Note`|Submitted|Refus|ImageKey", sql));

        // One query for a PIN code, by its index, among 200,000 rows.
        var forPin = new Statements();
        await using (var context = Context(forPin))
        {
            var watch = Stopwatch.StartNew();
            Assert.Equal(1000, (await Reader(context).ReadServingAsync("744001", default)).Count);
            output.WriteLine($"1,000 outlets of one PIN code read in {watch.ElapsedMilliseconds} ms");
        }
        Assert.Single(forPin.Sql);
        var plan = Assert.Single(await host.RowsAsync("EXPLAIN FORMAT=TREE SELECT `OutletId` FROM `food_outlet_service_areas` WHERE `PostalCode` = '744001'"))[0];
        Assert.Contains("Covering index lookup on food_outlet_service_areas using IX_food_outlet_service_areas_PostalCode_OutletId", plan, StringComparison.Ordinal);

        await using var api = Customers();
        var client = api.CreateClient();
        await ListedAsync(client);
        var times = new List<double>();
        for (var run = 0; run < 20; run++)
        {
            var watch = Stopwatch.StartNew();
            await GetAsync(client, Url + "?search=anna&service=delivery&openNow=true&pin=744001&deliversToPin=true&page=3");
            times.Add(watch.Elapsed.TotalMilliseconds);
        }
        output.WriteLine($"List over {many.Count} kept outlets, median of 20: {times.Order().ElementAt(10):0.0} ms");
        // The other tests of this class share the database.
        await host.ExecuteAsync("UPDATE `food_outlets` SET `Status` = 'Deactivated' WHERE `Id` LIKE 'c0de%'");
    }

    /// <summary>The first eight digits of each id are replaced, so that the copies keep their relations.</summary>
    private static async Task CopyAsync(FoodHost host, Guid outlet, int copies)
    {
        var items = $"SELECT `Id` FROM `food_menu_items` WHERE `OutletId` = '{outlet}'";
        var groups = $"SELECT `Id` FROM `food_addon_groups` WHERE `ItemId` IN ({items})";
        foreach (var (table, filter) in new[]
                 {
                     ("food_outlets", $"`Id` = '{outlet}'"), ("food_outlet_hours", $"`OutletId` = '{outlet}'"), ("food_outlet_service_areas", $"`OutletId` = '{outlet}'"), ("food_menus", $"`OutletId` = '{outlet}'"),
                     ("food_menu_categories", $"`OutletId` = '{outlet}'"), ("food_menu_items", $"`OutletId` = '{outlet}'"), ("food_item_variants", $"`ItemId` IN ({items})"),
                     ("food_addon_groups", $"`ItemId` IN ({items})"), ("food_addons", $"`GroupId` IN ({groups})")
                 })
        {
            var columns = (await host.RowsAsync($"SELECT `COLUMN_NAME` FROM information_schema.COLUMNS WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = '{table}' AND `EXTRA` NOT LIKE '%GENERATED%'")).Select(row => row[0]).ToArray();
            var values = columns.Select(column => column is "Id" or "OutletId" or "CategoryId" or "ItemId" or "GroupId" ? $"CONCAT('c0de', LPAD(HEX(n), 4, '0'), SUBSTRING(t.`{column}`, 9))" : $"t.`{column}`");
            await host.ExecuteAsync($"INSERT INTO `{table}` ({string.Join(", ", columns.Select(column => $"`{column}`"))}) WITH RECURSIVE numbers AS (SELECT 1 AS n UNION ALL SELECT n + 1 FROM numbers WHERE n < {copies}) " +
                $"SELECT {string.Join(", ", values)} FROM numbers CROSS JOIN (SELECT * FROM `{table}` WHERE {filter}) t");
        }
    }

    private DharmaDbContext Context(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<DharmaDbContext>().UseMySql(fixture.Database.ConnectionString, ServerVersion.AutoDetect(fixture.Database.ConnectionString)).AddInterceptors(interceptors).Options);

    private static EfFoodCatalogueReader Reader(DharmaDbContext context, Messages? log = null, TimeProvider? clock = null)
    {
        var boundary = new EfTransactionBoundary(context);
        return new EfFoodCatalogueReader(context, new EfFoodMenuReader(new EfFoodMenuStore(context), boundary), boundary, clock ?? TimeProvider.System, log ?? new Messages());
    }

    /// <summary>The real copies with the lifetime of the real source, on a clock that the test moves.</summary>
    private sealed class CachedSource(FoodCatalogueMySqlTests tests, TimeProvider clock) : IFoodCatalogueSource
    {
        private readonly ShortLivedCopies<string, IReadOnlyList<CatalogueOutletSource>> outlets = new(clock, IFoodCatalogueSource.Lifetime, 1, _ => 0);
        private readonly ShortLivedCopies<Guid, FoodMenu?> menus = new(clock, IFoodCatalogueSource.Lifetime, 100, _ => 1);

        public Task<IReadOnlyList<CatalogueOutletSource>> GetOutletsAsync(CancellationToken cancellationToken) => outlets.GetAsync("all", async () =>
        {
            await using var context = tests.Context();
            return await Reader(context).ReadOutletsAsync(default);
        }, cancellationToken);

        public async Task<IReadOnlySet<Guid>> GetServingAsync(string postalCode, CancellationToken cancellationToken)
        {
            await using var context = tests.Context();
            return await Reader(context).ReadServingAsync(postalCode, cancellationToken);
        }

        public Task<FoodMenu?> GetMenuAsync(Guid outletId, CancellationToken cancellationToken) => menus.GetAsync(outletId, async () =>
        {
            await using var context = tests.Context();
            return await Reader(context).ReadMenuAsync(outletId, default);
        }, cancellationToken);
    }

    private sealed class Statements : DbCommandInterceptor
    {
        public ConcurrentQueue<string> Sql { get; } = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Sql.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Sql.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>What the customer API writes with its own settings.</summary>
    private sealed class Everything : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> All { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => All.Enqueue(formatter(state, exception) + exception);
        public void Dispose() { }
    }

    private sealed class Messages : ILogger<EfFoodCatalogueReader>
    {
        public ConcurrentQueue<string> All { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => All.Enqueue(formatter(state, exception));
    }
}
