namespace Dharma.Restaurant.Domain;

/// <summary>
/// Whether an outlet is open by its weekly hours and closures, and when that changes next. Only for display: whether it takes an order is decided by
/// <see cref="OrderAcceptance"/>, which also looks at the pause, the licence and the services.
/// </summary>
public static class OutletSchedule
{
    /// <summary>False without hours.</summary>
    public static bool IsOpenAt(OutletOperatingState state, DateTimeOffset instant)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Hours is { } hours && hours.IsOpenAt(instant) && !state.Closures.Any(closure => closure.Covers(instant));
    }

    /// <summary>
    /// The first moment after <paramref name="instant"/> at which <see cref="IsOpenAt"/> has the other value. Null if there is none, for an outlet without
    /// hours or one that never closes.
    /// </summary>
    public static DateTimeOffset? NextChangeAfter(OutletOperatingState state, DateTimeOffset instant)
    {
        var isOpen = IsOpenAt(state, instant);
        if (state.Hours is not { Periods.Count: > 0 }) return null;
        // It can change only where a closure or a weekly period begins or ends. After a long closure the week after its end counts.
        DateTimeOffset[] closures = [.. state.Closures.SelectMany(closure => new[] { closure.FromUtc, closure.UntilUtc }).Where(moment => moment > instant)];
        return closures.Prepend(instant).SelectMany(from => WeekAround(state, from)).Concat(closures).Where(moment => moment > instant).Order()
            .Where(moment => IsOpenAt(state, moment) != isOpen).Select(moment => (DateTimeOffset?)moment).FirstOrDefault();
    }

    /// <summary>From the day before, whose last period may run past midnight, to the same weekday a week later.</summary>
    private static IEnumerable<DateTimeOffset> WeekAround(OutletOperatingState state, DateTimeOffset instant)
    {
        var today = state.TimeZone.DateAt(instant);
        for (var offset = -1; offset <= 7; offset++)
        {
            var date = today.AddDays(offset);
            foreach (var period in state.Hours!.Periods.Where(period => period.Day == date.DayOfWeek))
            {
                foreach (var opening in state.TimeZone.InstantsOf(date, period.OpensAt)) yield return opening;
                foreach (var closing in state.TimeZone.InstantsOf(period.EndsNextDay ? date.AddDays(1) : date, period.ClosesAt)) yield return closing;
            }
        }
    }
}
