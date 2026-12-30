using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <summary>The tables of the Restaurant module. No other class touches them.</summary>
internal sealed class EfFoodStore(DharmaDbContext dbContext, PartnerLockOrder order) : IFoodStore
{
    public async Task<Guid?> FindBusinessOfOutletAsync(Guid outletId, CancellationToken cancellationToken) =>
        await dbContext.FoodOutlets.AsNoTracking().Where(outlet => outlet.Id == outletId).Select(outlet => (Guid?)outlet.OrganizationId).SingleOrDefaultAsync(cancellationToken);

    public async Task<FoodBusinessDetails?> LockBusinessAsync(Guid businessId, bool forChange, CancellationToken cancellationToken)
    {
        order.Before(PartnerLock.Business);
        var rows = await (forChange
            ? dbContext.FoodBusinesses.FromSql($"SELECT * FROM `food_businesses` WHERE `OrganizationId` = {businessId} FOR UPDATE")
            : dbContext.FoodBusinesses.FromSql($"SELECT * FROM `food_businesses` WHERE `OrganizationId` = {businessId} FOR SHARE")).ToListAsync(cancellationToken);
        return rows.Select(ToDetails).SingleOrDefault();
    }

    public Task<int> CountOutletsNotArchivedAsync(Guid businessId, CancellationToken cancellationToken) =>
        dbContext.FoodOutlets.CountAsync(outlet => outlet.OrganizationId == businessId && outlet.ArchivedAtUtc == null, cancellationToken);

    public async Task<FoodOutletDetails?> LockOutletAsync(Guid outletId, FoodBusiness business, DateTimeOffset now, CancellationToken cancellationToken)
    {
        order.Before(PartnerLock.Outlet);
        var rows = await dbContext.FoodOutlets.FromSql($"SELECT * FROM `food_outlets` WHERE `Id` = {outletId} FOR UPDATE").ToListAsync(cancellationToken);
        return rows.SingleOrDefault() is { } row && row.OrganizationId == business.Id ? await ToDetailsAsync(row, business.Status, now, cancellationToken) : null;
    }

    public async Task<IReadOnlyCollection<Guid>> LockOutletsForAssignmentAsync(Guid businessId, IReadOnlyCollection<Guid> outletIds, CancellationToken cancellationToken)
    {
        order.Before(PartnerLock.Outlet);
        var found = new List<Guid>();
        // One at a time in ascending order, like every other lock on several rows.
        foreach (var id in outletIds.Order())
        {
            var rows = await dbContext.FoodOutlets.FromSql($"SELECT * FROM `food_outlets` WHERE `Id` = {id} FOR SHARE").AsNoTracking().ToListAsync(cancellationToken);
            if (rows.SingleOrDefault() is { ArchivedAtUtc: null } row && row.OrganizationId == businessId) found.Add(id);
        }
        return found;
    }

    public async Task<IReadOnlyList<Guid>> GetAssignedOutletsAsync(Guid membershipId, CancellationToken cancellationToken) =>
        await dbContext.FoodOutletStaff.AsNoTracking().Where(staff => staff.MembershipId == membershipId).OrderBy(staff => staff.OutletId).Select(staff => staff.OutletId).ToListAsync(cancellationToken);

    public async Task<(FoodClosure Closure, bool IsCancelled)?> FindClosureAsync(Guid outletId, Guid closureId, CancellationToken cancellationToken) =>
        await dbContext.FoodOutletClosures.AsNoTracking().SingleOrDefaultAsync(closure => closure.Id == closureId && closure.OutletId == outletId, cancellationToken) is { } row
            ? (ToClosure(row), row.CancelledAtUtc is not null)
            : null;

    public void StageNewBusiness(FoodBusinessDetails business, DateTimeOffset now)
    {
        var record = new FoodBusinessRecord { OrganizationId = business.Business.Id, PreviousOrganizationId = business.Business.PreviousApplicationId, CreatedAtUtc = now };
        Write(record, business, now);
        dbContext.FoodBusinesses.Add(record);
    }

