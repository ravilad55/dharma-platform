using System.Globalization;

namespace Dharma.Pandit.Domain;

/// <summary>
/// The time zone of a schedule. Hours and exceptions are times on a clock there; the time zone of the server plays no part. India never changes its
/// clocks, but the rules for a change are fixed: a skipped time means the moment of the change, and of a time that occurs twice a period uses the
/// first one to begin and the second one to end.
/// </summary>
public sealed class PanditTimeZone
{
    public const string Unknown = "time_zone_unknown";
    public const string DefaultId = "Asia/Kolkata";

    private readonly TimeZoneInfo zone;

    private PanditTimeZone(string id, TimeZoneInfo zone) => (Id, this.zone) = (id, zone);

    /// <summary>The IANA name.</summary>
    public string Id { get; }

    /// <param name="id">An IANA name, spelled exactly. Windows names are refused, so that a stored name means the same on every server.</param>
    public static PanditTimeZone Find(string? id)
    {
        if (!string.IsNullOrWhiteSpace(id) && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) && zone.HasIanaId && string.Equals(zone.Id, id, StringComparison.Ordinal) && KeepsQuarters(zone))
            return new PanditTimeZone(id, zone);
        throw new PanditRuleException(Unknown, "The time zone is unknown. Use an IANA name such as Asia/Kolkata.");
    }

    public DateOnly DateAt(DateTimeOffset instant) => DateOnly.FromDateTime(LocalTimeAt(instant).DateTime);

    public DateTimeOffset LocalTimeAt(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, zone);

    /// <summary>The first moment of a day.</summary>
    public DateTimeOffset StartOf(DateOnly date) => BeginOf(date, 0);

    /// <summary>When a period begins that starts at this minute of the day.</summary>
    internal DateTimeOffset BeginOf(DateOnly date, int minute) => InstantOf(date, minute, last: false);

    /// <summary>When a period ends. Minute 1440 is the beginning of the next day.</summary>
    internal DateTimeOffset EndOf(DateOnly date, int minute) => InstantOf(date, minute, last: minute < ScheduleLimits.MinutesPerDay);

    private DateTimeOffset InstantOf(DateOnly date, int minute, bool last)
    {
        var local = date.ToDateTime(TimeOnly.MinValue).AddMinutes(minute);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        if (!zone.IsAmbiguousTime(local)) return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
        var offsets = zone.GetAmbiguousTimeOffsets(local);
        // The larger offset is the earlier moment.
        return new DateTimeOffset(local, last ? offsets.Min() : offsets.Max()).ToUniversalTime();
    }

    /// <summary>Later phases reserve quarters of an hour in UTC. They must be quarters on the clock there, too.</summary>
    private static bool KeepsQuarters(TimeZoneInfo zone)
    {
        static bool Whole(TimeSpan time) => time.Ticks % (ScheduleLimits.StepMinutes * TimeSpan.TicksPerMinute) == 0;
        return Whole(zone.BaseUtcOffset) && zone.GetAdjustmentRules().Where(rule => rule.DateEnd.Year >= 2026).All(rule => Whole(rule.BaseUtcOffsetDelta) && Whole(rule.DaylightDelta));
    }
}

/// <summary>Limits of a schedule. Apart from the step and the pause they only catch typing mistakes.</summary>
public static class ScheduleLimits
{
    public const int MinutesPerDay = 24 * 60;
    /// <summary>Everything is planned in quarters of an hour, as the duration of a Pooja.</summary>
    public const int StepMinutes = 15;
    public const int MaxPeriodsPerDay = 6;
    /// <summary>The last day of an exception, counted from today.</summary>
    public const int MaxDaysAhead = 400;
    /// <summary>Decision N8, an assumption for the pilot.</summary>
    public const int DefaultTravelBufferMinutes = 60;
    public const int MaxTravelBufferMinutes = 240;
    /// <summary>Days off and holidays together that are not over or cancelled. This and the next three were decided for phase 4B.</summary>
    public const int MaxWholeDayEntries = 60;
    public const int MaxUnavailableEntries = 200;
    public const int MaxSpecialHoursEntries = 200;
    /// <summary>Changes of a Pandit on one day in the time zone of the schedule. Those of administrators do not count.</summary>
    public const int MaxOwnChangesPerDay = 200;

