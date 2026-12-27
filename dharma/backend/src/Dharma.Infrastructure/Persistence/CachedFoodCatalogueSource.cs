using Dharma.Restaurant.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// One per process. Partners change their data in another process (Dharma.Admin.Api), which cannot clear this copy; that is why it lives only for
/// <see cref="IFoodCatalogueSource.Lifetime"/>. Nothing may decide about an order with it.
/// </summary>
internal sealed class CachedFoodCatalogueSource(IServiceScopeFactory scopes, TimeProvider clock) : IFoodCatalogueSource
{
    /// <summary>Dishes, sizes and add-ons in all kept menus together. An ordinary menu has a few hundred.</summary>
    private const long MenuParts = 200_000;

    /// <summary>Callers choose the PIN codes, so also those that nobody serves count.</summary>
    private const long ServingParts = 50_000;
    private const long PostalCodeParts = 20;

    private readonly ShortLivedCopies<string, IReadOnlySet<Guid>> serving = new(clock, IFoodCatalogueSource.Lifetime, ServingParts, ids => PostalCodeParts + ids.Count);
    private readonly ShortLivedCopies<string, IReadOnlyList<CatalogueOutletSource>> outlets = new(clock, IFoodCatalogueSource.Lifetime, long.MaxValue, _ => 0);
    private readonly ShortLivedCopies<Guid, FoodMenu?> menus = new(clock, IFoodCatalogueSource.Lifetime, MenuParts, PartsOf);

    public Task<IReadOnlyList<CatalogueOutletSource>> GetOutletsAsync(CancellationToken cancellationToken) =>
        outlets.GetAsync("all", () => ReadAsync(reader => reader.ReadOutletsAsync(CancellationToken.None)), cancellationToken);

    public Task<IReadOnlySet<Guid>> GetServingAsync(string postalCode, CancellationToken cancellationToken) =>
        serving.GetAsync(postalCode, () => ReadAsync(reader => reader.ReadServingAsync(postalCode, CancellationToken.None)), cancellationToken);

    public Task<FoodMenu?> GetMenuAsync(Guid outletId, CancellationToken cancellationToken) =>
        menus.GetAsync(outletId, () => ReadAsync(reader => reader.ReadMenuAsync(outletId, CancellationToken.None)), cancellationToken);

    private async Task<T> ReadAsync<T>(Func<EfFoodCatalogueReader, Task<T>> read)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<EfFoodCatalogueReader>());
    }

    private static long PartsOf(FoodMenu? menu) =>
        1 + (menu?.Items.Sum(entry => 1L + entry.Item.Variants.Count + entry.Item.AddOnGroups.Sum(group => 1L + group.AddOns.Count)) ?? 0);
}
