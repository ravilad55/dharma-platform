using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;

namespace Dharma.Unit.Tests;

/// <summary>The rules of a schedule: periods, exceptions, midnight and changes of the clocks. No database and no API.</summary>
public sealed class PanditScheduleTests
{
    // A Friday.
    private static readonly DateOnly Today = new(2027, 1, 1);
    private static readonly PanditTimeZone India = PanditTimeZone.Find("Asia/Kolkata");
    private static readonly PanditTimeZone Berlin = PanditTimeZone.Find("Europe/Berlin");

    private static WorkingPeriod Period(DayOfWeek day, string from, string until) => new(day, ScheduleCodes.FindMinute(from)!.Value, ScheduleCodes.FindMinute(until)!.Value);
    private static PanditSchedule Schedule(PanditTimeZone zone, WorkingPeriod[] periods, params CalendarEntry[] entries) => new(zone, 60, WeeklyHours.Create(periods), entries);
    private static CalendarEntry Entry(CalendarEntryKind kind, DateOnly first, DateOnly? last = null, string? from = null, string? until = null, DateOnly? today = null) =>
        CalendarEntry.Create(Guid.NewGuid(), kind, first, last ?? first, ScheduleCodes.FindMinute(from), ScheduleCodes.FindMinute(until), today ?? Today);
    private static string[] Times(PanditSchedule schedule, DateOnly first, DateOnly? last = null) =>
        [.. schedule.WorkingTimes(first, last ?? first).Select(part => $"{part.StartsAtUtc:MM-dd HH:mm}/{part.EndsAtUtc:MM-dd HH:mm}")];
    private static TimeSpanUtc Utc(string from, string until) => new(DateTimeOffset.Parse(from + "Z", System.Globalization.CultureInfo.InvariantCulture), DateTimeOffset.Parse(until + "Z", System.Globalization.CultureInfo.InvariantCulture));
    private static string CodeOf(Action action) => Assert.Throws<PanditRuleException>(action).Code;

    [Fact]
    public void Initially_ThereAreNoHours_SixtyMinutesPause_AndIndianTime() =>
        Assert.Equal(("Asia/Kolkata", 60, 0, 0), (PanditSchedule.Initial.TimeZone.Id, PanditSchedule.Initial.TravelBufferMinutes, PanditSchedule.Initial.Hours.Periods.Count, PanditSchedule.Initial.Entries.Count));

    [Theory]
    [InlineData(null), InlineData(""), InlineData(" "), InlineData("India Standard Time"), InlineData("Mars/Base"), InlineData("asia/kolkata"), InlineData("ASIA/KOLKATA"), InlineData(" Asia/Kolkata"), InlineData("../etc/passwd")]
    public void ATimeZone_MustBeAnIanaName(string? id) => Assert.Equal("time_zone_unknown", CodeOf(() => PanditTimeZone.Find(id)));

    [Theory]
    [InlineData("Asia/Kolkata"), InlineData("Asia/Kathmandu"), InlineData("Europe/London"), InlineData("America/New_York"), InlineData("UTC")]
    public void KnownTimeZones_KeepTheirName(string id) => Assert.Equal(id, PanditTimeZone.Find(id).Id);

    [Theory]
    [InlineData("09:00", 540), InlineData("00:00", 0), InlineData("24:00", 1440), InlineData("23:59", 1439)]
    [InlineData("24:15", null), InlineData("9:00", null), InlineData("09:60", null), InlineData("09.00", null), InlineData("09:00 ", null), InlineData("٠٩:٠٠", null), InlineData("-1:00", null), InlineData("", null), InlineData(null, null)]
    public void AClockTime_HasExactlyOneForm(string? time, int? minute)
    {
        Assert.Equal(minute, ScheduleCodes.FindMinute(time));
        if (minute is { } value) Assert.Equal(time, ScheduleCodes.Time(value));
    }

    [Theory]
    [InlineData(540, 540), InlineData(600, 540), InlineData(-15, 60), InlineData(0, 1455), InlineData(541, 600), InlineData(540, 599)]
    public void APeriod_EndsAfterItsStart_OnTheSameDay_InQuarters(int start, int end) => Assert.Equal("schedule_hours_invalid", CodeOf(() => WeeklyHours.Create([new(DayOfWeek.Monday, start, end)])));

