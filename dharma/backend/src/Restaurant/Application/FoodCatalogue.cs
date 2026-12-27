using System.Globalization;
using Dharma.Restaurant.Domain;

namespace Dharma.Restaurant.Application;

/// <summary>Decides at the moment of each request what the public sees of the source, which may be some seconds old.</summary>
internal sealed class FoodCatalogue(IFoodCatalogueSource source, IFoodImageStorage images, TimeProvider clock) : IFoodCatalogue
{
    private static readonly TimeSpan ClosureNotice = TimeSpan.FromDays(7);

    public async Task<CatalogueOutletPage> ListAsync(CatalogueQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var outlets = await source.GetOutletsAsync(cancellationToken);
        var serving = await ServingAsync(query.Pin, cancellationToken);
        var now = clock.GetUtcNow();
        var matches = outlets
            .Where(outlet => PublicListing.Includes(outlet.Operation, now) && (query.Kind is not { } kind || outlet.Kind == kind) && query.Offered(outlet.Operation.Services)
                && (query.Search is not { } search || Contains(outlet.Name, search))
                && (!query.DeliversToPin || outlet.Operation.Services is { Delivery: true } && serving!.Contains(outlet.Id)))
            .Select(outlet => (Outlet: outlet, State: StateOf(outlet, serving, now)))
            .Where(match => !query.OpenNow || match.State.IsOpen)
            .OrderBy(match => match.State.TakesOrders ? 0 : match.State.IsOpen ? 1 : 2)
            .ThenBy(match => match.Outlet.Name, StringComparer.InvariantCultureIgnoreCase).ThenBy(match => match.Outlet.Id)
            .ToArray();
        return new CatalogueOutletPage([.. matches.Skip(query.Skip).Take(query.PageSize).Select(match => Card(match.Outlet, match.State, now))], query.Page, query.PageSize, matches.Length);
    }

    public async Task<CatalogueOutletDetails?> FindOutletAsync(Guid outletId, string? pin, CancellationToken cancellationToken)
    {
        if (await FindListedAsync(outletId, cancellationToken) is not { } outlet) return null;
        var serving = await ServingAsync(pin, cancellationToken);
        var now = clock.GetUtcNow();
        var (operation, card) = (outlet.Operation, Card(outlet, StateOf(outlet, serving, now), now));
        return new CatalogueOutletDetails(card.Id, card.Name, card.Kind, card.Description, card.Area, outlet.Kind == OutletKind.Restaurant ? outlet.Address : null, card.Services, card.Opening,
            [.. (operation.Hours?.Periods ?? []).Select(period => new CataloguePeriod(FoodCodes.Of(period.Day), Time(period.OpensAt), Time(period.ClosesAt)))],
            operation.TimeZone.Id, ClosureOf(operation, now), card.Takeaway, card.Delivery, operation.Licence.Verified!.Licence.Number);
    }

    public async Task<CatalogueServiceability?> FindServiceabilityAsync(Guid outletId, string pin, CancellationToken cancellationToken)
    {
        if (await FindListedAsync(outletId, cancellationToken) is not { } outlet) return null;
        var state = StateOf(outlet, await ServingAsync(pin, cancellationToken), clock.GetUtcNow());
        return new CatalogueServiceability(pin, state.Takeaway, state.Delivery);
    }

    public async Task<CatalogueMenu?> FindMenuAsync(Guid outletId, CancellationToken cancellationToken)
    {
        var categories = await PublishedAsync(outletId, cancellationToken);
        return categories.Length == 0 ? null : new CatalogueMenu(outletId, FoodMoney.Currency,
            [.. categories.Select(entry => new CatalogueCategory(entry.Category.Id, entry.Category.Name, entry.Category.Description, [.. entry.Items.Select(item => Dish(outletId, item))]))]);
    }

    public async Task<CatalogueDishDetails?> FindDishAsync(Guid outletId, Guid itemId, CancellationToken cancellationToken)
    {
        var item = await PublishedItemAsync(outletId, itemId, cancellationToken);
        return item is null ? null : new CatalogueDishDetails(outletId, item.CategoryId, FoodMoney.Currency, Dish(outletId, item),
            [.. item.AddOnGroups.Select(group => new CatalogueAddOnGroup(group.Id, group.Name, group.MinChoices, group.MaxChoices,
                [.. group.AddOns.Select(addOn => new CatalogueAddOn(addOn.Id, addOn.Name, addOn.Price.MinorUnits, FoodCodes.Of(item.Declaration.Mark), addOn.SoldOutAtUtc is not null))]))]);
    }

    public async Task<byte[]?> ReadImageAsync(Guid outletId, Guid itemId, FoodImageSize size, CancellationToken cancellationToken) =>
        await images.ReadPictureAsync((await PublishedItemAsync(outletId, itemId, cancellationToken))?.ImageKey, size, cancellationToken);

    /// <summary>Only what the public menu of this outlet shows. Its picture goes the same way as its price.</summary>
    private async Task<MenuItem?> PublishedItemAsync(Guid outletId, Guid itemId, CancellationToken cancellationToken) =>
        (await PublishedAsync(outletId, cancellationToken)).SelectMany(entry => entry.Items).SingleOrDefault(item => item.Id == itemId);

