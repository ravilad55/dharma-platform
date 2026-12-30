using System.Data;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// Reads for the public catalogue (doc 31). It only reads, names every column it wants, and leaves out what customers never see: phone numbers, the address
/// of a cloud kitchen, coordinates, submitted licences, notes and the reasons of closures. Three queries, whatever the number of outlets, and one for a PIN code.
/// </summary>
internal sealed class EfFoodCatalogueReader(DharmaDbContext dbContext, IFoodMenuReader menus, ITransactionBoundary transactions, TimeProvider clock, ILogger<EfFoodCatalogueReader> logger) : IFoodOutletReader
{
    private static readonly Action<ILogger, Guid, string, Exception?> LogUnreadable =
        LoggerMessage.Define<Guid, string>(LogLevel.Error, new EventId(3101, "FoodCatalogueOutletUnreadable"), "Outlet {OutletId} is left out of the public catalogue: its stored data break the rule {Rule}.");

    private static readonly TransactionSettings Snapshot = new(IsolationLevel.RepeatableRead, LockWaitSeconds: 5);

    public async Task<IReadOnlyList<CatalogueOutletSource>> ReadOutletsAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<CatalogueOutletSource> result = [];
        await transactions.ExecuteAsync(async ct => result = await QueryOutletsAsync(null, ct), Snapshot, cancellationToken);
        return result;
    }

    /// <inheritdoc />
    public async Task<CatalogueOutletSource?> FindInTransactionAsync(Guid outletId, CancellationToken cancellationToken) => (await QueryOutletsAsync(outletId, cancellationToken)).SingleOrDefault();

    /// <inheritdoc />
    public async Task<FoodOrderTerms> FindTermsInTransactionAsync(Guid outletId, CancellationToken cancellationToken) =>
        await dbContext.FoodOutlets.AsNoTracking().Where(outlet => outlet.Id == outletId).Select(outlet => new { outlet.MinimumOrderMinor, outlet.DeliveryFeeMinor, outlet.CollectionInstructions, outlet.CashEnabled, outlet.CashMaximumMinor })
            .SingleOrDefaultAsync(cancellationToken) is { } terms 
            ? FoodOrderTerms.Restore(terms.MinimumOrderMinor, terms.DeliveryFeeMinor, terms.CollectionInstructions) with { Cash = FoodCashTerms.Restore(terms.CashEnabled, terms.CashMaximumMinor) }
            : FoodOrderTerms.None;

    /// <summary>By the index on PIN code and outlet. Nothing else about the area is read, so the whole list of an outlet never leaves the database for customers.</summary>
    public async Task<IReadOnlySet<Guid>> ReadServingAsync(string postalCode, CancellationToken cancellationToken) =>
        (await dbContext.FoodOutletServiceAreas.AsNoTracking().Where(area => area.PostalCode == postalCode).Select(area => area.OutletId).ToListAsync(cancellationToken)).ToHashSet();

    public Task<FoodMenu?> ReadMenuAsync(Guid outletId, CancellationToken cancellationToken) => menus.ReadMenuAsync(outletId, cancellationToken);

    /// <param name="only">Null: all of them.</param>
    /// <param name="cancellationToken">Of the request.</param>
    private async Task<IReadOnlyList<CatalogueOutletSource>> QueryOutletsAsync(Guid? only, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        // A day of margin, because the last day of a licence ends by the clock of the outlet. The exact rule is applied to each request.
        var stillValid = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-1);
        // The same as MenuItem.IsActive and IsOrderable, within an active category.
        var visible = dbContext.FoodMenuItems.Where(item => item.DeletedAtUtc == null && item.IsActive
            && dbContext.FoodMenuCategories.Any(category => category.Id == item.CategoryId && category.IsActive && category.DeletedAtUtc == null));
        var orderable = visible.Where(item => item.SoldOutAtUtc == null
            && dbContext.FoodItemVariants.Any(variant => variant.ItemId == item.Id && variant.DeletedAtUtc == null && variant.SoldOutAtUtc == null)
            && !dbContext.FoodAddOnGroups.Any(group => group.ItemId == item.Id && group.DeletedAtUtc == null
                && dbContext.FoodAddOns.Count(addOn => addOn.GroupId == group.Id && addOn.DeletedAtUtc == null && addOn.SoldOutAtUtc == null) < group.MinChoices));

        var outletRows = only is { } id ? dbContext.FoodOutlets.AsNoTracking().Where(outlet => outlet.Id == id) : dbContext.FoodOutlets.AsNoTracking();
        var rows = await (
            from outlet in outletRows
            join business in dbContext.FoodBusinesses on outlet.OrganizationId equals business.OrganizationId
            join menu in dbContext.FoodMenus on outlet.Id equals menu.OutletId
            where outlet.Status == OutletStatus.Active && outlet.ArchivedAtUtc == null && business.Status == BusinessStatus.Approved && business.ArchivedAtUtc == null
                && outlet.FssaiNumber != null && outlet.FssaiExpiresOn >= stillValid && menu.Status == MenuStatus.Published && visible.Any(item => item.OutletId == outlet.Id)
            select new
            {
                outlet.Id, outlet.Kind, outlet.Name, outlet.Description, outlet.City, outlet.State, outlet.TimeZoneId, outlet.OffersDineIn, outlet.OffersTakeaway, outlet.OffersDelivery,
                Line1 = outlet.Kind == OutletKind.Restaurant ? outlet.AddressLine1 : null,
                Line2 = outlet.Kind == OutletKind.Restaurant ? outlet.AddressLine2 : null,
                PostalCode = outlet.Kind == OutletKind.Restaurant ? outlet.PostalCode : null,
                outlet.FssaiNumber, outlet.FssaiExpiresOn, outlet.FssaiVerifiedAtUtc, outlet.FssaiVerifiedByUserId, outlet.PausedAtUtc, outlet.PausedUntilUtc,
                HasOrderableDish = orderable.Any(item => item.OutletId == outlet.Id)
            }).ToListAsync(cancellationToken);
        if (rows.Count == 0) return [];

        var active = outletRows.Where(outlet => outlet.Status == OutletStatus.Active);
        var hours = (await dbContext.FoodOutletHours.AsNoTracking().Where(period => active.Any(outlet => outlet.Id == period.OutletId))
            .Select(period => new { period.OutletId, period.DayOfWeek, period.OpensAt, period.ClosesAt }).ToListAsync(cancellationToken)).ToLookup(period => period.OutletId);
        var closures = (await dbContext.FoodOutletClosures.AsNoTracking()
            .Where(closure => closure.CancelledAtUtc == null && closure.EndsAtUtc > now && active.Any(outlet => outlet.Id == closure.OutletId))
            .Select(closure => new { closure.OutletId, closure.StartsAtUtc, closure.EndsAtUtc }).ToListAsync(cancellationToken)).ToLookup(closure => closure.OutletId);

        var outlets = new List<CatalogueOutletSource>(rows.Count);
        foreach (var row in rows)
        {
            try
            {
                var periods = hours[row.Id].Select(period => new OpeningPeriod(period.DayOfWeek, period.OpensAt, period.ClosesAt)).ToArray();
                var licence = VerifiedLicence.Restore(new FssaiLicence(row.FssaiNumber!, row.FssaiExpiresOn!.Value), row.FssaiVerifiedByUserId!.Value, row.FssaiVerifiedAtUtc!.Value);
                var operation = new OutletOperatingState(BusinessStatus.Approved, OutletStatus.Active, OutletTimeZone.Find(row.TimeZoneId), OutletLicence.Restore(licence, null, null),
                    row.OffersDineIn || row.OffersTakeaway || row.OffersDelivery ? OutletServices.Create(row.Kind, row.OffersDineIn, row.OffersTakeaway, row.OffersDelivery) : null,
                    periods.Length == 0 ? null : OpeningHours.Create(row.TimeZoneId, periods),
                    [.. closures[row.Id].Select(closure => new TemporaryClosure(closure.StartsAtUtc, closure.EndsAtUtc))],
                    row.PausedAtUtc is null ? null : row.PausedUntilUtc is { } until ? OutletPause.Until(until) : OutletPause.UntilResumed);
                outlets.Add(new CatalogueOutletSource(row.Id, row.Kind, row.Name, row.Description, new CatalogueArea(row.City, row.State),
                    row.Line1 is null ? null : new CatalogueAddress(row.Line1, row.Line2, row.PostalCode!), operation, row.HasOrderableDish));
            }
            // One outlet with broken data must not take the whole list away.
            catch (FoodRuleException broken)
            {
                LogUnreadable(logger, row.Id, broken.Code, null);
            }
        }
        return outlets;
    }
}