    public static bool IsPeriod(int startMinute, int endMinute) =>
        startMinute >= 0 && endMinute <= MinutesPerDay && startMinute < endMinute && startMinute % StepMinutes == 0 && endMinute % StepMinutes == 0;
}

/// <summary>Working time on one weekday, in minutes since midnight. It includes the start and excludes the end; 1440 is midnight at the end of the day.</summary>
public readonly record struct WorkingPeriod(DayOfWeek Day, int StartMinute, int EndMinute);

/// <summary>
/// The hours of a normal week. A break is the gap between two periods, and a weekday without a period is a day off. Work past midnight is a period
/// until midnight and another one from midnight on the next day.
/// </summary>
public sealed class WeeklyHours
{
    public const string Invalid = "schedule_hours_invalid";
    public const string Overlap = "schedule_hours_overlap";

    private WeeklyHours(WorkingPeriod[] periods) => Periods = Array.AsReadOnly(periods);

    public static WeeklyHours None { get; } = new([]);

    /// <summary>From Monday on, by start.</summary>
    public IReadOnlyList<WorkingPeriod> Periods { get; }

    /// <summary>Periods may touch, but not overlap.</summary>
    public static WeeklyHours Create(IEnumerable<WorkingPeriod> periods)
    {
        ArgumentNullException.ThrowIfNull(periods);
        // Sunday is 0 in .NET, but the week of a schedule begins on Monday.
        var ordered = periods.OrderBy(period => ((int)period.Day + 6) % 7).ThenBy(period => period.StartMinute).ThenBy(period => period.EndMinute).ToArray();
        if (ordered.Any(period => !Enum.IsDefined(period.Day) || !ScheduleLimits.IsPeriod(period.StartMinute, period.EndMinute)))
            throw new PanditRuleException(Invalid, "A period must end after it starts, on the same day, in steps of 15 minutes.");
        if (ordered.GroupBy(period => period.Day).Any(day => day.Count() > ScheduleLimits.MaxPeriodsPerDay))
            throw new PanditRuleException(Invalid, $"A day has at most {ScheduleLimits.MaxPeriodsPerDay} periods.");
        for (var index = 1; index < ordered.Length; index++)
            if (ordered[index].Day == ordered[index - 1].Day && ordered[index].StartMinute < ordered[index - 1].EndMinute)
                throw new PanditRuleException(Overlap, $"Two periods on {ordered[index].Day} overlap.");
        return new WeeklyHours(ordered);
    }

    public bool SameAs(WeeklyHours other) => other is not null && Periods.SequenceEqual(other.Periods);
}

public enum CalendarEntryKind
{
    /// <summary>One or more whole days.</summary>
    DayOff = 1,
    /// <summary>The same for a holiday or festival. There are no holidays for all Pandits (decision N10).</summary>
    Holiday = 2,
    /// <summary>A part of one day.</summary>
    Unavailable = 3,
    /// <summary>Additional working time on one day.</summary>
    SpecialHours = 4
}

/// <summary>
/// One exception from the weekly hours. There is deliberately no text: the reason for an absence can be private. An entry is never changed, only
/// cancelled.
/// </summary>
public sealed record CalendarEntry
{
    public const string Invalid = "schedule_entry_invalid";
    public const string TooMany = "schedule_entry_limit";

    private CalendarEntry(Guid id, CalendarEntryKind kind, DateOnly firstDate, DateOnly lastDate, int? startMinute, int? endMinute) =>
        (Id, Kind, FirstDate, LastDate, StartMinute, EndMinute) = (id, kind, firstDate, lastDate, startMinute, endMinute);