    public void StageBusiness(FoodBusinessDetails business, DateTimeOffset now) =>
        Write(dbContext.FoodBusinesses.Local.Single(row => row.OrganizationId == business.Business.Id), business, now);

    public void StageNewOutlet(FoodOutletDetails outlet, DateTimeOffset now)
    {
        var record = new FoodOutletRecord { Id = outlet.Id, OrganizationId = outlet.BusinessId, Kind = outlet.Kind, PauseVersion = outlet.Pause.Version, CreatedAtUtc = now };
        Write(record, outlet, now);
        dbContext.FoodOutlets.Add(record);
    }

    public void StageOutlet(FoodOutletDetails outlet, DateTimeOffset now) => Write(dbContext.FoodOutlets.Local.Single(row => row.Id == outlet.Id), outlet, now);

    public void StagePause(Guid outletId, FoodPauseDetails pause, DateTimeOffset now)
    {
        var record = dbContext.FoodOutlets.Local.Single(row => row.Id == outletId);
        (record.PausedAtUtc, record.PausedUntilUtc, record.PauseVersion, record.UpdatedAtUtc) = (pause.PausedAtUtc, pause.PausedUntilUtc, pause.Version, now);
    }

    public async Task StageHoursAsync(Guid outletId, OpeningHours hours, CancellationToken cancellationToken)
    {
        dbContext.FoodOutletHours.RemoveRange(await dbContext.FoodOutletHours.Where(row => row.OutletId == outletId).ToListAsync(cancellationToken));
        dbContext.FoodOutletHours.AddRange(hours.Periods.Select(period => new FoodOutletHoursRecord
        {
            Id = Guid.NewGuid(), OutletId = outletId, DayOfWeek = period.Day, OpensAt = period.OpensAt, ClosesAt = period.ClosesAt
        }));
    }

    public async Task StageDeliveryAreaAsync(Guid outletId, DeliveryArea area, Guid addedByUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var existing = await dbContext.FoodOutletServiceAreas.Where(row => row.OutletId == outletId).ToListAsync(cancellationToken);
        dbContext.FoodOutletServiceAreas.RemoveRange(existing.Where(row => !area.Serves(row.PostalCode)));
        dbContext.FoodOutletServiceAreas.AddRange(area.PostalCodes.Except(existing.Select(row => row.PostalCode)).Select(code => new FoodOutletServiceAreaRecord
        {
            OutletId = outletId, PostalCode = code, CreatedAtUtc = now, CreatedByUserId = addedByUserId
        }));
    }

    public void StageNewClosure(Guid outletId, FoodClosure closure, DateTimeOffset now) => dbContext.FoodOutletClosures.Add(new FoodOutletClosureRecord
    {
        Id = closure.Id, OutletId = outletId, StartsAtUtc = closure.StartsAtUtc, EndsAtUtc = closure.EndsAtUtc, Reason = closure.Reason, CreatedAtUtc = now
    });

    public async Task StageClosureCancellationAsync(Guid closureId, DateTimeOffset now, CancellationToken cancellationToken) =>
        (await dbContext.FoodOutletClosures.SingleAsync(row => row.Id == closureId, cancellationToken)).CancelledAtUtc = now;

    public async Task StageAssignmentsAsync(Guid membershipId, Guid businessId, IReadOnlyCollection<Guid> outletIds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var existing = await dbContext.FoodOutletStaff.Where(staff => staff.MembershipId == membershipId).ToListAsync(cancellationToken);
        dbContext.FoodOutletStaff.RemoveRange(existing.Where(staff => !outletIds.Contains(staff.OutletId)));
        dbContext.FoodOutletStaff.AddRange(outletIds.Except(existing.Select(staff => staff.OutletId)).Select(outletId => new FoodOutletStaffRecord
        {
            MembershipId = membershipId, OutletId = outletId, OrganizationId = businessId, AssignedAtUtc = now
        }));
    }

