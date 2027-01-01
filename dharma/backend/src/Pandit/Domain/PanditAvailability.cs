namespace Dharma.Pandit.Domain;

/// <summary>What a possible start is for one Pandit.</summary>
public enum StartState
{
    Free = 1,
    /// <summary>No working time during the whole ceremony.</summary>
    NotWorking = 2,
    /// <summary>Working time for a part of the ceremony only.</summary>
    TooShort = 3,
    /// <summary>Another ceremony, or the pause before or after it.</summary>
    Reserved = 4
}

/// <summary>
/// Which times are free. Everything is worked out when somebody asks, and nothing is stored: the answer is a statement about this moment and no
/// promise. Whoever reserves a time has to check it again.
/// </summary>
public static class PanditAvailability
{
    /// <summary>Hours are entered in quarters of an hour, but a ceremony begins on the hour or half past.</summary>
    public const int StartStepMinutes = 30;
    public const int MinNoticeHours = 24;
    public const int MaxDaysAhead = 90;
    public const int MaxDaysPerRequest = 31;

    /// <summary>A date that somebody asks for is a date at the place of the ceremony, and all PIN codes are Indian. The time zone of a Pandit only gives the own hours their meaning.</summary>
    public static PanditTimeZone Place { get; } = PanditTimeZone.Find(PanditTimeZone.DefaultId);

    /// <summary>The possible starts on these days, in order: every half hour of real time from midnight on, from 24 hours to 90 days ahead, both included.</summary>
    public static IReadOnlyList<DateTimeOffset> Starts(PanditTimeZone place, DateOnly firstDate, DateOnly lastDate, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(place);
        var (earliest, latest) = (now.AddHours(MinNoticeHours), now.AddDays(MaxDaysAhead));
        // Any date can be asked for, also the last one of the calendar.
        var (first, last) = (Max(firstDate, place.DateAt(earliest)), Min(lastDate, place.DateAt(latest)));
        var starts = new List<DateTimeOffset>();
        for (var date = first; date <= last; date = date.AddDays(1))
            for (var (start, end) = (place.StartOf(date), place.StartOf(date.AddDays(1))); start < end; start = start.AddMinutes(StartStepMinutes))
                if (start >= earliest && start <= latest) starts.Add(start);
        return starts;
    }

    /// <summary>
    /// A start is free if the Pandit works from the beginning to the end of the ceremony, and if at least the pause for travel lies between it and
    /// every other ceremony, before and after. The way there and back may lie outside the working time.
    /// </summary>
    /// <param name="schedule">Hours, exceptions and pause of the Pandit, with all exceptions of these days and of the days around them.</param>
    /// <param name="reserved">Ceremonies of the Pandit, without the pause.</param>
    /// <param name="starts">In ascending order.</param>
    /// <param name="durationMinutes">In real time, also when the clocks change.</param>
    public static IReadOnlyList<StartState> StatesOf(PanditSchedule schedule, IEnumerable<TimeSpanUtc> reserved, IReadOnlyList<DateTimeOffset> starts, int durationMinutes)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(reserved);
        ArgumentNullException.ThrowIfNull(starts);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(durationMinutes);
        if (starts.Count == 0) return [];
        var (duration, pause) = (TimeSpan.FromMinutes(durationMinutes), TimeSpan.FromMinutes(schedule.TravelBufferMinutes));
        // One day more on both sides, because work can run over midnight.
        var working = schedule.WorkingTimes(schedule.TimeZone.DateAt(starts[0]).AddDays(-1), schedule.TimeZone.DateAt(starts[^1] + duration).AddDays(1));
        var occupied = PanditSchedule.Join(reserved);
        var states = new StartState[starts.Count];
        var (part, ceremony) = (0, 0);
        for (var index = 0; index < starts.Count; index++)
        {
            var (start, end) = (starts[index], starts[index] + duration);
            while (part < working.Count && working[part].EndsAtUtc <= start) part++;
            while (ceremony < occupied.Count && occupied[ceremony].EndsAtUtc + pause <= start) ceremony++;
            states[index] = part == working.Count || working[part].StartsAtUtc >= end ? StartState.NotWorking
                : working[part].StartsAtUtc > start || working[part].EndsAtUtc < end ? StartState.TooShort
                : ceremony < occupied.Count && occupied[ceremony].StartsAtUtc < end + pause ? StartState.Reserved
                : StartState.Free;
        }
        return states;
    }

    /// <summary>The starts for which enough Pandits are free. Who they are does not leave this method.</summary>
    /// <param name="pandits">The states of each Pandit, for the same starts.</param>
    /// <param name="starts">The starts.</param>
    /// <param name="requiredPandits">As the released revision of the Pooja says.</param>
    public static IReadOnlyList<DateTimeOffset> Offered(IReadOnlyCollection<IReadOnlyList<StartState>> pandits, IReadOnlyList<DateTimeOffset> starts, int requiredPandits)
    {
        ArgumentNullException.ThrowIfNull(pandits);
        ArgumentNullException.ThrowIfNull(starts);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requiredPandits);
        return [.. starts.Where((_, index) => pandits.Count(states => states[index] == StartState.Free) >= requiredPandits)];
    }

    private static DateOnly Max(DateOnly one, DateOnly other) => one > other ? one : other;
    private static DateOnly Min(DateOnly one, DateOnly other) => one < other ? one : other;
}
