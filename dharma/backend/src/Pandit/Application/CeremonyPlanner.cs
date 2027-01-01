using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Pandit.Application;

/// <inheritdoc cref="ICeremonyPlanner"/>
/// <remarks>It decides nothing by itself: readiness, hours, pauses and the published catalogue each have one place, and it only asks there.</remarks>
internal sealed class CeremonyPlanner(IPanditTimeCheck times, IPanditStore pandits, IPanditScheduleStore schedules, IPoojaStore poojas, IPoojaCatalogue catalogue) : ICeremonyPlanner
{
    public string TimeZoneId => PanditAvailability.Place.Id;

    public bool IsStart(DateTimeOffset startsAt, DateTimeOffset now) => times.IsStart(startsAt, now);

    public Task LockPoojaAsync(Guid poojaId, CancellationToken cancellationToken) => poojas.LockForBookingAsync(poojaId, cancellationToken);

    public async Task<CeremonyOffer?> FindOfferAsync(Guid poojaId, CancellationToken cancellationToken)
    {
        if (await catalogue.FindAsync(poojaId, cancellationToken) is not { } pooja) return null;
        var content = pooja.Revision.Content;
        return new CeremonyOffer(pooja.Id, pooja.Revision.Id, content.Name, content.DurationMinutes, content.RequiredPandits, content.BasePriceMinor,
            [.. content.Charges.Select(charge => new CeremonyCharge(charge.Id, charge.Name, charge.AmountMinor))],
            [.. content.Samagri.Select(item => new CeremonySamagri(item.Name, item.Description, item.Quantity, item.Unit, item.IsMandatory, PoojaCodes.Of(item.SuppliedBy)))]);
    }

    public Task<Guid?> FindOrganizationAsync(Guid panditId, CancellationToken cancellationToken) => pandits.FindOrganizationAsync(panditId, cancellationToken);

    public Task<IReadOnlyList<Guid>> ListCandidatesAsync(CeremonyNeed need, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(need);
        return schedules.ListCandidatesAsync(need.PoojaId, need.PostalCode, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, CeremonyPandit>> DescribeAsync(IReadOnlyCollection<Guid> panditIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(panditIds);
        if (panditIds.Count == 0) return new Dictionary<Guid, CeremonyPandit>();
        var services = await schedules.ListServicesAsync(panditIds, cancellationToken);
        return (await pandits.ListAsync(panditIds, cancellationToken)).ToDictionary(pandit => pandit.Id, pandit => services.TryGetValue(pandit.Id, out var own) ? new CeremonyPandit(pandit.Profile.DisplayName, own.PoojaIds, own.PostalCodes)
            : new CeremonyPandit(pandit.Profile.DisplayName, new HashSet<Guid>(), new HashSet<string>()));
    }

    public async Task LockPanditsAsync(IReadOnlyCollection<Guid> panditIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(panditIds);
        // As MySQL orders them, which is the order of the text. Every transaction with several Pandits uses this one.
        foreach (var id in panditIds.Distinct().OrderBy(id => id.ToString(), StringComparer.Ordinal)) await schedules.LockAsync(id, cancellationToken);
    }

    public Task<IReadOnlyDictionary<Guid, int>> ListFreeAsync(CeremonyNeed need, IReadOnlyDictionary<Guid, int?> pauses, CancellationToken cancellationToken) => times.ListFreeAsync(need, pauses, cancellationToken);
}