    public Guid Id { get; }
    public CalendarEntryKind Kind { get; }
    public DateOnly FirstDate { get; }
    /// <summary>Included.</summary>
    public DateOnly LastDate { get; }
    /// <summary>Null exactly for whole days.</summary>
    public int? StartMinute { get; }
    public int? EndMinute { get; }

    public static bool HasTimes(CalendarEntryKind kind) => kind is CalendarEntryKind.Unavailable or CalendarEntryKind.SpecialHours;

    /// <param name="id">Of the new entry.</param>
    /// <param name="kind">What it means.</param>
    /// <param name="firstDate">Today or later.</param>
    /// <param name="lastDate">Included. For an entry with times the same day.</param>
    /// <param name="startMinute">Only for an entry with times.</param>
    /// <param name="endMinute">Likewise.</param>
    /// <param name="today">The date in the time zone of the schedule.</param>
    public static CalendarEntry Create(Guid id, CalendarEntryKind kind, DateOnly firstDate, DateOnly lastDate, int? startMinute, int? endMinute, DateOnly today)
    {
        if (id == Guid.Empty) throw new ArgumentException("An id is required.", nameof(id));
        if (!IsConsistent(kind, firstDate, lastDate, startMinute, endMinute))
            throw new PanditRuleException(Invalid, "Whole days need a first and a last day. An unavailable time or special hours need one day and times in steps of 15 minutes.");
        if (firstDate < today || lastDate > today.AddDays(ScheduleLimits.MaxDaysAhead))
            throw new PanditRuleException(Invalid, $"Choose days from today up to {ScheduleLimits.MaxDaysAhead} days ahead.");
        return new CalendarEntry(id, kind, firstDate, lastDate, startMinute, endMinute);
    }

    /// <summary>From stored values.</summary>
    public static CalendarEntry Restore(Guid id, CalendarEntryKind kind, DateOnly firstDate, DateOnly lastDate, int? startMinute, int? endMinute) =>
        IsConsistent(kind, firstDate, lastDate, startMinute, endMinute)
            ? new CalendarEntry(id, kind, firstDate, lastDate, startMinute, endMinute)
            : throw new InvalidOperationException("The stored exception contradicts itself.");

    private static bool IsConsistent(CalendarEntryKind kind, DateOnly firstDate, DateOnly lastDate, int? startMinute, int? endMinute) =>
        Enum.IsDefined(kind) && firstDate <= lastDate && (HasTimes(kind)
            ? firstDate == lastDate && startMinute is { } start && endMinute is { } end && ScheduleLimits.IsPeriod(start, end)
            : startMinute is null && endMinute is null);
}

/// <summary>A stretch of time. It includes the start and excludes the end.</summary>
public readonly record struct TimeSpanUtc(DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc);

/// <summary>
/// When a Pandit works: the weekly hours, plus special hours, minus everything unavailable. Unavailable time always wins. Reservations are not part of
/// it, and neither is the pause for travel, which only separates two ceremonies. Where the Pandit works and what for belongs to it as well, but says
/// nothing about the time: a PIN code or Pooja can be taken away although a ceremony is confirmed, which then stays as it is.
/// </summary>
public sealed record PanditSchedule(PanditTimeZone TimeZone, int TravelBufferMinutes, WeeklyHours Hours, IReadOnlyList<CalendarEntry> Entries)
{
    /// <summary>What applies until something is entered: no hours at all.</summary>
    public static PanditSchedule Initial { get; } = new(PanditTimeZone.Find(PanditTimeZone.DefaultId), ScheduleLimits.DefaultTravelBufferMinutes, WeeklyHours.None, []);

    public ServiceArea Area { get; init; } = ServiceArea.None;
    public PerformedPoojas Poojas { get; init; } = PerformedPoojas.None;