    [Fact]
    public void ADay_HasAtMostSixPeriods_WhichMayTouchButNotOverlap()
    {
        WorkingPeriod[] six = [.. Enumerable.Range(0, 6).Select(index => new WorkingPeriod(DayOfWeek.Monday, index * 60, index * 60 + 60))];
        Assert.Equal(6, WeeklyHours.Create(six).Periods.Count);
        Assert.Equal("schedule_hours_invalid", CodeOf(() => WeeklyHours.Create([.. six, new(DayOfWeek.Monday, 600, 660)])));
        Assert.Equal("schedule_hours_overlap", CodeOf(() => WeeklyHours.Create([Period(DayOfWeek.Monday, "14:45", "18:00"), Period(DayOfWeek.Monday, "09:00", "15:00")])));
        Assert.Equal("schedule_hours_overlap", CodeOf(() => WeeklyHours.Create([six[0], six[0]])));
        Assert.Equal("schedule_hours_invalid", CodeOf(() => WeeklyHours.Create([new((DayOfWeek)7, 0, 60)])));
        // The same times on another day are no overlap, and the order does not matter.
        var week = WeeklyHours.Create([Period(DayOfWeek.Sunday, "09:00", "12:00"), Period(DayOfWeek.Monday, "15:00", "18:00"), Period(DayOfWeek.Monday, "09:00", "12:00")]);
        Assert.Equal([(DayOfWeek.Monday, 540), (DayOfWeek.Monday, 900), (DayOfWeek.Sunday, 540)], week.Periods.Select(period => (period.Day, period.StartMinute)));
        Assert.True(week.SameAs(WeeklyHours.Create(week.Periods.Reverse())));
        Assert.False(week.SameAs(WeeklyHours.None));
    }

    [Fact]
    public void AnException_IsForWholeDaysOrForAPartOfOneDay_AndNotInThePast()
    {
        foreach (var kind in new[] { CalendarEntryKind.DayOff, CalendarEntryKind.Holiday })
        {
            Assert.Equal(Today.AddDays(400), Entry(kind, Today, Today.AddDays(400)).LastDate);
            Assert.Equal("schedule_entry_invalid", CodeOf(() => Entry(kind, Today, Today.AddDays(401))));
            Assert.Equal("schedule_entry_invalid", CodeOf(() => Entry(kind, Today.AddDays(-1), Today.AddDays(1))));
            Assert.Equal("schedule_entry_invalid", CodeOf(() => Entry(kind, Today.AddDays(1), Today)));
            Assert.Equal("schedule_entry_invalid", CodeOf(() => Entry(kind, Today, null, "09:00", "10:00")));
        }
        foreach (var kind in new[] { CalendarEntryKind.Unavailable, CalendarEntryKind.SpecialHours })
        {
            Assert.Equal((540, 1440), (Entry(kind, Today, null, "09:00", "24:00").StartMinute, Entry(kind, Today, null, "09:00", "24:00").EndMinute));
            Assert.Equal("schedule_entry_invalid", CodeOf(() => Entry(kind, Today)));
            Assert.Equal("schedule_entry_invalid", CodeOf(() => Entry(kind, Today, null, "09:00")));
            Assert.Equal("schedule_entry_invalid", CodeOf(() => Entry(kind, Today, null, "10:00", "09:00")));
            Assert.Equal("schedule_entry_invalid", CodeOf(() => Entry(kind, Today, null, "09:10", "10:00")));
            Assert.Equal("schedule_entry_invalid", CodeOf(() => Entry(kind, Today, Today.AddDays(1), "09:00", "10:00")));
        }
        Assert.Equal("schedule_entry_invalid", CodeOf(() => Entry((CalendarEntryKind)9, Today)));
        Assert.Throws<InvalidOperationException>(() => CalendarEntry.Restore(Guid.NewGuid(), CalendarEntryKind.DayOff, Today, Today, 0, 60));
    }

    [Fact]
    public void SpecialHoursAreAdded_AndUnavailableTimeAlwaysWins()
    {
        WorkingPeriod[] friday = [Period(DayOfWeek.Friday, "09:00", "12:00"), Period(DayOfWeek.Friday, "15:00", "18:00")];
        // 09:00 in India is 03:30 UTC.
        Assert.Equal(["01-01 03:30/01-01 06:30", "01-01 09:30/01-01 12:30"], Times(Schedule(India, friday), Today));
        var special = Entry(CalendarEntryKind.SpecialHours, Today, null, "12:00", "13:00");
        Assert.Equal(["01-01 03:30/01-01 07:30", "01-01 09:30/01-01 12:30"], Times(Schedule(India, friday, special), Today));
        Assert.Equal(["01-01 03:30/01-01 04:30", "01-01 05:30/01-01 06:30", "01-01 09:30/01-01 12:30"], Times(Schedule(India, friday, Entry(CalendarEntryKind.Unavailable, Today, null, "10:00", "11:00")), Today));
        foreach (var kind in new[] { CalendarEntryKind.DayOff, CalendarEntryKind.Holiday }) Assert.Empty(Times(Schedule(India, friday, special, Entry(kind, Today)), Today));
        // Saturday has no hours, except the special ones.
        Assert.Equal(["01-02 03:30/01-02 04:30"], Times(Schedule(India, friday, Entry(CalendarEntryKind.SpecialHours, Today.AddDays(1), null, "09:00", "10:00")), Today.AddDays(1)));
        // The last day of an absence is included, the day after is not.
        var away = Schedule(India, [.. Enum.GetValues<DayOfWeek>().Select(day => Period(day, "09:00", "10:00"))], Entry(CalendarEntryKind.DayOff, Today, Today.AddDays(2)));
        Assert.Equal(["01-04 03:30/01-04 04:30"], Times(away, Today, Today.AddDays(3)));
    }