    public async Task<FoodBusinessDetails?> GetBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
        await dbContext.FoodBusinesses.AsNoTracking().SingleOrDefaultAsync(row => row.OrganizationId == businessId, cancellationToken) is { } row ? ToDetails(row) : null;

    public async Task<FoodOutletDetails?> GetOutletAsync(Guid outletId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var found = await dbContext.FoodOutlets.AsNoTracking().Where(outlet => outlet.Id == outletId)
            .Join(dbContext.FoodBusinesses.AsNoTracking(), outlet => outlet.OrganizationId, business => business.OrganizationId, (outlet, business) => new { outlet, business.Status })
            .SingleOrDefaultAsync(cancellationToken);
        return found is null ? null : await ToDetailsAsync(found.outlet, found.Status, now, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetAssignmentsAsync(Guid businessId, CancellationToken cancellationToken) =>
        (await dbContext.FoodOutletStaff.AsNoTracking().Where(staff => staff.OrganizationId == businessId).ToListAsync(cancellationToken))
            .GroupBy(staff => staff.MembershipId).ToDictionary(group => group.Key, group => (IReadOnlyList<Guid>)[.. group.Select(staff => staff.OutletId).Order()]);

    public async Task<IReadOnlyList<FoodBusiness>> ListOpenBusinessesAsync(CancellationToken cancellationToken) =>
        [.. (await dbContext.FoodBusinesses.AsNoTracking().Where(row => row.ArchivedAtUtc == null && row.Status != BusinessStatus.Rejected)
            .OrderBy(row => row.CreatedAtUtc).ThenBy(row => row.OrganizationId).ToListAsync(cancellationToken)).Select(row => ToDetails(row).Business)];

    public async Task<(IReadOnlyList<(FoodBusinessDetails Details, DateTimeOffset CreatedAtUtc)> Items, int TotalCount)> ListBusinessesAsync(FoodBusinessQuery query, CancellationToken cancellationToken)
    {
        var matches = dbContext.FoodBusinesses.AsNoTracking().Where(row => query.Archived ? row.ArchivedAtUtc != null : row.ArchivedAtUtc == null);
        if (query.Status is { } status) matches = matches.Where(row => row.Status == status);
        var total = await matches.CountAsync(cancellationToken);
        if (total <= query.Skip) return ([], total);
        var rows = await matches.OrderBy(row => row.CreatedAtUtc).ThenBy(row => row.OrganizationId).Skip(query.Skip).Take(query.PageSize).ToListAsync(cancellationToken);
        return ([.. rows.Select(row => (ToDetails(row), row.CreatedAtUtc))], total);
    }

    public async Task<IReadOnlyList<FoodBusinessDetails>> GetBusinessesAsync(IReadOnlyCollection<Guid> businessIds, CancellationToken cancellationToken) =>
        [.. (await dbContext.FoodBusinesses.AsNoTracking().Where(row => businessIds.Contains(row.OrganizationId)).ToListAsync(cancellationToken)).Select(ToDetails)];

    public async Task<IReadOnlyList<FoodOutletSummary>> ListOutletsAsync(Guid businessId, IReadOnlyCollection<Guid>? only, bool includeArchived, CancellationToken cancellationToken)
    {
        var outlets = dbContext.FoodOutlets.AsNoTracking().Where(row => row.OrganizationId == businessId);
        if (only is not null) outlets = outlets.Where(row => only.Contains(row.Id));
        if (!includeArchived) outlets = outlets.Where(row => row.ArchivedAtUtc == null);
        return await outlets.OrderBy(row => row.Name).ThenBy(row => row.Id)
            .Select(row => new FoodOutletSummary(row.Id, row.OrganizationId, row.Kind, row.Name, row.City, row.Status, row.ArchivedAtUtc != null,
                row.FssaiExpiresOn, row.SubmittedFssaiNumber != null, row.PausedAtUtc, row.PausedUntilUtc, row.Version))
            .ToListAsync(cancellationToken);
    }

    private static void Write(FoodBusinessRecord record, FoodBusinessDetails details, DateTimeOffset now)
    {
        var (business, profile) = (details.Business, details.Profile);
        record.Status = business.Status;
        (record.ContactPhone, record.ContactEmail, record.Gstin) = (profile.ContactPhone, profile.ContactEmail, profile.Gstin);
        (record.RejectedAtUtc, record.RejectedByUserId) = (business.Rejection?.RejectedAtUtc, business.Rejection?.RejectedByUserId);
        (record.RejectionReasonCode, record.RejectionNote) = (business.Rejection?.Code, business.Rejection?.Note);
        (record.ArchivedAtUtc, record.ArchivedByUserId) = (business.Archived?.ArchivedAtUtc, business.Archived?.ArchivedByUserId);
        (record.ArchiveReasonCode, record.ArchiveNote) = (business.Archived?.Code, business.Archived?.Note);
        (record.Version, record.UpdatedAtUtc) = (details.Version, now);
    }

    /// <summary>Not the pause: only <see cref="StagePause"/> writes it.</summary>
    private static void Write(FoodOutletRecord record, FoodOutletDetails outlet, DateTimeOffset now)
    {
        var (state, profile, licence) = (outlet.Operation, outlet.Profile, outlet.Operation.Licence);
        record.Status = state.Outlet;
        (record.Name, record.Description, record.ContactPhone) = (profile.Name, profile.Description, profile.ContactPhone);
        (record.AddressLine1, record.AddressLine2, record.City, record.State) = (profile.AddressLine1, profile.AddressLine2, profile.City, profile.State);
        (record.PostalCode, record.Country, record.Latitude, record.Longitude) = (profile.PostalCode, profile.Country, profile.Latitude, profile.Longitude);
        record.TimeZoneId = state.TimeZone.Id;
        (record.OffersDineIn, record.OffersTakeaway, record.OffersDelivery) = (state.Services?.DineIn ?? false, state.Services?.Takeaway ?? false, state.Services?.Delivery ?? false);
        (record.MinimumOrderMinor, record.DeliveryFeeMinor, record.CollectionInstructions) = (outlet.Terms.MinimumOrder.MinorUnits, outlet.Terms.DeliveryFee.MinorUnits, outlet.Terms.CollectionInstructions);
        (record.CashEnabled, record.CashMaximumMinor) = (outlet.Terms.Cash.IsEnabled, outlet.Terms.Cash.Maximum?.MinorUnits);
        (record.FssaiNumber, record.FssaiExpiresOn) = (licence.Verified?.Licence.Number, licence.Verified?.Licence.ExpiresOn);
        (record.FssaiVerifiedAtUtc, record.FssaiVerifiedByUserId) = (licence.Verified?.VerifiedAtUtc, licence.Verified?.VerifiedByUserId);
        (record.SubmittedFssaiNumber, record.SubmittedFssaiExpiresOn) = (licence.Submitted?.Licence.Number, licence.Submitted?.Licence.ExpiresOn);
        (record.FssaiSubmittedAtUtc, record.FssaiSubmittedByUserId) = (licence.Submitted?.SubmittedAtUtc, licence.Submitted?.SubmittedByUserId);
        (record.FssaiRefusedAtUtc, record.FssaiRefusalReasonCode) = (licence.LastRefusal?.RefusedAtUtc, licence.LastRefusal?.Code);
        (record.ArchivedAtUtc, record.ArchivedByUserId) = (state.Archived?.ArchivedAtUtc, state.Archived?.ArchivedByUserId);
        (record.ArchiveReasonCode, record.ArchiveNote) = (state.Archived?.Code, state.Archived?.Note);
        (record.Version, record.UpdatedAtUtc) = (outlet.Version, now);
    }

    // The checks of the database guarantee that the columns of one fact are all set or all empty.

    private static FoodBusinessDetails ToDetails(FoodBusinessRecord row) => new(
        FoodBusiness.Restore(row.OrganizationId, row.PreviousOrganizationId, row.Status,
            row.RejectedAtUtc is { } rejectedAt ? BusinessRejection.Restore(row.RejectionReasonCode!, row.RejectionNote, row.RejectedByUserId!.Value, rejectedAt) : null,
            ToArchive(row.ArchivedAtUtc, row.ArchivedByUserId, row.ArchiveReasonCode, row.ArchiveNote)),
        new FoodBusinessProfile(row.ContactPhone, row.ContactEmail, row.Gstin), row.Version);

    private async Task<FoodOutletDetails> ToDetailsAsync(FoodOutletRecord row, BusinessStatus business, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var periods = await dbContext.FoodOutletHours.AsNoTracking().Where(hours => hours.OutletId == row.Id).ToListAsync(cancellationToken);
        FoodClosure[] closures = [.. (await dbContext.FoodOutletClosures.AsNoTracking()
            .Where(closure => closure.OutletId == row.Id && closure.CancelledAtUtc == null && closure.EndsAtUtc > now)
            .OrderBy(closure => closure.StartsAtUtc).ThenBy(closure => closure.Id).ToListAsync(cancellationToken)).Select(ToClosure)];
        var area = await dbContext.FoodOutletServiceAreas.AsNoTracking().Where(served => served.OutletId == row.Id).Select(served => served.PostalCode).ToListAsync(cancellationToken);
        var licence = OutletLicence.Restore(
            row.FssaiNumber is { } number ? VerifiedLicence.Restore(new FssaiLicence(number, row.FssaiExpiresOn!.Value), row.FssaiVerifiedByUserId!.Value, row.FssaiVerifiedAtUtc!.Value) : null,
            row.SubmittedFssaiNumber is { } submitted
                ? LicenceSubmission.Restore(new FssaiLicence(submitted, row.SubmittedFssaiExpiresOn!.Value), row.FssaiSubmittedByUserId!.Value, row.FssaiSubmittedAtUtc!.Value) : null,
            row.FssaiRefusedAtUtc is { } refusedAt ? LicenceRefusal.Restore(row.FssaiRefusalReasonCode!, refusedAt) : null);
        var state = new OutletOperatingState(business, row.Status, OutletTimeZone.Find(row.TimeZoneId), licence,
            row.OffersDineIn || row.OffersTakeaway || row.OffersDelivery ? OutletServices.Create(row.Kind, row.OffersDineIn, row.OffersTakeaway, row.OffersDelivery) : null,
            periods.Count == 0 ? null : OpeningHours.Create(row.TimeZoneId, periods.Select(period => new OpeningPeriod(period.DayOfWeek, period.OpensAt, period.ClosesAt))),
            [.. closures.Select(closure => new TemporaryClosure(closure.StartsAtUtc, closure.EndsAtUtc))],
            row.PausedAtUtc is null ? null : row.PausedUntilUtc is { } until ? OutletPause.Until(until) : OutletPause.UntilResumed,
            ToArchive(row.ArchivedAtUtc, row.ArchivedByUserId, row.ArchiveReasonCode, row.ArchiveNote));
        return new FoodOutletDetails(row.Id, row.OrganizationId, row.Kind,
            new FoodOutletProfile(row.Name, row.ContactPhone, row.AddressLine1, row.City, row.State, row.PostalCode, row.Country, row.Description, row.AddressLine2, row.Latitude, row.Longitude),
            state, closures, DeliveryArea.Restore(area), new FoodPauseDetails(row.PausedAtUtc, row.PausedUntilUtc, row.PauseVersion), row.Version)
        {
            Terms = FoodOrderTerms.Restore(row.MinimumOrderMinor, row.DeliveryFeeMinor, row.CollectionInstructions) with { Cash = FoodCashTerms.Restore(row.CashEnabled, row.CashMaximumMinor) }
        };
    }

    private static ArchiveEntry? ToArchive(DateTimeOffset? at, Guid? by, string? code, string? note) => at is { } archivedAt ? ArchiveEntry.Restore(code!, note, by!.Value, archivedAt) : null;

    private static FoodClosure ToClosure(FoodOutletClosureRecord row) => new(row.Id, row.StartsAtUtc, row.EndsAtUtc, row.Reason);
}
