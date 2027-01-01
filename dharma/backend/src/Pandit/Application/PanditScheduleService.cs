using System.Globalization;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Pandit.Application;

/// <summary>Both sides use the same rules. They differ in who may call, and in what is recorded about the caller.</summary>
internal sealed class PanditScheduleService(IPanditTransactions transactions, IPanditStore pandits, IPanditScheduleStore reads, IPoojaStore poojas, IPoojaCatalogue catalogue, IPartnerMembers members,
    TimeProvider clock) : IPanditScheduleAdministration, IOwnPanditSchedule
{
    public const string TimeReserved = "schedule_time_reserved";
    public const string ChangeLimit = "schedule_change_limit";
    private const int NamedTimes = 5;
    /// <summary>Two lists of this length and the rest fit into the summary of the history.</summary>
    private const int ListedCharacters = 440;

    // ---- reading ----

    async Task<PanditScheduleDetails> IPanditScheduleAdministration.GetAsync(Guid panditId, CancellationToken cancellationToken)
    {
        await RequireAsync(panditId, cancellationToken);
        return await ReadAsync(panditId, cancellationToken);
    }

    async Task<PanditScheduleDetails> IOwnPanditSchedule.GetAsync(Guid userId, Guid panditId, CancellationToken cancellationToken)
    {
        var organizationId = await RequireAsync(panditId, cancellationToken);
        if (await members.FindActiveMemberAsync(organizationId, userId, cancellationToken) is null) throw PanditException.NotFound();
        return await ReadAsync(panditId, cancellationToken);
    }

    public async Task<IReadOnlyList<ScheduleChange>> ListChangesAsync(Guid panditId, CancellationToken cancellationToken = default)
    {
        await RequireAsync(panditId, cancellationToken);
        return await reads.ListChangesAsync(panditId, cancellationToken);
    }

    private async Task<Guid> RequireAsync(Guid panditId, CancellationToken cancellationToken) =>
        await pandits.FindOrganizationAsync(panditId, cancellationToken) ?? throw PanditException.NotFound();

    private async Task<PanditScheduleDetails> ReadAsync(Guid panditId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return await WithPoojasAsync(Present(await reads.GetAsync(panditId, Earliest(now), cancellationToken), now), poojas, catalogue, cancellationToken);
    }

    // ---- changing ----

    public Task<PanditScheduleDetails> SetSettingsAsync(AuditActor administrator, Guid panditId, string? timeZoneId, int travelBufferMinutes, string? ifMatch, CancellationToken cancellationToken = default)
    {
        if (!PanditSchedule.IsTravelBuffer(travelBufferMinutes)) throw PanditException.InvalidField("travelBufferMinutes");
        var zone = RuleOf(() => PanditTimeZone.Find(timeZoneId));
        return ChangeAsync(administrator, ScheduleActorKind.Administrator, panditId, ScheduleAction.SettingsChanged, ifMatch, (schedule, _) =>
            schedule.TimeZone.Id == zone.Id && schedule.TravelBufferMinutes == travelBufferMinutes
                ? null
                : (schedule with { TimeZone = zone, TravelBufferMinutes = travelBufferMinutes }, string.Create(CultureInfo.InvariantCulture, $"{zone.Id}, {travelBufferMinutes} min")), cancellationToken);
    }

    public Task<PanditScheduleDetails> SetServiceAreaAsync(AuditActor administrator, Guid panditId, IReadOnlyCollection<string?> postalCodes, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var area = RuleOf(() => ServiceArea.Create(postalCodes));
        return ChangeAsync(administrator, ScheduleActorKind.Administrator, panditId, ScheduleAction.ServiceAreaChanged, ifMatch, (schedule, _) => schedule.Area.SameAs(area)
            ? null
            : (schedule with { Area = area }, Difference([.. area.PostalCodes.Except(schedule.Area.PostalCodes)], [.. schedule.Area.PostalCodes.Except(area.PostalCodes)], area.PostalCodes.Count)), cancellationToken);
    }

    public Task<PanditScheduleDetails> SetPoojasAsync(AuditActor administrator, Guid panditId, IReadOnlyCollection<Guid> poojaIds, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var performed = RuleOf(() => PerformedPoojas.Create(poojaIds));
        return ChangeAsync(administrator, ScheduleActorKind.Administrator, panditId, ScheduleAction.PoojasChanged, ifMatch, async (unit, schedule, _, ct) =>
        {
            if (schedule.Poojas.SameAs(performed)) return null;
            var known = (await unit.Poojas.ListReferencesAsync([.. performed.Ids.Union(schedule.Poojas.Ids)], ct)).ToDictionary(pooja => pooja.Id);
            var added = performed.Ids.Except(schedule.Poojas.Ids).ToArray();
            if (added.Any(id => !known.ContainsKey(id))) throw PoojaErrors.NotFound();
            // One that was archived later may stay in the list, so that the others can still be changed. Customers cannot see it anyway.
            if (added.Any(id => known[id].IsArchived)) throw new PanditException(PoojaLife.IsArchived, 409, "An archived Pooja cannot be added. Reload the catalogue and try again.");
            string[] NamesOf(IEnumerable<Guid> ids) => [.. ids.Select(id => known[id].Name).Order(StringComparer.Ordinal)];
            return (schedule with { Poojas = performed }, Difference(NamesOf(added), NamesOf(schedule.Poojas.Ids.Except(performed.Ids)), performed.Ids.Count));
        }, cancellationToken);
    }

    Task<PanditScheduleDetails> IPanditScheduleAdministration.SetHoursAsync(AuditActor administrator, Guid panditId, IReadOnlyCollection<WorkingPeriod> periods, string? ifMatch, CancellationToken cancellationToken) =>
        SetHoursAsync(administrator, ScheduleActorKind.Administrator, panditId, periods, ifMatch, cancellationToken);

    Task<PanditScheduleDetails> IOwnPanditSchedule.SetHoursAsync(AuditActor pandit, Guid panditId, IReadOnlyCollection<WorkingPeriod> periods, string? ifMatch, CancellationToken cancellationToken) =>
        SetHoursAsync(pandit, ScheduleActorKind.Pandit, panditId, periods, ifMatch, cancellationToken);

    Task<PanditScheduleDetails> IPanditScheduleAdministration.AddEntryAsync(AuditActor administrator, Guid panditId, CalendarEntryInput entry, string? ifMatch, CancellationToken cancellationToken) =>
        AddEntryAsync(administrator, ScheduleActorKind.Administrator, panditId, entry, ifMatch, cancellationToken);

    Task<PanditScheduleDetails> IOwnPanditSchedule.AddEntryAsync(AuditActor pandit, Guid panditId, CalendarEntryInput entry, string? ifMatch, CancellationToken cancellationToken) =>
        AddEntryAsync(pandit, ScheduleActorKind.Pandit, panditId, entry, ifMatch, cancellationToken);

    Task<PanditScheduleDetails> IPanditScheduleAdministration.CancelEntryAsync(AuditActor administrator, Guid panditId, Guid entryId, string? ifMatch, CancellationToken cancellationToken) =>
        CancelEntryAsync(administrator, ScheduleActorKind.Administrator, panditId, entryId, ifMatch, cancellationToken);

    Task<PanditScheduleDetails> IOwnPanditSchedule.CancelEntryAsync(AuditActor pandit, Guid panditId, Guid entryId, string? ifMatch, CancellationToken cancellationToken) =>
        CancelEntryAsync(pandit, ScheduleActorKind.Pandit, panditId, entryId, ifMatch, cancellationToken);

    private Task<PanditScheduleDetails> SetHoursAsync(AuditActor actor, ScheduleActorKind side, Guid panditId, IReadOnlyCollection<WorkingPeriod> periods, string? ifMatch, CancellationToken cancellationToken)
    {
        var hours = RuleOf(() => WeeklyHours.Create(periods));
        return ChangeAsync(actor, side, panditId, ScheduleAction.HoursChanged, ifMatch, (schedule, _) => schedule.Hours.SameAs(hours) ? null : (schedule with { Hours = hours }, Describe(hours)), cancellationToken);
    }

    private Task<PanditScheduleDetails> AddEntryAsync(AuditActor actor, ScheduleActorKind side, Guid panditId, CalendarEntryInput input, string? ifMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var id = Guid.NewGuid();
        return ChangeAsync(actor, side, panditId, ScheduleAction.EntryAdded, ifMatch, (schedule, now) =>
        {
            var entry = CalendarEntry.Create(id, input.Kind, input.FirstDate, input.LastDate, input.StartMinute, input.EndMinute, schedule.TimeZone.DateAt(now));
            return (schedule.With(entry, schedule.TimeZone.DateAt(now)), Describe(entry));
        }, cancellationToken);
    }

    private Task<PanditScheduleDetails> CancelEntryAsync(AuditActor actor, ScheduleActorKind side, Guid panditId, Guid entryId, string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(actor, side, panditId, ScheduleAction.EntryCancelled, ifMatch, (schedule, now) =>
        {
            // The past stays as it was.
            var entry = schedule.Entries.SingleOrDefault(entry => entry.Id == entryId && entry.LastDate >= schedule.TimeZone.DateAt(now))
                ?? throw new PanditException("schedule_entry_not_found", 404, "This exception does not exist, or it is over or cancelled already.");
            return (schedule with { Entries = [.. schedule.Entries.Where(other => other != entry)] }, Describe(entry));
        }, cancellationToken);

    /// <param name="actor">Who changes.</param>
    /// <param name="side">On whose side.</param>
    /// <param name="panditId">The Pandit.</param>
    /// <param name="action">For the history and the audit.</param>
    /// <param name="ifMatch">The version of the schedule.</param>
    /// <param name="change">The new schedule and its short description, or null if nothing changes.</param>
    /// <param name="cancellationToken">Cancels until the commit starts.</param>
    private Task<PanditScheduleDetails> ChangeAsync(AuditActor actor, ScheduleActorKind side, Guid panditId, ScheduleAction action, string? ifMatch,
        Func<PanditSchedule, DateTimeOffset, (PanditSchedule Schedule, string Summary)?> change, CancellationToken cancellationToken) =>
        ChangeAsync(actor, side, panditId, action, ifMatch, (_, schedule, now, _) => Task.FromResult(change(schedule, now)), cancellationToken);

    private Task<PanditScheduleDetails> ChangeAsync(AuditActor actor, ScheduleActorKind side, Guid panditId, ScheduleAction action, string? ifMatch,
        Func<PanditUnit, PanditSchedule, DateTimeOffset, CancellationToken, Task<(PanditSchedule Schedule, string Summary)?>> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var expected = PanditETag.Require(ifMatch, 's');
        return transactions.RunAsync(new PanditCommand(actor, "pandit.schedule." + ScheduleCodes.Of(action), PanditCommand.Pandit, panditId), async (unit, ct) =>
        {
            // Account, or membership and account, before the Pandit: the lock order of all partners.
            var organizationId = await unit.Store.FindOrganizationAsync(panditId, ct) ?? throw PanditException.NotFound();
            if (side == ScheduleActorKind.Administrator) await unit.RequireActiveAdministratorAsync(ct);
            else if (await unit.Members.LockActiveMemberAsync(organizationId, actor.UserId, ct) is null) throw PanditException.NotFound();
            if (!await unit.Schedules.LockAsync(panditId, ct)) throw PanditException.NotFound();

            var now = unit.Now;
            var before = await unit.Schedules.GetAsync(panditId, Earliest(now), ct);
            PanditETag.RequireCurrent(expected, before.Version);
            if (await change(unit, before.Schedule, now, ct) is not { } changed) return await WithPoojasAsync(Present(before, now), unit.Poojas, unit.Catalogue, ct);
            if (side == ScheduleActorKind.Pandit) await RequireChangesLeftAsync(unit, panditId, before.Schedule.TimeZone, now, ct);
            await RequireNoReservedTimeOutsideAsync(unit, panditId, changed.Schedule, now, ct);

            var after = new PanditScheduleDetails(panditId, changed.Schedule, before.Version + 1, new ScheduleChange(before.Version + 1, action, side, actor.UserId, changed.Summary, now));
            var answer = await WithPoojasAsync(Present(after, now), unit.Poojas, unit.Catalogue, ct);
            await unit.Schedules.StageAsync(before, after, ct);
            unit.Record(panditId, now, new Dictionary<string, string?> { ["version"] = Text(before.Version) },
                new Dictionary<string, string?> { ["version"] = Text(after.Version), ["changedBy"] = ScheduleCodes.Of(side), ["change"] = changed.Summary });
            return answer;
        }, cancellationToken);
    }

    /// <summary>The history can never be cleared, so nobody but an administrator may fill it without end. Not audited for the same reason.</summary>
    private static async Task RequireChangesLeftAsync(PanditUnit unit, Guid panditId, PanditTimeZone zone, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await unit.Schedules.HasOwnChangesAsync(panditId, ScheduleLimits.MaxOwnChangesPerDay, zone.StartOf(zone.DateAt(now)), cancellationToken))
            throw new PanditException(ChangeLimit, 429, $"The schedule was changed {ScheduleLimits.MaxOwnChangesPerDay} times today, which is the limit. Try again tomorrow, or ask Dharma for the change.", audited: false);
    }

    /// <summary>One rule for every change: nobody can take the time of a confirmed ceremony away by editing a schedule.</summary>
    private static async Task RequireNoReservedTimeOutsideAsync(PanditUnit unit, Guid panditId, PanditSchedule schedule, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var outside = (await unit.Reserved.ListAsync([panditId], now, cancellationToken))[panditId].Where(time => !schedule.Covers(time)).OrderBy(time => time.StartsAtUtc).ToList();
        if (outside.Count == 0) return;
        string Describe(TimeSpanUtc time)
        {
            var (start, end) = (schedule.TimeZone.LocalTimeAt(time.StartsAtUtc), schedule.TimeZone.LocalTimeAt(time.EndsAtUtc));
            return string.Create(CultureInfo.InvariantCulture, $"{start:yyyy-MM-dd HH:mm}–{(start.Date == end.Date ? "" : $"{end:yyyy-MM-dd} ")}{end:HH:mm}");
        }
        var more = outside.Count > NamedTimes ? string.Create(CultureInfo.InvariantCulture, $" and {outside.Count - NamedTimes} more") : "";
        throw new PanditException(TimeReserved, 409, $"Nothing was changed, because these ceremonies would lie outside the working time: {string.Join(", ", outside.Take(NamedTimes).Select(Describe))}{more}.");
    }

    /// <summary>A ceremony takes at most a day and can run at this moment, so exceptions of the last days still count for the rule.</summary>
    private static DateOnly Earliest(DateTimeOffset now) => DateOnly.FromDateTime(now.UtcDateTime).AddDays(-3);

    /// <summary>What callers get: without exceptions that are over, in order.</summary>
    private static PanditScheduleDetails Present(PanditScheduleDetails details, DateTimeOffset now)
    {
        var today = details.Schedule.TimeZone.DateAt(now);
        return details with
        {
            Schedule = details.Schedule with
            {
                Entries = [.. details.Schedule.Entries.Where(entry => entry.LastDate >= today).OrderBy(entry => entry.FirstDate).ThenBy(entry => entry.StartMinute).ThenBy(entry => entry.LastDate).ThenBy(entry => entry.Id)]
            }
        };
    }

    private static async Task<PanditScheduleDetails> WithPoojasAsync(PanditScheduleDetails details, IPoojaStore poojas, IPoojaCatalogue catalogue, CancellationToken cancellationToken)
    {
        var ids = details.Schedule.Poojas.Ids;
        if (ids.Count == 0) return details;
        var published = await catalogue.FindTermsAsync(ids, cancellationToken);
        return details with { Poojas = [.. (await poojas.ListReferencesAsync(ids, cancellationToken)).Select(pooja => new PerformedPooja(pooja.Id, pooja.Name, published.ContainsKey(pooja.Id)))] };
    }

    /// <summary>A mistake in the request is refused before a transaction begins, with the same answer as inside of one.</summary>
    private static T RuleOf<T>(Func<T> create)
    {
        try
        {
            return create();
        }
        catch (PanditRuleException refusal)
        {
            throw PanditException.From(refusal);
        }
    }

    private static string Text(long version) => version.ToString(CultureInfo.InvariantCulture);

    /// <summary>For example <c>mon 09:00-12:00 15:00-18:00; tue 09:00-12:00</c>. At most 7 × (4 + 6 × 12) characters.</summary>
    private static string Describe(WeeklyHours hours) => hours.Periods.Count == 0 ? "none"
        : string.Join("; ", hours.Periods.GroupBy(period => period.Day).Select(day => ScheduleCodes.Of(day.Key)[..3] + " " + string.Join(' ', day.Select(period => Range(period.StartMinute, period.EndMinute)))));

    private static string Describe(CalendarEntry entry)
    {
        var days = ScheduleCodes.Date(entry.FirstDate) + (entry.LastDate == entry.FirstDate ? "" : " to " + ScheduleCodes.Date(entry.LastDate));
        return $"{ScheduleCodes.Of(entry.Kind)} {days}" + (entry is { StartMinute: { } start, EndMinute: { } end } ? " " + Range(start, end) : "");
    }

    /// <summary>For example <c>3 in total; added 411001, 411002; removed 411005</c>. A long list is cut off, with the number of the rest.</summary>
    private static string Difference(string[] added, string[] removed, int total)
    {
        static string List(string[] values)
        {
            var length = 0;
            var listed = values.TakeWhile(value => (length += value.Length + 2) <= ListedCharacters).ToArray();
            return string.Join(", ", listed) + (listed.Length == values.Length ? "" : string.Create(CultureInfo.InvariantCulture, $" and {values.Length - listed.Length} more"));
        }
        return string.Create(CultureInfo.InvariantCulture, $"{total} in total") + (added.Length == 0 ? "" : "; added " + List(added)) + (removed.Length == 0 ? "" : "; removed " + List(removed));
    }

    private static string Range(int startMinute, int endMinute) => $"{ScheduleCodes.Time(startMinute)}-{ScheduleCodes.Time(endMinute)}";
}