    [Fact]
    public void WorkPastMidnight_IsOneStretch_AndEveryPartOfACeremonyMustLieInIt()
    {
        var night = Schedule(India, [Period(DayOfWeek.Friday, "20:00", "24:00"), Period(DayOfWeek.Saturday, "00:00", "02:00")]);
        Assert.Equal(["01-01 14:30/01-01 20:30"], Times(night, Today, Today.AddDays(1)));
        Assert.True(night.Covers(Utc("2027-01-01 14:30", "2027-01-01 20:30")));
        Assert.True(night.Covers(Utc("2027-01-01 18:00", "2027-01-01 19:00")));
        Assert.False(night.Covers(Utc("2027-01-01 14:15", "2027-01-01 20:30")));
        Assert.False(night.Covers(Utc("2027-01-01 14:30", "2027-01-01 20:45")));
        // A break in the middle counts, however short.
        Assert.False((night with { Entries = [Entry(CalendarEntryKind.Unavailable, Today.AddDays(1), null, "00:00", "00:15")] }).Covers(Utc("2027-01-01 18:00", "2027-01-01 19:00")));
        // A day off ends at midnight, not at the end of the work.
        Assert.Equal(["01-01 18:30/01-01 20:30"], Times(night with { Entries = [Entry(CalendarEntryKind.DayOff, Today)] }, Today, Today.AddDays(1)));
    }

    /// <summary>On 28 March 2027 the clocks in Berlin go from 02:00 to 03:00, and on 31 October from 03:00 back to 02:00.</summary>
    [Fact]
    public void WhenTheClocksChange_SkippedTimeDoesNotExist_AndRepeatedTimeCountsTwice()
    {
        var (spring, autumn) = (new DateOnly(2027, 3, 28), new DateOnly(2027, 10, 31));
        string[] On(DateOnly date, string from, string until) => Times(Schedule(Berlin, [Period(DayOfWeek.Sunday, from, until)]), date);
        Assert.Equal(["03-28 00:00/03-28 01:00"], On(spring, "01:00", "02:30"));
        Assert.Equal(["03-28 01:00/03-28 02:00"], On(spring, "02:30", "04:00"));
        Assert.Empty(On(spring, "02:00", "03:00"));
        Assert.Equal(["03-27 23:00/03-28 22:00"], On(spring, "00:00", "24:00"));
        Assert.Equal(["10-31 00:00/10-31 02:00"], On(autumn, "02:00", "03:00"));
        Assert.Equal(["10-31 00:30/10-31 03:00"], On(autumn, "02:30", "04:00"));
        Assert.Equal(["10-30 23:00/10-31 01:30"], On(autumn, "01:00", "02:30"));
        Assert.Equal(["10-30 22:00/10-31 23:00"], On(autumn, "00:00", "24:00"));
        // A normal day in winter and in summer.
        Assert.Equal(["03-21 08:00/03-21 09:00"], On(new DateOnly(2027, 3, 21), "09:00", "10:00"));
        Assert.Equal(["04-04 07:00/04-04 08:00"], On(new DateOnly(2027, 4, 4), "09:00", "10:00"));
        // The repeated hour is unavailable both times.
        Assert.Equal(["10-30 23:00/10-31 00:00", "10-31 02:00/10-31 03:00"], Times(Schedule(Berlin, [Period(DayOfWeek.Sunday, "01:00", "04:00")], Entry(CalendarEntryKind.Unavailable, autumn, null, "02:00", "03:00", autumn)), autumn));
    }

