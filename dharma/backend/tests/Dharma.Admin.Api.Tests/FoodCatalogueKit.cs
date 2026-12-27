extern alias CustomerApi;
using System.Text.Json;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Dharma.Tests.Food;
using Dharma.Tests.Isolation;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dharma.Admin.Api.Tests;

/// <summary>The real customer API: with this source in place of a database, or on an isolated database of the test server.</summary>
internal sealed class CatalogueHost(IFoodCatalogueSource? source, string? database = null, params (string Key, string Value)[] settings) : WebApplicationFactory<CustomerApi::Program>
{
    public FoodClock Clock { get; } = new();
    /// <summary>In place of the configured storage. Null: as configured, which is none.</summary>
    public IFoodImageStorage? Images { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var (mySql, redis) = database is null ? (string.Empty, string.Empty) : IsolatedTestInfrastructure.Resolve(database);
        builder.UseEnvironment("Test");
        builder.UseSetting("ConnectionStrings:Default", mySql);
        builder.UseSetting("Redis:ConnectionString", redis);
        foreach (var (key, value) in settings) builder.UseSetting(key, value);
        builder.ConfigureTestServices(services =>
        {
            if (source is not null) services.Replace(ServiceDescriptor.Singleton(source));
            if (Images is not null) services.Replace(ServiceDescriptor.Singleton(Images));
            // The catalogue alone: tokens and the expiry worker keep the clock of the system.
            services.Replace(ServiceDescriptor.Scoped<IFoodCatalogue>(provider => new FoodCatalogue(provider.GetRequiredService<IFoodCatalogueSource>(), provider.GetRequiredService<IFoodImageStorage>(), Clock)));
        });
    }
}

/// <summary>Outlets and menus that a test puts here.</summary>
internal sealed class CatalogueInMemory : IFoodCatalogueSource
{
    /// <summary>Monday, 21 December 2026, 12:00 in India.</summary>
    public static readonly DateTimeOffset Noon = new(2026, 12, 21, 6, 30, 0, TimeSpan.Zero);

    public List<CatalogueOutletSource> Outlets { get; } = [];
    public Dictionary<Guid, FoodMenu> Menus { get; } = [];
    /// <summary>PIN code and outlet.</summary>
    public HashSet<(string PostalCode, Guid Outlet)> Areas { get; } = [];
    /// <summary>Until this is done, nobody gets the outlets.</summary>
    public Task Gate { get; set; } = Task.CompletedTask;
    public int Waiting;

    public async Task<IReadOnlyList<CatalogueOutletSource>> GetOutletsAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Waiting);
        await Gate.WaitAsync(cancellationToken);
        return Outlets;
    }

    public Task<IReadOnlySet<Guid>> GetServingAsync(string postalCode, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(Areas.Where(area => area.PostalCode == postalCode).Select(area => area.Outlet).ToHashSet());

    public Task<FoodMenu?> GetMenuAsync(Guid outletId, CancellationToken cancellationToken) => Task.FromResult(Menus.GetValueOrDefault(outletId));

    public static OutletOperatingState Ready { get; } = new(BusinessStatus.Approved, OutletStatus.Active, OutletTimeZone.Find("Asia/Kolkata"),
        LicenceUntil(new DateOnly(2030, 1, 1)), OutletServices.Create(OutletKind.Restaurant, true, true, true), Hours("10:00", "22:00"), [], null);

    public static OutletLicence LicenceUntil(DateOnly last) =>
        OutletLicence.Restore(VerifiedLicence.Restore(new FssaiLicence("10012345678901", last), Guid.NewGuid(), Noon.AddYears(-1)), null, null);

    public static OpeningHours Hours(string opens, string closes) => OpeningHours.Create("Asia/Kolkata",
        Enum.GetValues<DayOfWeek>().Select(day => new OpeningPeriod(day, TimeOnly.Parse(opens, System.Globalization.CultureInfo.InvariantCulture), TimeOnly.Parse(closes, System.Globalization.CultureInfo.InvariantCulture))));

    public Guid Add(string name, OutletOperatingState? state = null, OutletKind kind = OutletKind.Restaurant, bool orderable = true)
    {
        var id = Guid.NewGuid();
        // On purpose also for a cloud kitchen: the service must not pass it on even if the reader did.
        Outlets.Add(new CatalogueOutletSource(id, kind, name, "Fresh every day", new CatalogueArea("Pune", "MH"), new CatalogueAddress("1 Temple Road", "Near the park", "411038"), state ?? Ready, orderable));
        return id;
    }

    public static MenuItem Dish(Guid category, string name, long price = 12000) => MenuItem.Create(Guid.NewGuid(), category, name, null,
        VegetarianDeclaration.Confirm(true, Guid.NewGuid(), Noon), [new MenuVariant(Guid.NewGuid(), null, FoodMoney.FromMinorUnits(price))], []);

    public static FoodMenuCategory Category(string name, bool active = true) => new(Guid.NewGuid(), name, null, active, 0, 1);

    public void Publish(Guid outlet, FoodMenuCategory[] categories, MenuItem[] items, MenuStatus status = MenuStatus.Published) =>
        Menus[outlet] = new FoodMenu(outlet, new FoodMenuHead(status, 1), categories, [.. items.Select((item, index) => new FoodMenuItem(item, index, 1, 1))]);

    /// <summary>The names of all properties, at any depth, sorted.</summary>
    public static string[] Names(JsonElement element) => [.. Walk(element).Distinct().Order(StringComparer.Ordinal)];

    private static IEnumerable<string> Walk(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(property => Walk(property.Value).Prepend(property.Name)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Walk),
        _ => []
    };
}