    private async Task<CatalogueOutletSource?> FindListedAsync(Guid outletId, CancellationToken cancellationToken) =>
        (await source.GetOutletsAsync(cancellationToken)).SingleOrDefault(outlet => outlet.Id == outletId) is { } outlet && PublicListing.Includes(outlet.Operation, clock.GetUtcNow()) ? outlet : null;

    /// <summary>The outlets that serve the PIN code. Null without one.</summary>
    private async Task<IReadOnlySet<Guid>?> ServingAsync(string? pin, CancellationToken cancellationToken) => pin is null ? null : await source.GetServingAsync(pin, cancellationToken);

    /// <summary>The only way to a menu: the outlet is public, the menu is published, and what is inactive is left out. Empty if there is nothing to show.</summary>
    private async Task<(FoodMenuCategory Category, MenuItem[] Items)[]> PublishedAsync(Guid outletId, CancellationToken cancellationToken)
    {
        if (await FindListedAsync(outletId, cancellationToken) is null) return [];
        if (await source.GetMenuAsync(outletId, cancellationToken) is not { Head.Status: MenuStatus.Published } menu) return [];
        var items = menu.Items.Select(entry => entry.Item).Where(item => item.IsActive).ToLookup(item => item.CategoryId);
        return [.. menu.Categories.Where(category => category.IsActive && items.Contains(category.Id)).Select(category => (category, items[category.Id].ToArray()))];
    }

    private sealed record PublicState(bool IsOpen, string Takeaway, string Delivery)
    {
        /// <summary>For the PIN code of the request. Without one, as far as it is known.</summary>
        public bool TakesOrders => Takeaway == CatalogueAvailability.Available || Delivery is CatalogueAvailability.Available or CatalogueAvailability.PinRequired;
    }

    private static PublicState StateOf(CatalogueOutletSource outlet, IReadOnlySet<Guid>? serving, DateTimeOffset now)
    {
        string Availability(FulfilmentType fulfilment) =>
            CatalogueAvailability.Of(OrderAcceptance.Decide(outlet.Operation, fulfilment, now).Reason, fulfilment, outlet.HasOrderableDish, serving?.Contains(outlet.Id));
        return new PublicState(OutletSchedule.IsOpenAt(outlet.Operation, now), Availability(FulfilmentType.Takeaway), Availability(FulfilmentType.Delivery));
    }

    private static CatalogueOutletCard Card(CatalogueOutletSource outlet, PublicState state, DateTimeOffset now)
    {
        var operation = outlet.Operation;
        DateTimeOffset? change = OutletSchedule.NextChangeAfter(operation, now) is { } next ? operation.TimeZone.LocalTimeAt(next) : null;
        return new CatalogueOutletCard(outlet.Id, outlet.Name, FoodCodes.Of(outlet.Kind), outlet.Description, outlet.Area,
            new CatalogueServices(operation.Services?.DineIn ?? false, operation.Services?.Takeaway ?? false, operation.Services?.Delivery ?? false),
            operation.Hours is null ? new CatalogueOpening(null, null, null) : new CatalogueOpening(state.IsOpen, state.IsOpen ? change : null, state.IsOpen ? null : change),
            state.Takeaway, state.Delivery);
    }

    /// <summary>Closures may overlap or follow each other without a gap. Customers see them as one.</summary>
    private static CatalogueClosure? ClosureOf(OutletOperatingState operation, DateTimeOffset now)
    {
        var closures = operation.Closures.Where(closure => closure.UntilUtc > now).OrderBy(closure => closure.FromUtc).ToArray();
        if (closures.Length == 0 || closures[0].FromUtc > now + ClosureNotice) return null;
        var until = closures[0].UntilUtc;
        foreach (var closure in closures)
            if (closure.FromUtc <= until && closure.UntilUtc > until) until = closure.UntilUtc;
        return new CatalogueClosure(operation.TimeZone.LocalTimeAt(closures[0].FromUtc), operation.TimeZone.LocalTimeAt(until));
    }

    private CatalogueDish Dish(Guid outletId, MenuItem item) => new(item.Id, item.Name, item.Description, FoodCodes.Of(item.Declaration.Mark), !item.IsOrderable,
        item.HasSizes ? null : item.Variants[0].Price.MinorUnits,
        item.HasSizes ? [.. item.Variants.Select(size => new CatalogueSize(size.Id, size.Name!, size.Price.MinorUnits, size.SoldOutAtUtc is not null))] : [], item.AddOnGroups.Count > 0,
        images.IsAvailable && FoodImageKeys.IsKey(item.ImageKey) ? $"/api/v1/food/outlets/{outletId:D}/menu/items/{item.Id:D}/image?v={FoodImageKeys.VersionOf(item.ImageKey!)}" : null);

    /// <summary>Compared as names are elsewhere in the module: case, accents and width do not count.</summary>
    private static bool Contains(string name, string search) => CultureInfo.InvariantCulture.CompareInfo.IndexOf(name, search,
        CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType) >= 0;

    private static string Time(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);
}