    /// <summary>Random schedules, compared quarter by quarter with a calculation that only looks at the clock on the wall.</summary>
    [Fact]
    public void WorkingTimes_AgreeWithASlowCalculation()
    {
        var random = new Random(20261231);
        for (var round = 0; round < 300; round++)
        {
            var zone = round % 2 == 0 ? India : Berlin;
            // Every other round lies around a change of the clocks.
            var first = zone == India ? Today.AddDays(random.Next(300)) : new DateOnly(2027, round % 4 == 1 ? 3 : 10, 26);
            var info = TimeZoneInfo.FindSystemTimeZoneById(zone.Id);
            (int Start, int End) Some()
            {
                var start = random.Next(95);
                return (start * 15, random.Next(start + 1, 97) * 15);
            }
            var periods = new List<WorkingPeriod>();
            foreach (var day in Enum.GetValues<DayOfWeek>())
                for (var (index, minute) = (0, 0); index < 3 && minute < 1300; index++)
                {
                    var start = minute + random.Next(20) * 15;
                    var end = start + random.Next(1, 30) * 15;
                    if (end > 1440) break;
                    periods.Add(new WorkingPeriod(day, start, end));
                    minute = end;
                }
            var entries = new List<CalendarEntry>();
            for (var index = random.Next(6); index > 0; index--)
            {
                var (kind, date, (start, end)) = ((CalendarEntryKind)random.Next(1, 5), first.AddDays(random.Next(7)), Some());
                entries.Add(CalendarEntry.HasTimes(kind) ? CalendarEntry.Create(Guid.NewGuid(), kind, date, date, start, end, first) : CalendarEntry.Create(Guid.NewGuid(), kind, date, date.AddDays(random.Next(2)), null, null, first));
            }
            var schedule = Schedule(zone, [.. periods], [.. entries]);
            var actual = schedule.WorkingTimes(first, first.AddDays(6));
            for (var index = 1; index < actual.Count; index++) Assert.True(actual[index - 1].EndsAtUtc < actual[index].StartsAtUtc, "in order, and joined where they touch");

            var from = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(-1);
            for (var quarter = 0; quarter < 9 * 96; quarter++)
            {
                var instant = from.AddMinutes(quarter * 15);
                var local = TimeZoneInfo.ConvertTime(instant, info);
                // The repeated hour has a rule of its own, tested above.
                if (info.IsAmbiguousTime(local.DateTime)) continue;
                var (date, minute) = (DateOnly.FromDateTime(local.DateTime), local.Hour * 60 + local.Minute);
                bool Holds(CalendarEntry entry) => entry.FirstDate <= date && date <= entry.LastDate && (entry.StartMinute ?? 0) <= minute && minute < (entry.EndMinute ?? 1440);
                var expected = date >= first && date <= first.AddDays(6)
                    && (periods.Any(period => period.Day == date.DayOfWeek && period.StartMinute <= minute && minute < period.EndMinute) || entries.Any(entry => entry.Kind == CalendarEntryKind.SpecialHours && Holds(entry)))
                    && !entries.Any(entry => entry.Kind != CalendarEntryKind.SpecialHours && Holds(entry));
                Assert.True(expected == actual.Any(part => part.StartsAtUtc <= instant && instant < part.EndsAtUtc), $"round {round}, {local:yyyy-MM-dd HH:mm zzz}: expected {expected}");
            }
        }
    }

    [Theory]
    [InlineData(0, true), InlineData(60, true), InlineData(240, true), InlineData(255, false), InlineData(-15, false), InlineData(50, false)]
    public void TheTravelPause_IsUpToFourHoursInQuarters(int minutes, bool allowed) => Assert.Equal(allowed, PanditSchedule.IsTravelBuffer(minutes));

    [Theory]
    [InlineData("time_zone_unknown"), InlineData("schedule_hours_invalid"), InlineData("schedule_hours_overlap"), InlineData("schedule_entry_invalid")]
    public void ARefusedRule_IsABadRequest(string code) => Assert.Equal((400, code), (PanditException.From(new PanditRuleException(code, "x")).Status, PanditException.From(new PanditRuleException(code, "x")).Code));

    [Fact]
    public void TheVersionOfASchedule_IsNoVersionOfAnythingElse()
    {
        Assert.Equal("s1-2", PanditETag.Schedule(2));
        Assert.Equal(2, PanditETag.Require("\"s1-2\"", 's'));
        Assert.Equal("if_match_invalid", Assert.Throws<PanditException>(() => PanditETag.Require("\"d1-2\"", 's')).Code);
        Assert.Equal("if_match_invalid", Assert.Throws<PanditException>(() => PanditETag.Require("\"s1-2\"", 'd')).Code);
    }
}
