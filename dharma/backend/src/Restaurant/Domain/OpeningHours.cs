namespace Dharma.Restaurant.Domain;

/// <summary>
/// A weekly opening period in the outlet's local time. It includes <see cref="OpensAt"/> and excludes <see cref="ClosesAt"/>. If it closes at or
/// before the time it opens, it ends on the next day: 18:00–02:00 runs past midnight, 09:00–00:00 ends at midnight, 00:00–00:00 is the whole day.
/// </summary>
public readonly record struct OpeningPeriod
{
    public OpeningPeriod(DayOfWeek day, TimeOnly opensAt, TimeOnly closesAt)
    {
        if (!Enum.IsDefined(day)) throw new ArgumentOutOfRangeException(nameof(day), day, "Unknown day of the week.");
        // Equal times would be read as 24 hours. That is meant only for a whole calendar day; anywhere else it is most likely a typing error.
        if (opensAt == closesAt && opensAt != TimeOnly.MinValue)
            throw new FoodRuleException(OpeningHours.InvalidPeriod, "An opening period needs different opening and closing times. Use 00:00 to 00:00 for a whole day.");
        Day = day;
        OpensAt = opensAt;
        ClosesAt = closesAt;
    }

    /// <summary>The day on which it opens.</summary>
    public DayOfWeek Day { get; }
    public TimeOnly OpensAt { get; }
    public TimeOnly ClosesAt { get; }

    public bool EndsNextDay => ClosesAt <= OpensAt;
}

/// <summary>A one-time closure, for example a holiday. Includes <see cref="FromUtc"/> and excludes <see cref="UntilUtc"/>.</summary>
public readonly record struct TemporaryClosure
{
    public TemporaryClosure(DateTimeOffset from, DateTimeOffset until)
    {
        if (until <= from) throw new FoodRuleException(OpeningHours.InvalidClosure, "A closure must end after it starts.");
        FromUtc = from.ToUniversalTime();
        UntilUtc = until.ToUniversalTime();
    }

    public DateTimeOffset FromUtc { get; }
    public DateTimeOffset UntilUtc { get; }

    public bool Covers(DateTimeOffset instant) => instant >= FromUtc && instant < UntilUtc;
}

/// <summary>
/// The time zone of an outlet. Its clock and calendar decide about opening hours and licences; the time zone of the server plays no part.
/// </summary>
public sealed class OutletTimeZone
{
    public const string Unknown = "time_zone_unknown";

    private readonly TimeZoneInfo zone;

    private OutletTimeZone(string id, TimeZoneInfo zone)
    {
        Id = id;
        this.zone = zone;
    }

    /// <summary>The IANA name, for example <c>Asia/Kolkata</c>.</summary>
    public string Id { get; }

    /// <param name="id">An IANA name. Windows names are refused, so that stored values mean the same on every server.</param>
    public static OutletTimeZone Find(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) && zone.HasIanaId) return new OutletTimeZone(id, zone);
        throw new FoodRuleException(Unknown, "The time zone is unknown. Use an IANA name such as Asia/Kolkata.");
    }

    public DateTimeOffset LocalTimeAt(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, zone);

    /// <summary>The date on a calendar where the outlet is.</summary>
    public DateOnly DateAt(DateTimeOffset instant) => DateOnly.FromDateTime(LocalTimeAt(instant).DateTime);

    /// <summary>
    /// When the clock there shows this time. An hour that occurs twice gives two instants. A time that is skipped when clocks change gives the moment
    /// of the change, because from then on the clock shows a later time.
    /// </summary>
    public IEnumerable<DateTimeOffset> InstantsOf(DateOnly date, TimeOnly time)
    {
        var local = date.ToDateTime(time);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        return zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Select(offset => new DateTimeOffset(local, offset))
            : [new DateTimeOffset(local, zone.GetUtcOffset(local))];
    }
}

