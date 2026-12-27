using Dharma.Restaurant.Domain;

namespace Dharma.Restaurant.Application;

/// <summary>An outlet that may be public. The columns that customers never see are not read at all.</summary>
/// <param name="Id">The outlet.</param>
/// <param name="Kind">The outlet.</param>
/// <param name="Name">The outlet.</param>
/// <param name="Description">The outlet.</param>
/// <param name="Area">City and state.</param>
/// <param name="Address">Null for a cloud kitchen, already here.</param>
/// <param name="Operation">Without a submitted or refused licence.</param>
/// <param name="HasOrderableDish">Whether a dish of its menu could be ordered.</param>
internal sealed record CatalogueOutletSource(
    Guid Id, OutletKind Kind, string Name, string? Description, CatalogueArea Area, CatalogueAddress? Address, OutletOperatingState Operation, bool HasOrderableDish);

/// <summary>What the catalogue is made of. It may be up to <see cref="Lifetime"/> old; whoever uses it applies the rules at the present moment.</summary>
internal interface IFoodCatalogueSource
{
    static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    /// <summary>Outlets in operation of approved businesses, with a verified licence and a published menu that shows at least one dish.</summary>
    Task<IReadOnlyList<CatalogueOutletSource>> GetOutletsAsync(CancellationToken cancellationToken);

    /// <summary>The outlets that name this PIN code, also some that are not public. Whether they offer delivery is not asked here.</summary>
    Task<IReadOnlySet<Guid>> GetServingAsync(string postalCode, CancellationToken cancellationToken);

    /// <summary>Also a draft. Null if there is none.</summary>
    Task<FoodMenu?> GetMenuAsync(Guid outletId, CancellationToken cancellationToken);
}
