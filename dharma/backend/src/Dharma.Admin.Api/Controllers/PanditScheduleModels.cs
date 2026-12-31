using System.Globalization;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;

namespace Dharma.Admin.Api.Controllers;

// Requests and answers about schedules. Times are clock times in the time zone of the schedule, "09:00"; the end of a day is "24:00". A Pandit gets an
// answer of its own, without the ids of administrators. There is no field for the reason of an absence.

// ---- requests: every field is optional here, so that a missing one is answered with its name ----

/// <param name="Day"><c>monday</c> to <c>sunday</c>.</param>
/// <param name="From">In steps of 15 minutes.</param>
/// <param name="Until">On the same day. Work past midnight is a second period on the next day, from <c>00:00</c>.</param>
public sealed record WorkingPeriodRequest(string? Day, string? From, string? Until);

/// <param name="Periods">The whole week. Empty for no working time.</param>
public sealed record WeeklyHoursRequest(IReadOnlyList<WorkingPeriodRequest?>? Periods)
{
    internal IReadOnlyCollection<WorkingPeriod> ToInput()
    {
        // More than this cannot be a week, and nobody has to read it.
        if (Periods is not { Count: <= 7 * ScheduleLimits.MaxPeriodsPerDay }) throw PanditException.InvalidField("periods");
        return [.. Periods.Select((period, index) =>
        {
            var field = string.Create(CultureInfo.InvariantCulture, $"periods[{index}]");
            if (period is null) throw PanditException.InvalidField(field);
            return new WorkingPeriod(PanditEndpoint.Require<DayOfWeek>(period.Day, ScheduleCodes.Of, field + ".day"), ScheduleRequest.Minute(period.From, field + ".from"), ScheduleRequest.Minute(period.Until, field + ".until"));
        })];
    }
}

/// <param name="Kind"><c>day_off</c> or <c>holiday</c> for whole days; <c>unavailable</c> or <c>special_hours</c> for a part of one day.</param>
/// <param name="FirstDate"><c>yyyy-MM-dd</c>, from today up to 400 days ahead.</param>
/// <param name="LastDate">Included. May be left out for one day.</param>
/// <param name="From">Only for a part of a day.</param>
/// <param name="Until">Likewise.</param>
public sealed record CalendarEntryRequest(string? Kind, string? FirstDate, string? LastDate, string? From, string? Until)
{
    internal CalendarEntryInput ToInput()
    {
        var (kind, first) = (PanditEndpoint.Require<CalendarEntryKind>(Kind, ScheduleCodes.Of, "kind"), ScheduleRequest.Date(FirstDate, "firstDate"));
        return new CalendarEntryInput(kind, first, LastDate is null ? first : ScheduleRequest.Date(LastDate, "lastDate"), From is null ? null : ScheduleRequest.Minute(From, "from"), Until is null ? null : ScheduleRequest.Minute(Until, "until"));
    }
}

/// <param name="TimeZone">An IANA name.</param>
/// <param name="TravelBufferMinutes">The smallest gap between two ceremonies: 0 to 240 in steps of 15.</param>
public sealed record ScheduleSettingsRequest(string? TimeZone, int? TravelBufferMinutes);

internal static class ScheduleRequest
{
    public static int Minute(string? time, string field) => ScheduleCodes.FindMinute(time) ?? throw PanditException.InvalidField(field);

    public static DateOnly Date(string? date, string field) =>
        DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : throw PanditException.InvalidField(field);
}

// ---- answers ----

public sealed record WorkingPeriodDto(string Day, string From, string Until);

public sealed record CalendarEntryDto(Guid Id, string Kind, string FirstDate, string LastDate, string? From, string? Until);

/// <param name="By"><c>administrator</c> or <c>pandit</c>.</param>
/// <param name="AtUtc">When.</param>
public sealed record LastScheduleChangeDto(string By, DateTimeOffset AtUtc);

/// <summary>The same for administrators and for the Pandit: nothing in it is internal.</summary>
/// <param name="PanditId">The Pandit.</param>
/// <param name="TimeZone">In which all times are meant.</param>
/// <param name="TravelBufferMinutes">Set by Dharma.</param>
/// <param name="Periods">The normal week, from Monday on.</param>
/// <param name="Entries">Exceptions that end today or later.</param>
/// <param name="LastChange">Null until something is entered.</param>
/// <param name="Version">For <c>If-Match</c>.</param>
public sealed record PanditScheduleDto(Guid PanditId, string TimeZone, int TravelBufferMinutes, IReadOnlyList<WorkingPeriodDto> Periods, IReadOnlyList<CalendarEntryDto> Entries, LastScheduleChangeDto? LastChange, string Version)
{
    internal static PanditScheduleDto Of(PanditScheduleDetails details) => new(details.PanditId, details.Schedule.TimeZone.Id, details.Schedule.TravelBufferMinutes,
        [.. details.Schedule.Hours.Periods.Select(period => new WorkingPeriodDto(ScheduleCodes.Of(period.Day), ScheduleCodes.Time(period.StartMinute), ScheduleCodes.Time(period.EndMinute)))],
        [.. details.Schedule.Entries.Select(entry => new CalendarEntryDto(entry.Id, ScheduleCodes.Of(entry.Kind), ScheduleCodes.Date(entry.FirstDate), ScheduleCodes.Date(entry.LastDate), TimeOrNull(entry.StartMinute), TimeOrNull(entry.EndMinute)))],
        details.LastChange is { } change ? new LastScheduleChangeDto(ScheduleCodes.Of(change.ActorKind), change.AtUtc) : null, details.ETag);

    private static string? TimeOrNull(int? minute) => minute is { } value ? ScheduleCodes.Time(value) : null;
}

/// <summary>For administrators only.</summary>
/// <param name="ScheduleVersion">The number of the version that it led to.</param>
/// <param name="Action"><c>settings_changed</c>, <c>hours_changed</c>, <c>entry_added</c> or <c>entry_cancelled</c>.</param>
/// <param name="By"><c>administrator</c> or <c>pandit</c>.</param>
/// <param name="ByUserId">The account.</param>
/// <param name="Summary">What was entered or cancelled, in a short form.</param>
/// <param name="AtUtc">When.</param>
public sealed record ScheduleChangeDto(long ScheduleVersion, string Action, string By, Guid ByUserId, string Summary, DateTimeOffset AtUtc)
{
    internal static ScheduleChangeDto Of(ScheduleChange change) => new(change.Version, ScheduleCodes.Of(change.Action), ScheduleCodes.Of(change.ActorKind), change.ActorUserId, change.Summary, change.AtUtc);
}