/// <summary>
/// The weekly opening hours of an outlet in its own time zone. The time zone of the server plays no part.
/// <para>
/// An instant is converted to the outlet's local time and compared with the clock there. When clocks change, the outlet therefore opens and closes
/// at the times written on its door: a period containing the change is an hour shorter or longer, and an hour that occurs twice counts both times.
/// </para>
/// </summary>
public sealed class OpeningHours
{
    public const string InvalidPeriod = "opening_period_invalid";
    public const string OverlappingPeriods = "opening_periods_overlap";
    public const string InvalidClosure = "closure_invalid";
    public const string UnknownTimeZone = OutletTimeZone.Unknown;

    private const long TicksPerWeek = 7 * TimeSpan.TicksPerDay;

    private readonly OutletTimeZone timeZone;
    private readonly (long Start, long End)[] intervals;

    private OpeningHours(OutletTimeZone timeZone, OpeningPeriod[] periods, (long Start, long End)[] intervals)
    {
        this.timeZone = timeZone;
        Periods = Array.AsReadOnly(periods);
        this.intervals = intervals;
    }

    /// <summary>The IANA name, for example <c>Asia/Kolkata</c>.</summary>
    public string TimeZoneId => timeZone.Id;

    /// <summary>From Sunday 00:00 on. Empty if no hours were entered; the outlet is then never open.</summary>
    public IReadOnlyList<OpeningPeriod> Periods { get; }

    /// <summary>Periods may touch, but not overlap, not even across midnight or from Saturday to Sunday.</summary>
    /// <param name="timeZoneId">An IANA name. Windows names are refused, so that stored values mean the same on every server.</param>
    /// <param name="periods">In any order.</param>
    public static OpeningHours Create(string timeZoneId, IEnumerable<OpeningPeriod> periods)
    {
        ArgumentNullException.ThrowIfNull(periods);
        var zone = OutletTimeZone.Find(timeZoneId);
        var ordered = periods.OrderBy(period => period.Day).ThenBy(period => period.OpensAt).ToArray();
        var intervals = ordered.Select(IntervalOf).ToArray();
        for (var index = 1; index < intervals.Length; index++)
            if (intervals[index].Start < intervals[index - 1].End) throw Overlap(ordered[index - 1], ordered[index]);
        // The last period may run into the first day of the week. With a single period this compares it with itself and never overlaps.
        if (intervals.Length > 0 && intervals[^1].End - TicksPerWeek > intervals[0].Start) throw Overlap(ordered[^1], ordered[0]);
        return new OpeningHours(zone, ordered, intervals);
    }

    /// <summary>Whether the weekly hours include the instant. Closures are not part of the weekly hours.</summary>
    public bool IsOpenAt(DateTimeOffset instant)
    {
        var local = timeZone.LocalTimeAt(instant);
        var moment = (int)local.DayOfWeek * TimeSpan.TicksPerDay + local.TimeOfDay.Ticks;
        return Array.Exists(intervals, interval => Contains(interval, moment) || Contains(interval, moment + TicksPerWeek));
    }

    private static bool Contains((long Start, long End) interval, long moment) => moment >= interval.Start && moment < interval.End;

    /// <summary>In ticks since Sunday 00:00. The end may lie in the following week.</summary>
    private static (long Start, long End) IntervalOf(OpeningPeriod period)
    {
        var day = (int)period.Day * TimeSpan.TicksPerDay;
        return (day + period.OpensAt.Ticks, day + period.ClosesAt.Ticks + (period.EndsNextDay ? TimeSpan.TicksPerDay : 0));
    }

    private static FoodRuleException Overlap(OpeningPeriod first, OpeningPeriod second) =>
        new(OverlappingPeriods, $"The opening periods {Describe(first)} and {Describe(second)} overlap.");

    private static string Describe(OpeningPeriod period) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{period.Day} {period.OpensAt:HH\\:mm}-{period.ClosesAt:HH\\:mm}");
}