    public static bool IsTravelBuffer(int minutes) => minutes is >= 0 and <= ScheduleLimits.MaxTravelBufferMinutes && minutes % ScheduleLimits.StepMinutes == 0;

    /// <summary>One exception more. Those that are over do not count towards the limit of its kind.</summary>
    public PanditSchedule With(CalendarEntry entry, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var (limit, named) = entry.Kind switch
        {
            CalendarEntryKind.Unavailable => (ScheduleLimits.MaxUnavailableEntries, "unavailable times"),
            CalendarEntryKind.SpecialHours => (ScheduleLimits.MaxSpecialHoursEntries, "special hours"),
            _ => (ScheduleLimits.MaxWholeDayEntries, "days off and holidays")
        };
        bool Counts(CalendarEntry other) => other.LastDate >= today && (other.Kind == entry.Kind || (!CalendarEntry.HasTimes(entry.Kind) && !CalendarEntry.HasTimes(other.Kind)));
        if (Entries.Count(Counts) >= limit) throw new PanditRuleException(CalendarEntry.TooMany, $"There are {limit} {named} already, which is the limit. Cancel one that is no longer needed, or enter several days as one.");
        return this with { Entries = [.. Entries, entry] };
    }

    /// <summary>The working time that belongs to these days, in order, joined where two parts touch.</summary>
    public IReadOnlyList<TimeSpanUtc> WorkingTimes(DateOnly firstDate, DateOnly lastDate)
    {
        var (open, closed) = (new List<TimeSpanUtc>(), new List<TimeSpanUtc>());
        for (var date = firstDate; date <= lastDate; date = date.AddDays(1))
        {
            foreach (var period in Hours.Periods.Where(period => period.Day == date.DayOfWeek)) Add(open, date, period.StartMinute, period.EndMinute);
            foreach (var entry in Entries.Where(entry => entry.FirstDate <= date && date <= entry.LastDate))
                Add(entry.Kind == CalendarEntryKind.SpecialHours ? open : closed, date, entry.StartMinute ?? 0, entry.EndMinute ?? ScheduleLimits.MinutesPerDay);
        }
        return Without(Join(open), Join(closed));
    }

    /// <summary>Whether the Pandit works during the whole stretch.</summary>
    public bool Covers(TimeSpanUtc time) =>
        // The day before, because its last part can run up to midnight and touch the first one of this day.
        WorkingTimes(TimeZone.DateAt(time.StartsAtUtc).AddDays(-1), TimeZone.DateAt(time.EndsAtUtc).AddDays(1)).Any(part => part.StartsAtUtc <= time.StartsAtUtc && time.EndsAtUtc <= part.EndsAtUtc);

    private void Add(List<TimeSpanUtc> parts, DateOnly date, int startMinute, int endMinute)
    {
        var part = new TimeSpanUtc(TimeZone.BeginOf(date, startMinute), TimeZone.EndOf(date, endMinute));
        // A period that lies completely in a skipped hour does not take place.
        if (part.StartsAtUtc < part.EndsAtUtc) parts.Add(part);
    }

    /// <summary>In order, and joined where two parts touch or overlap.</summary>
    internal static List<TimeSpanUtc> Join(IEnumerable<TimeSpanUtc> parts)
    {
        var joined = new List<TimeSpanUtc>();
        foreach (var part in parts.OrderBy(part => part.StartsAtUtc))
        {
            if (joined.Count > 0 && part.StartsAtUtc <= joined[^1].EndsAtUtc)
                joined[^1] = joined[^1] with { EndsAtUtc = part.EndsAtUtc > joined[^1].EndsAtUtc ? part.EndsAtUtc : joined[^1].EndsAtUtc };
            else joined.Add(part);
        }
        return joined;
    }

