using System.Globalization;
using System.Text.Json;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <inheritdoc cref="IPanditScheduleStore"/>
internal sealed class EfPanditScheduleStore(DharmaDbContext dbContext, PartnerLockOrder order) : IPanditScheduleStore
{
    public async Task<bool> LockAsync(Guid panditId, CancellationToken cancellationToken)
    {
        // The last level of the lock order of all partners, as for every change of a Pandit.
        order.Before(PartnerLock.Outlet);
        return (await dbContext.Database.SqlQuery<Guid>($"SELECT `Id` AS `Value` FROM `pandits` WHERE `Id` = {panditId} AND `OrganizationId` IS NOT NULL FOR UPDATE").ToListAsync(cancellationToken)).Count == 1;
    }

    public async Task<PanditScheduleDetails> GetAsync(Guid panditId, DateOnly entriesFrom, CancellationToken cancellationToken)
    {
        // The version is read first and last: without a lock, a change between the reads would otherwise mix two states under one version.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var schedule = await dbContext.PanditSchedules.AsNoTracking().SingleOrDefaultAsync(row => row.PanditId == panditId, cancellationToken);
            if (schedule is null) return new PanditScheduleDetails(panditId, PanditSchedule.Initial, 1, null);
            var periods = await dbContext.PanditWeeklyHours.AsNoTracking().Where(row => row.PanditId == panditId).ToListAsync(cancellationToken);
            var entries = await dbContext.PanditCalendarEntries.AsNoTracking().Where(row => row.PanditId == panditId && row.LastDate >= entriesFrom && row.CancelledAtUtc == null).ToListAsync(cancellationToken);
            var area = await dbContext.PanditServiceAreas.AsNoTracking().Where(row => row.PanditId == panditId).Select(row => row.PostalCode).ToListAsync(cancellationToken);
            var poojas = await dbContext.PanditPoojas.AsNoTracking().Where(row => row.PanditId == panditId && row.IsActive).Select(row => row.PoojaId).ToListAsync(cancellationToken);
            var latest = await dbContext.PanditScheduleEvents.AsNoTracking().Where(row => row.PanditId == panditId).OrderByDescending(row => row.ScheduleVersion).FirstAsync(cancellationToken);
            if (latest.ScheduleVersion != schedule.Version || await dbContext.PanditSchedules.AsNoTracking().Where(row => row.PanditId == panditId).Select(row => row.Version).SingleAsync(cancellationToken) != schedule.Version) continue;
            return new PanditScheduleDetails(panditId, ToSchedule(schedule, periods, entries) with { Area = ServiceArea.Restore(area), Poojas = PerformedPoojas.Restore(poojas) }, schedule.Version, ToChange(latest));
        }
        throw new PanditException("pandit_busy", 409, "This is being changed by someone else right now. Reload and try again.", audited: false);
    }

    public async Task StageAsync(PanditScheduleDetails before, PanditScheduleDetails after, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var change = after.LastChange ?? throw new ArgumentException("A change needs its entry in the history.", nameof(after));
        var schedule = await dbContext.PanditSchedules.SingleOrDefaultAsync(row => row.PanditId == after.PanditId, cancellationToken);
        if (schedule is null) dbContext.PanditSchedules.Add(schedule = new PanditScheduleRecord { PanditId = after.PanditId, CreatedAtUtc = change.AtUtc });
        (schedule.TimeZoneId, schedule.TravelBufferMinutes, schedule.Version, schedule.UpdatedAtUtc) = (after.Schedule.TimeZone.Id, after.Schedule.TravelBufferMinutes, after.Version, change.AtUtc);

        if (!before.Schedule.Hours.SameAs(after.Schedule.Hours)) await StageHoursAsync(after, cancellationToken);
        if (!before.Schedule.Area.SameAs(after.Schedule.Area)) await StageAreaAsync(after, change, cancellationToken);
        if (!before.Schedule.Poojas.SameAs(after.Schedule.Poojas)) await StagePoojasAsync(after, change, cancellationToken);
        var (old, next) = (before.Schedule.Entries.Select(entry => entry.Id).ToHashSet(), after.Schedule.Entries.Select(entry => entry.Id).ToHashSet());
        foreach (var entry in after.Schedule.Entries.Where(entry => !old.Contains(entry.Id)))
            dbContext.PanditCalendarEntries.Add(new PanditCalendarEntryRecord
            {
                Id = entry.Id, PanditId = after.PanditId, Kind = entry.Kind, FirstDate = entry.FirstDate, LastDate = entry.LastDate, StartMinute = entry.StartMinute, EndMinute = entry.EndMinute,
                CreatedByUserId = change.ActorUserId, CreatedAtUtc = change.AtUtc
            });
        foreach (var id in old.Where(id => !next.Contains(id)))
        {
            var record = await dbContext.PanditCalendarEntries.SingleAsync(row => row.Id == id && row.PanditId == after.PanditId, cancellationToken);
            (record.CancelledAtUtc, record.CancelledByUserId) = (change.AtUtc, change.ActorUserId);
        }
        dbContext.PanditScheduleEvents.Add(new PanditScheduleEventRecord
        {
            Id = Guid.NewGuid(), PanditId = after.PanditId, ScheduleVersion = change.Version, Action = change.Action, ActorKind = change.ActorKind, ActorUserId = change.ActorUserId, Summary = change.Summary, CreatedAtUtc = change.AtUtc
        });
    }

    /// <summary>A period that keeps its start keeps its row, because the start is part of the key.</summary>
    private async Task StageHoursAsync(PanditScheduleDetails after, CancellationToken cancellationToken)
    {
        var stored = await dbContext.PanditWeeklyHours.Where(row => row.PanditId == after.PanditId).ToListAsync(cancellationToken);
        var wanted = after.Schedule.Hours.Periods.ToDictionary(period => (period.Day, period.StartMinute));
        foreach (var row in stored)
        {
            if (wanted.Remove((row.Weekday, row.StartMinute), out var period)) row.EndMinute = period.EndMinute;
            else dbContext.PanditWeeklyHours.Remove(row);
        }
        dbContext.PanditWeeklyHours.AddRange(wanted.Values.Select(period => new PanditWeeklyHoursRecord { PanditId = after.PanditId, Weekday = period.Day, StartMinute = period.StartMinute, EndMinute = period.EndMinute }));
    }

    private async Task StageAreaAsync(PanditScheduleDetails after, ScheduleChange change, CancellationToken cancellationToken)
    {
        var stored = await dbContext.PanditServiceAreas.Where(row => row.PanditId == after.PanditId).ToListAsync(cancellationToken);
        dbContext.PanditServiceAreas.RemoveRange(stored.Where(row => !after.Schedule.Area.Serves(row.PostalCode)));
        dbContext.PanditServiceAreas.AddRange(after.Schedule.Area.PostalCodes.Except(stored.Select(row => row.PostalCode))
            .Select(code => new PanditServiceAreaRecord { PanditId = after.PanditId, PostalCode = code, CreatedByUserId = change.ActorUserId, CreatedAtUtc = change.AtUtc }));
    }

    /// <summary>A row is never removed: it says until when the Pandit performed the Pooja.</summary>
    private async Task StagePoojasAsync(PanditScheduleDetails after, ScheduleChange change, CancellationToken cancellationToken)
    {
        var stored = await dbContext.PanditPoojas.Where(row => row.PanditId == after.PanditId).ToListAsync(cancellationToken);
        var added = after.Schedule.Poojas.Ids.Except(stored.Select(row => row.PoojaId)).Select(id => new PanditPoojaRecord { PanditId = after.PanditId, PoojaId = id }).ToList();
        dbContext.PanditPoojas.AddRange(added);
        foreach (var row in stored.Concat(added).Where(row => row.IsActive != after.Schedule.Poojas.Includes(row.PoojaId)))
            (row.IsActive, row.UpdatedByUserId, row.UpdatedAtUtc) = (!row.IsActive, change.ActorUserId, change.AtUtc);
    }

    public async Task<bool> HasOwnChangesAsync(Guid panditId, int count, DateTimeOffset since, CancellationToken cancellationToken)
    {
        // The versions of one Pandit are in the order of time, so the index on them ends the search after a few rows, however long the history is.
        var at = await dbContext.PanditScheduleEvents.AsNoTracking().Where(row => row.PanditId == panditId && row.ActorKind == ScheduleActorKind.Pandit).OrderByDescending(row => row.ScheduleVersion)
            .Skip(count - 1).Take(1).Select(row => (DateTimeOffset?)row.CreatedAtUtc).SingleOrDefaultAsync(cancellationToken);
        return at >= since;
    }

    public async Task<IReadOnlyList<Guid>> ListCandidatesAsync(Guid poojaId, string postalCode, CancellationToken cancellationToken) =>
        await dbContext.PanditPoojas.AsNoTracking().Where(row => row.PoojaId == poojaId && row.IsActive)
            .Join(dbContext.PanditServiceAreas.Where(row => row.PostalCode == postalCode), row => row.PanditId, area => area.PanditId, (row, _) => row.PanditId).ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, (IReadOnlySet<Guid> PoojaIds, IReadOnlySet<string> PostalCodes)>> ListServicesAsync(IReadOnlyCollection<Guid> panditIds, CancellationToken cancellationToken)
    {
        var poojas = (await dbContext.PanditPoojas.AsNoTracking().Where(row => panditIds.Contains(row.PanditId) && row.IsActive).Select(row => new { row.PanditId, row.PoojaId }).ToListAsync(cancellationToken)).ToLookup(row => row.PanditId, row => row.PoojaId);
        var codes = (await dbContext.PanditServiceAreas.AsNoTracking().Where(row => panditIds.Contains(row.PanditId)).Select(row => new { row.PanditId, row.PostalCode }).ToListAsync(cancellationToken)).ToLookup(row => row.PanditId, row => row.PostalCode);
        return panditIds.Distinct().ToDictionary(id => id, id => ((IReadOnlySet<Guid>)poojas[id].ToHashSet(), (IReadOnlySet<string>)codes[id].ToHashSet(StringComparer.Ordinal)));
    }

    public async Task<IReadOnlyDictionary<Guid, PanditSchedule>> ListAsync(IReadOnlyCollection<Guid> panditIds, DateOnly entriesFrom, DateOnly entriesUntil, CancellationToken cancellationToken)
    {
        var schedules = await dbContext.PanditSchedules.AsNoTracking().Where(row => panditIds.Contains(row.PanditId)).ToListAsync(cancellationToken);
        var periods = (await dbContext.PanditWeeklyHours.AsNoTracking().Where(row => panditIds.Contains(row.PanditId)).ToListAsync(cancellationToken)).ToLookup(row => row.PanditId);
        var entries = (await dbContext.PanditCalendarEntries.AsNoTracking().Where(row => panditIds.Contains(row.PanditId) && row.LastDate >= entriesFrom && row.FirstDate <= entriesUntil && row.CancelledAtUtc == null)
            .ToListAsync(cancellationToken)).ToLookup(row => row.PanditId);
        return schedules.ToDictionary(row => row.PanditId, row => ToSchedule(row, periods[row.PanditId], entries[row.PanditId]));
    }

    public async Task<IReadOnlyList<ScheduleChange>> ListChangesAsync(Guid panditId, CancellationToken cancellationToken) =>
        [.. (await dbContext.PanditScheduleEvents.AsNoTracking().Where(row => row.PanditId == panditId).OrderByDescending(row => row.ScheduleVersion).ToListAsync(cancellationToken)).Select(ToChange)];

    public async Task<ScheduleChange?> FindChangeAsync(Guid panditId, long version, CancellationToken cancellationToken) =>
        await dbContext.PanditScheduleEvents.AsNoTracking().SingleOrDefaultAsync(row => row.PanditId == panditId && row.ScheduleVersion == version, cancellationToken) is { } row ? ToChange(row) : null;

    public async Task<(IReadOnlyDictionary<string, string?> Before, IReadOnlyDictionary<string, string?> After)?> FindRecordedAsync(Guid panditId, ScheduleChange change, CancellationToken cancellationToken)
    {
        // Both were written in one transaction with the same time; the version decides if there should ever be two at one moment.
        var (target, action) = (panditId.ToString(), "pandit.schedule." + ScheduleCodes.Of(change.Action));
        var records = await dbContext.AdminAuditEvents.AsNoTracking()
            .Where(row => row.TargetType == PanditCommand.Pandit && row.TargetId == target && row.OccurredAtUtc == change.AtUtc && row.Action == action && row.Outcome == AdminAuditOutcome.Succeeded && row.Changes != null)
            .Select(row => row.Changes!).ToListAsync(cancellationToken);
        var version = change.Version.ToString(CultureInfo.InvariantCulture);
        foreach (var record in records)
            if (JsonSerializer.Deserialize<RecordedValues>(record, RecordedJson) is { Before: { } before, After: { } after } && after.GetValueOrDefault("version") == version) return (before, after);
        return null;
    }

    private static readonly JsonSerializerOptions RecordedJson = new(JsonSerializerDefaults.Web);

    private sealed record RecordedValues(Dictionary<string, string?>? Before, Dictionary<string, string?>? After);

    private static PanditSchedule ToSchedule(PanditScheduleRecord schedule, IEnumerable<PanditWeeklyHoursRecord> periods, IEnumerable<PanditCalendarEntryRecord> entries) =>
        new(PanditTimeZone.Find(schedule.TimeZoneId), schedule.TravelBufferMinutes, WeeklyHours.Create(periods.Select(row => new WorkingPeriod(row.Weekday, row.StartMinute, row.EndMinute))),
            [.. entries.Select(row => CalendarEntry.Restore(row.Id, row.Kind, row.FirstDate, row.LastDate, row.StartMinute, row.EndMinute))]);

    private static ScheduleChange ToChange(PanditScheduleEventRecord row) => new(row.ScheduleVersion, row.Action, row.ActorKind, row.ActorUserId, row.Summary, row.CreatedAtUtc);
}
