using System.Data;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Pandit.Application;

/// <param name="StartsAt">With the offset at the place of the ceremony.</param>
/// <param name="EndsAt">Likewise. It can be on the next day.</param>
public sealed record AvailableTime(DateTimeOffset StartsAt, DateTimeOffset EndsAt);

/// <param name="PoojaId">The Pooja.</param>
/// <param name="PostalCode">Of the place of the ceremony.</param>
/// <param name="FirstDate">There.</param>
/// <param name="LastDate">Included. At most 31 days.</param>
public sealed record FreeTimesQuery(Guid PoojaId, string? PostalCode, DateOnly FirstDate, DateOnly LastDate);

/// <summary>Nothing in it says who is free, how many are, or why nobody is.</summary>
/// <param name="Terms">What the times were worked out with.</param>
/// <param name="IsAreaServed">Whether enough Pandits perform this Pooja there at all.</param>
/// <param name="Times">By start.</param>
public sealed record PoojaAvailability(PoojaTerms Terms, bool IsAreaServed, IReadOnlyList<AvailableTime> Times);

/// <summary>
/// The times at which as many Pandits are free as a Pooja needs. Customers ask for them through
/// Dharma.Api, with a limit of requests. Phase 5 must check a time again under the locks before it reserves it.
/// </summary>
public interface IPanditAvailability
{
    /// <summary>Null for a Pooja that customers cannot see.</summary>
    Task<PoojaAvailability?> FindAsync(FreeTimesQuery query, CancellationToken cancellationToken = default);
}

/// <param name="Terms">Null as long as customers cannot see the Pooja.</param>
/// <param name="Times">When this Pandit is free. The Pooja can need further ones.</param>
/// <param name="Missing">Codes for everything that stands in the way. Empty exactly if there are times.</param>
public sealed record ScheduleCheck(PoojaTerms? Terms, IReadOnlyList<AvailableTime> Times, IReadOnlyList<string> Missing);

/// <summary>For administrators only: the API must check its administrator policy before it calls the method. It reads and changes nothing.</summary>
public interface IPanditScheduleCheck
{
    public const string PoojaNotPublished = "pooja_not_published";
    public const string PoojaNotPerformed = "pooja_not_performed";
    public const string AreaNotServed = "pin_code_not_served";
    /// <summary>Less than 24 hours or more than 90 days ahead.</summary>
    public const string OutsideWindow = "outside_booking_window";
    public const string NoWorkingTime = "no_working_time";
    public const string WorkingTimeTooShort = "working_time_too_short";
    public const string TimeReserved = "time_reserved";

    /// <summary>The times of one Pandit on one day at the place of the ceremony, or why there are none.</summary>
    Task<ScheduleCheck> CheckAsync(Guid panditId, Guid poojaId, string? postalCode, DateOnly day, CancellationToken cancellationToken = default);
}

/// <summary>For bookings, inside their transaction and under their locks. The same calculation as for everybody else.</summary>
internal interface IPanditTimeCheck
{
    bool IsStart(DateTimeOffset startsAt, DateTimeOffset now);
    /// <inheritdoc cref="ICeremonyPlanner.ListFreeAsync"/>
    Task<IReadOnlyDictionary<Guid, int>> ListFreeAsync(CeremonyNeed need, IReadOnlyDictionary<Guid, int?> pauses, CancellationToken cancellationToken);
}

