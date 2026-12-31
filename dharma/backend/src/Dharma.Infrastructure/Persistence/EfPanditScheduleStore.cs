using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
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
            var latest = await dbContext.PanditScheduleEvents.AsNoTracking().Where(row => row.PanditId == panditId).OrderByDescending(row => row.ScheduleVersion).FirstAsync(cancellationToken);
            if (latest.ScheduleVersion != schedule.Version || await dbContext.PanditSchedules.AsNoTracking().Where(row => row.PanditId == panditId).Select(row => row.Version).SingleAsync(cancellationToken) != schedule.Version) continue;
            return new PanditScheduleDetails(panditId, new PanditSchedule(PanditTimeZone.Find(schedule.TimeZoneId), schedule.TravelBufferMinutes,
                WeeklyHours.Create(periods.Select(row => new WorkingPeriod(row.Weekday, row.StartMinute, row.EndMinute))),
                [.. entries.Select(row => CalendarEntry.Restore(row.Id, row.Kind, row.FirstDate, row.LastDate, row.StartMinute, row.EndMinute))]), schedule.Version, ToChange(latest));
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

    public async Task<IReadOnlyList<ScheduleChange>> ListChangesAsync(Guid panditId, CancellationToken cancellationToken) =>
        [.. (await dbContext.PanditScheduleEvents.AsNoTracking().Where(row => row.PanditId == panditId).OrderByDescending(row => row.ScheduleVersion).ToListAsync(cancellationToken)).Select(ToChange)];

    private static ScheduleChange ToChange(PanditScheduleEventRecord row) => new(row.ScheduleVersion, row.Action, row.ActorKind, row.ActorUserId, row.Summary, row.CreatedAtUtc);
}

/// <summary>The truth until phase 5: there are no bookings, so no time is reserved. See <see cref="IPanditReservedTimes"/>.</summary>
internal sealed class NoPanditReservedTimes : IPanditReservedTimes
{
    public Task<IReadOnlyList<TimeSpanUtc>> ListAsync(Guid panditId, DateTimeOffset endingAfter, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TimeSpanUtc>>([]);
}
