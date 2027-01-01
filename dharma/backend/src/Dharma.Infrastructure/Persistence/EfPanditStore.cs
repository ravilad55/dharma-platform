using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <inheritdoc cref="IPanditStore"/>
/// <remarks>The lock order is the one of all partners: a provider takes the place of a business, and a Pandit the place of an outlet.</remarks>
internal sealed class EfPanditStore(DharmaDbContext dbContext, PartnerLockOrder order) : IPanditStore
{
    public async Task<Guid?> FindOrganizationAsync(Guid panditId, CancellationToken cancellationToken) =>
        await dbContext.Pandits.AsNoTracking().Where(row => row.Id == panditId).Select(row => row.OrganizationId).SingleOrDefaultAsync(cancellationToken);

    public async Task<(PanditProvider Provider, long Version)?> LockProviderAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        order.Before(PartnerLock.Business);
        var rows = await dbContext.ServiceProviders.FromSql($"SELECT * FROM `service_providers` WHERE `OrganizationId` = {organizationId} FOR UPDATE").ToListAsync(cancellationToken);
        return rows.SingleOrDefault() is { } row ? (ToProvider(row), row.Version) : null;
    }

    public async Task LockAccountExclusivelyAsync(Guid userId, CancellationToken cancellationToken)
    {
        order.Before(PartnerLock.User);
        await dbContext.Database.SqlQuery<Guid>($"SELECT `Id` AS `Value` FROM `users` WHERE `Id` = {userId} FOR UPDATE").ToListAsync(cancellationToken);
    }

    public async Task<PanditDetails?> LockPanditAsync(PanditProvider provider, long providerVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(provider);
        order.Before(PartnerLock.Outlet);
        var rows = await dbContext.Pandits.FromSql($"SELECT * FROM `pandits` WHERE `OrganizationId` = {provider.OrganizationId} FOR UPDATE").ToListAsync(cancellationToken);
        return rows.SingleOrDefault() is { } row ? ToDetails(row, provider, providerVersion) : null;
    }

    public async Task<PanditCreation?> FindCreationAsync(string requestKey, CancellationToken cancellationToken) =>
        await dbContext.PanditCreationRequests.AsNoTracking().Where(row => row.RequestKey == requestKey)
            .Select(row => new PanditCreation(row.RequestKey, row.RequestFingerprint, row.PanditId)).SingleOrDefaultAsync(cancellationToken);

    public void StageCreation(PanditCreation creation, Guid createdByUserId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(creation);
        dbContext.PanditCreationRequests.Add(new PanditCreationRequestRecord
        {
            RequestKey = creation.RequestKey, RequestFingerprint = creation.Fingerprint, PanditId = creation.PanditId, CreatedByUserId = createdByUserId, CreatedAtUtc = now
        });
    }

    public void StageNew(PanditDetails pandit, Guid createdByUserId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(pandit);
        var provider = new ServiceProviderRecord
        {
            OrganizationId = pandit.Provider.OrganizationId, Kind = ServiceProviderKind.Individual, CreatedByUserId = createdByUserId, Version = pandit.ProviderVersion, CreatedAtUtc = now, UpdatedAtUtc = now
        };
        Write(provider, pandit.Provider);
        dbContext.ServiceProviders.Add(provider);
        var record = new PanditRecord
        {
            Id = pandit.Id, OrganizationId = pandit.Provider.OrganizationId, DisplayName = pandit.Profile.DisplayName, ShortDescription = pandit.Profile.Description, ExperienceYears = pandit.Profile.ExperienceYears,
            City = pandit.Profile.City, State = pandit.Profile.State, Languages = [.. pandit.Profile.Languages], Version = pandit.Version, CreatedAtUtc = now, UpdatedAtUtc = now,
            // Neither visible nor rated: both belong to later phases, and a rating is never entered.
            IsActive = false, IsAvailable = false, Rating = 0, ReviewCount = 0
        };
        Write(record, pandit.Verification);
        dbContext.Pandits.Add(record);
    }

    public PanditDetails StageProfile(PanditDetails pandit, PanditProfile profile, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(pandit);
        ArgumentNullException.ThrowIfNull(profile);
        var record = dbContext.Pandits.Local.Single(row => row.Id == pandit.Id);
        (record.DisplayName, record.ShortDescription, record.ExperienceYears, record.City, record.State) = (profile.DisplayName, profile.Description, profile.ExperienceYears, profile.City, profile.State);
        record.Languages = [.. profile.Languages];
        record.UpdatedAtUtc = now;
        record.Version++;
        return pandit with { Profile = profile, Version = record.Version };
    }

    public PanditDetails StageProvider(PanditDetails pandit, PanditProvider provider, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(pandit);
        ArgumentNullException.ThrowIfNull(provider);
        var record = dbContext.ServiceProviders.Local.Single(row => row.OrganizationId == provider.OrganizationId);
        Write(record, provider);
        record.UpdatedAtUtc = now;
        record.Version++;
        return pandit with { Provider = provider, ProviderVersion = record.Version };
    }

    public PanditDetails StageVerification(PanditDetails pandit, PanditVerification verification, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(pandit);
        ArgumentNullException.ThrowIfNull(verification);
        var record = dbContext.Pandits.Local.Single(row => row.Id == pandit.Id);
        Write(record, verification);
        record.UpdatedAtUtc = now;
        record.Version++;
        return pandit with { Verification = verification, Version = record.Version };
    }

    public void StageStep(Guid panditId, VerificationStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        var record = new PanditVerificationRecord
        {
            Id = Guid.NewGuid(), PanditId = panditId, Number = step.Number, FromStatus = step.From, ToStatus = step.To, ReasonCode = step.ReasonCode, Note = step.Note,
            DecidedByUserId = step.DecidedByUserId, CreatedAtUtc = step.AtUtc
        };
        dbContext.PanditVerifications.Add(record);
        dbContext.PanditVerificationChecks.AddRange(step.Checks.Select(result => new PanditVerificationCheckRecord { VerificationId = record.Id, CheckCode = PanditCodes.Of(result.Check), Passed = result.Passed }));
    }

    public async Task<PanditDetails?> GetAsync(Guid panditId, CancellationToken cancellationToken) =>
        (await ReadAsync(dbContext.Pandits.Where(row => row.Id == panditId), cancellationToken)).SingleOrDefault();

    public async Task<(IReadOnlyList<PanditDetails> Items, int TotalCount)> SearchAsync(PanditSearch query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var pandits = dbContext.Pandits.AsNoTracking().Where(row => row.OrganizationId != null);
        if (query.Verification is { } verification) pandits = pandits.Where(row => row.VerificationStatus == verification);
        if (query.Search is { } search)
        {
            var pattern = "%" + search.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            pandits = pandits.Where(row => EF.Functions.Like(row.DisplayName, pattern, "\\") || EF.Functions.Like(row.City, pattern, "\\") || EF.Functions.Like(row.State, pattern, "\\"));
        }
        var pairs = pandits.Join(dbContext.ServiceProviders.AsNoTracking(), row => row.OrganizationId, provider => (Guid?)provider.OrganizationId, (row, provider) => new { row, provider });
        if (query.Provider is { } status) pairs = pairs.Where(pair => pair.provider.Status == status);
        var total = await pairs.CountAsync(cancellationToken);
        var page = await pairs.OrderByDescending(pair => pair.row.CreatedAtUtc).ThenBy(pair => pair.row.Id).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        return ([.. page.Select(pair => ToDetails(pair.row, ToProvider(pair.provider), pair.provider.Version))], total);
    }

    public async Task<IReadOnlyList<PanditDetails>> ListByOrganizationsAsync(IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken) =>
        organizationIds.Count == 0 ? [] : await ReadAsync(dbContext.Pandits.Where(row => row.OrganizationId != null && organizationIds.Contains(row.OrganizationId.Value)), cancellationToken);

    public async Task<IReadOnlyList<PanditDetails>> ListAsync(IReadOnlyCollection<Guid> panditIds, CancellationToken cancellationToken) =>
        panditIds.Count == 0 ? [] : await ReadAsync(dbContext.Pandits.Where(row => panditIds.Contains(row.Id)), cancellationToken);

    public async Task<IReadOnlyList<VerificationStep>> ListStepsAsync(Guid panditId, CancellationToken cancellationToken)
    {
        var steps = await dbContext.PanditVerifications.AsNoTracking().Where(row => row.PanditId == panditId).OrderBy(row => row.Number).ToListAsync(cancellationToken);
        var checks = (await dbContext.PanditVerificationChecks.AsNoTracking()
            .Join(dbContext.PanditVerifications.Where(row => row.PanditId == panditId), check => check.VerificationId, step => step.Id, (check, _) => check).ToListAsync(cancellationToken)).ToLookup(check => check.VerificationId);
        return
        [
            .. steps.Select(row => new VerificationStep(row.Number, row.FromStatus, row.ToStatus, row.ReasonCode, row.Note,
                [.. checks[row.Id].Select(check => new VerificationCheckResult(CheckOf(check.CheckCode), check.Passed)).OrderBy(result => result.Check)], row.DecidedByUserId, row.CreatedAtUtc))
        ];
    }

    private async Task<List<PanditDetails>> ReadAsync(IQueryable<PanditRecord> pandits, CancellationToken cancellationToken) =>
        [.. (await pandits.AsNoTracking().OrderBy(row => row.DisplayName).ThenBy(row => row.Id)
                .Join(dbContext.ServiceProviders.AsNoTracking(), row => row.OrganizationId, provider => (Guid?)provider.OrganizationId, (row, provider) => new { row, provider })
                .ToListAsync(cancellationToken)).Select(pair => ToDetails(pair.row, ToProvider(pair.provider), pair.provider.Version))];

    private static void Write(ServiceProviderRecord record, PanditProvider provider) =>
        (record.Status, record.DeactivatedAtUtc, record.DeactivatedByUserId, record.DeactivationReasonCode, record.DeactivationNote) =
        (provider.Status, provider.Deactivation?.DeactivatedAtUtc, provider.Deactivation?.DeactivatedByUserId, provider.Deactivation?.Code, provider.Deactivation?.Note);

    private static void Write(PanditRecord record, PanditVerification verification) =>
        (record.VerificationStatus, record.VerificationNumber, record.VerifiedAtUtc, record.VerifiedByUserId) =
        (verification.Status, verification.Number, verification.VerifiedAtUtc, verification.VerifiedByUserId);

    private static PanditProvider ToProvider(ServiceProviderRecord row) => PanditProvider.Restore(row.OrganizationId, row.Status,
        row is { DeactivatedAtUtc: { } at, DeactivatedByUserId: { } by, DeactivationReasonCode: { } code } ? ProviderDeactivation.Restore(code, row.DeactivationNote, by, at) : null);

    private static PanditDetails ToDetails(PanditRecord row, PanditProvider provider, long providerVersion) => new(row.Id, provider, providerVersion,
        new PanditProfile(row.DisplayName, row.ShortDescription, row.ExperienceYears, row.City, row.State, [.. row.Languages]),
        PanditVerification.Restore(row.VerificationStatus ?? throw new InvalidOperationException("A Pandit with a provider has a verification."), row.VerificationNumber, row.VerifiedAtUtc, row.VerifiedByUserId),
        row.Version, row.CreatedAtUtc);

    private static VerificationCheck CheckOf(string code) => PanditCodes.Find<VerificationCheck>(code, PanditCodes.Of) ?? throw new InvalidOperationException("The stored check is unknown.");
}