/// <summary>
/// Both answers come from the same calculation. All of it is read in one snapshot (<c>REPEATABLE READ</c>, without locks): otherwise parts of two
/// states of a schedule could add up to a time that was never free.
/// </summary>
internal sealed class PanditAvailabilityService(ITransactionBoundary transactions, IPoojaStore poojas, IPoojaCatalogue catalogue, IPanditStore pandits, IPartnerMembers members, IPanditScheduleStore schedules,
    IPanditReservedTimes reserved, TimeProvider clock) : IPanditAvailability, IPanditScheduleCheck, IPanditTimeCheck
{
    private static readonly TransactionSettings Snapshot = new(IsolationLevel.RepeatableRead, LockWaitSeconds: 5);

    public async Task<PoojaAvailability?> FindAsync(FreeTimesQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var postalCode = RequirePostalCode(query.PostalCode);
        if (query.LastDate < query.FirstDate || query.LastDate.DayNumber - query.FirstDate.DayNumber >= PanditAvailability.MaxDaysPerRequest) throw PanditException.InvalidField("lastDate");
        PoojaAvailability? answer = null;
        await transactions.ExecuteAsync(async ct => answer = await ReadTimesAsync(query, postalCode, ct), Snapshot, cancellationToken);
        return answer;
    }

    private async Task<PoojaAvailability?> ReadTimesAsync(FreeTimesQuery query, string postalCode, CancellationToken cancellationToken)
    {
        if ((await catalogue.FindTermsAsync([query.PoojaId], cancellationToken)).GetValueOrDefault(query.PoojaId) is not { } terms) return null;
        var candidates = await pandits.ListAsync(await schedules.ListCandidatesAsync(query.PoojaId, postalCode, cancellationToken), cancellationToken);
        var ready = (await MissingAsync(candidates, cancellationToken)).Where(pandit => pandit.Value.Count == 0).Select(pandit => pandit.Key).ToArray();
        if (ready.Length < terms.RequiredPandits) return new PoojaAvailability(terms, false, []);
        var starts = PanditAvailability.Starts(PanditAvailability.Place, query.FirstDate, query.LastDate, clock.GetUtcNow());
        if (starts.Count == 0) return new PoojaAvailability(terms, true, []);
        var states = (await StatesAsync(ready, starts, terms, cancellationToken)).Values;
        return new PoojaAvailability(terms, true, Times(PanditAvailability.Offered([.. states], starts, terms.RequiredPandits), terms));
    }

    public async Task<ScheduleCheck> CheckAsync(Guid panditId, Guid poojaId, string? postalCode, DateOnly day, CancellationToken cancellationToken = default)
    {
        var code = RequirePostalCode(postalCode);
        ScheduleCheck answer = null!;
        await transactions.ExecuteAsync(async ct => answer = await ReadCheckAsync(panditId, poojaId, code, day, ct), Snapshot, cancellationToken);
        return answer;
    }

    private async Task<ScheduleCheck> ReadCheckAsync(Guid panditId, Guid poojaId, string postalCode, DateOnly day, CancellationToken cancellationToken)
    {
        var pandit = await pandits.GetAsync(panditId, cancellationToken) ?? throw PanditException.NotFound();
        if ((await poojas.ListReferencesAsync([poojaId], cancellationToken)).Count == 0) throw PoojaErrors.NotFound();
        var missing = new List<string>((await MissingAsync([pandit], cancellationToken))[panditId]);
        var schedule = (await schedules.GetAsync(panditId, day, cancellationToken)).Schedule;
        var terms = (await catalogue.FindTermsAsync([poojaId], cancellationToken)).GetValueOrDefault(poojaId);
        if (terms is null) missing.Add(IPanditScheduleCheck.PoojaNotPublished);
        if (!schedule.Poojas.Includes(poojaId)) missing.Add(IPanditScheduleCheck.PoojaNotPerformed);
        if (!schedule.Area.Serves(postalCode)) missing.Add(IPanditScheduleCheck.AreaNotServed);

        var starts = PanditAvailability.Starts(PanditAvailability.Place, day, day, clock.GetUtcNow());
        if (starts.Count == 0) missing.Add(IPanditScheduleCheck.OutsideWindow);
        // Without a duration nothing can be said about the day.
        if (starts.Count == 0 || terms is null) return new ScheduleCheck(terms, [], missing);
        var states = (await StatesAsync([panditId], starts, terms, cancellationToken)).GetValueOrDefault(panditId) ?? [.. starts.Select(_ => StartState.NotWorking)];
        // The one that came closest.
        if (!states.Contains(StartState.Free))
            missing.Add(states.Contains(StartState.Reserved) ? IPanditScheduleCheck.TimeReserved : states.Contains(StartState.TooShort) ? IPanditScheduleCheck.WorkingTimeTooShort : IPanditScheduleCheck.NoWorkingTime);
        return new ScheduleCheck(terms, missing.Count > 0 ? [] : Times(PanditAvailability.Offered([states], starts, 1), terms), missing);
    }

    public bool IsStart(DateTimeOffset startsAt, DateTimeOffset now)
    {
        var date = PanditAvailability.Place.DateAt(startsAt);
        return PanditAvailability.Starts(PanditAvailability.Place, date, date, now).Contains(startsAt);
    }

    public async Task<IReadOnlyDictionary<Guid, int>> ListFreeAsync(CeremonyNeed need, IReadOnlyDictionary<Guid, int?> pauses, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(need);
        ArgumentNullException.ThrowIfNull(pauses);
        var asked = pauses.Keys.ToArray();
        if (need.ChecksServices) asked = [.. asked.Intersect(await schedules.ListCandidatesAsync(need.PoojaId, need.PostalCode, cancellationToken))];
        var ready = (await MissingAsync(await pandits.ListAsync(asked, cancellationToken), cancellationToken)).Where(pandit => pandit.Value.Count == 0).Select(pandit => pandit.Key).ToArray();
        var (start, free) = (need.StartsAtUtc, new Dictionary<Guid, int>());
        if (ready.Length == 0) return free;
        var occupied = await reserved.ListAsync(ready, start.AddMinutes(-ScheduleLimits.MaxTravelBufferMinutes), cancellationToken);
        foreach (var (id, schedule) in await schedules.ListAsync(ready, DateOnly.FromDateTime(start.UtcDateTime).AddDays(-3), DateOnly.FromDateTime(start.AddMinutes(need.DurationMinutes).UtcDateTime).AddDays(3), cancellationToken))
        {
            // A pause that was agreed stays as it was agreed.
            var pause = pauses[id] ?? schedule.TravelBufferMinutes;
            if (PanditAvailability.StatesOf(schedule with { TravelBufferMinutes = pause }, occupied[id].Where(other => other.BookingId != need.BookingId), [start], need.DurationMinutes)[0] == StartState.Free) free.Add(id, pause);
        }
        return free;
    }

    /// <summary>What <see cref="PanditReadiness"/> says about each of them. No other rule decides whether Dharma works with a Pandit.</summary>
    private async Task<Dictionary<Guid, IReadOnlyList<string>>> MissingAsync(IReadOnlyList<PanditDetails> candidates, CancellationToken cancellationToken)
    {
        var reachable = (await members.ListReachableOwnersAsync([.. candidates.Select(pandit => pandit.Provider.OrganizationId)], cancellationToken)).Select(member => member.OrganizationId).ToHashSet();
        return candidates.ToDictionary(pandit => pandit.Id, pandit => PanditReadiness.Missing(pandit.Provider, pandit.Verification, reachable.Contains(pandit.Provider.OrganizationId)));
    }

    /// <summary>A Pandit without a schedule is missing in the answer.</summary>
    private async Task<Dictionary<Guid, IReadOnlyList<StartState>>> StatesAsync(IReadOnlyCollection<Guid> panditIds, IReadOnlyList<DateTimeOffset> starts, PoojaTerms terms, CancellationToken cancellationToken)
    {
        // Pauses differ, so what is over before the longest one has passed plays no part for anybody.
        var occupied = await reserved.ListAsync(panditIds, starts[0].AddMinutes(-ScheduleLimits.MaxTravelBufferMinutes), cancellationToken);
        // Dates in any time zone, and the day before and after for work over midnight.
        var (from, until) = (DateOnly.FromDateTime(starts[0].UtcDateTime).AddDays(-3), DateOnly.FromDateTime(starts[^1].AddMinutes(terms.DurationMinutes).UtcDateTime).AddDays(3));
        return (await schedules.ListAsync(panditIds, from, until, cancellationToken))
            .ToDictionary(entry => entry.Key, entry => PanditAvailability.StatesOf(entry.Value, occupied[entry.Key], starts, terms.DurationMinutes));
    }

    private static AvailableTime[] Times(IEnumerable<DateTimeOffset> starts, PoojaTerms terms) =>
        [.. starts.Select(start => new AvailableTime(PanditAvailability.Place.LocalTimeAt(start), PanditAvailability.Place.LocalTimeAt(start.AddMinutes(terms.DurationMinutes))))];

    private static string RequirePostalCode(string? postalCode) => ServiceArea.IsPostalCode(postalCode) ? postalCode!
        : throw new PanditException(ServiceArea.InvalidPostalCode, 400, "A PIN code has 6 digits and does not start with 0.", audited: false, field: "postalCode");
}