    private static List<TimeSpanUtc> Without(List<TimeSpanUtc> open, List<TimeSpanUtc> closed)
    {
        var rest = new List<TimeSpanUtc>();
        foreach (var part in open)
        {
            var start = part.StartsAtUtc;
            foreach (var gap in closed.Where(gap => gap.EndsAtUtc > part.StartsAtUtc && gap.StartsAtUtc < part.EndsAtUtc))
            {
                if (gap.StartsAtUtc > start) rest.Add(new TimeSpanUtc(start, gap.StartsAtUtc));
                if (gap.EndsAtUtc > start) start = gap.EndsAtUtc;
            }
            if (start < part.EndsAtUtc) rest.Add(new TimeSpanUtc(start, part.EndsAtUtc));
        }
        return rest;
    }
}

public enum ScheduleAction
{
    SettingsChanged = 1,
    HoursChanged = 2,
    EntryAdded = 3,
    EntryCancelled = 4,
    ServiceAreaChanged = 5,
    PoojasChanged = 6
}

/// <summary>On whose side somebody changed a schedule. It is decided by the endpoint, not by the roles of the account.</summary>
public enum ScheduleActorKind
{
    /// <summary>An administrator, on behalf of the Pandit.</summary>
    Administrator = 1,
    Pandit = 2
}

/// <summary>Spelled out, so that renaming an enum member can never change what clients receive.</summary>
public static class ScheduleCodes
{
    public static string Of(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "monday",
        DayOfWeek.Tuesday => "tuesday",
        DayOfWeek.Wednesday => "wednesday",
        DayOfWeek.Thursday => "thursday",
        DayOfWeek.Friday => "friday",
        DayOfWeek.Saturday => "saturday",
        DayOfWeek.Sunday => "sunday",
        _ => throw Unknown(nameof(day), day)
    };

    public static string Of(CalendarEntryKind kind) => kind switch
    {
        CalendarEntryKind.DayOff => "day_off",
        CalendarEntryKind.Holiday => "holiday",
        CalendarEntryKind.Unavailable => "unavailable",
        CalendarEntryKind.SpecialHours => "special_hours",
        _ => throw Unknown(nameof(kind), kind)
    };

    public static string Of(ScheduleAction action) => action switch
    {
        ScheduleAction.SettingsChanged => "settings_changed",
        ScheduleAction.HoursChanged => "hours_changed",
        ScheduleAction.EntryAdded => "entry_added",
        ScheduleAction.EntryCancelled => "entry_cancelled",
        ScheduleAction.ServiceAreaChanged => "service_area_changed",
        ScheduleAction.PoojasChanged => "poojas_changed",
        _ => throw Unknown(nameof(action), action)
    };

    public static string Of(ScheduleActorKind kind) => kind switch
    {
        ScheduleActorKind.Administrator => "administrator",
        ScheduleActorKind.Pandit => "pandit",
        _ => throw Unknown(nameof(kind), kind)
    };

    /// <summary><c>09:00</c>; the end of a day is <c>24:00</c>.</summary>
    public static string Time(int minute) => string.Create(CultureInfo.InvariantCulture, $"{minute / 60:00}:{minute % 60:00}");

    /// <summary>Null unless it is exactly two digits, a colon and two digits, up to 24:00.</summary>
    public static int? FindMinute(string? time)
    {
        if (time is not { Length: 5 } || time[2] != ':' || !char.IsAsciiDigit(time[0]) || !char.IsAsciiDigit(time[1]) || !char.IsAsciiDigit(time[3]) || !char.IsAsciiDigit(time[4])) return null;
        var (hour, minute) = ((time[0] - '0') * 10 + (time[1] - '0'), (time[3] - '0') * 10 + (time[4] - '0'));
        return minute < 60 && hour * 60 + minute <= ScheduleLimits.MinutesPerDay ? hour * 60 + minute : null;
    }

    public static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static ArgumentOutOfRangeException Unknown(string name, Enum value) => new(name, value, "Unknown value.");
}
