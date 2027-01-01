using System.Globalization;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;

namespace Dharma.Unit.Tests;

/// <summary>Which times are free, and the limits of a schedule. Everything here is calculation; no database and no API.</summary>
public sealed class PanditAvailabilityTests
{
    // A Friday.
    private static readonly DateOnly Friday = new(2027, 1, 1);
    private static readonly PanditTimeZone India = PanditTimeZone.Find("Asia/Kolkata");
    private static readonly PanditTimeZone Berlin = PanditTimeZone.Find("Europe/Berlin");

    private static int Minute(string time) => ScheduleCodes.FindMinute(time)!.Value;
    private static WorkingPeriod Period(DayOfWeek day, string from, string until) => new(day, Minute(from), Minute(until));
    private static PanditSchedule Schedule(PanditTimeZone zone, int pause, params WorkingPeriod[] periods) => new(zone, pause, WeeklyHours.Create(periods), []);
    private static CalendarEntry Entry(CalendarEntryKind kind, DateOnly day, string? from = null, string? until = null, DateOnly? last = null) =>
        CalendarEntry.Create(Guid.NewGuid(), kind, day, last ?? day, ScheduleCodes.FindMinute(from), ScheduleCodes.FindMinute(until), Friday);
    private static DateTimeOffset At(DateOnly day, string time, PanditTimeZone? zone = null) => (zone ?? India).StartOf(day).AddMinutes(Minute(time));
    private static TimeSpanUtc Ceremony(DateOnly day, string from, string until) => new(At(day, from), At(day, until));
    private static string CodeOf(Action action) => Assert.Throws<PanditRuleException>(action).Code;

    /// <summary>The free starts on this day, long before which it is asked.</summary>
    private static string[] Free(PanditSchedule schedule, int minutes, DateOnly day, params TimeSpanUtc[] reserved)
    {
        var starts = PanditAvailability.Starts(India, day, day, At(day, "00:00").AddDays(-10));
        var states = PanditAvailability.StatesOf(schedule, reserved, starts, minutes);
        return [.. starts.Where((_, index) => states[index] == StartState.Free).Select(start => India.LocalTimeAt(start).ToString("HH:mm", CultureInfo.InvariantCulture))];
    }

    private static StartState StateAt(PanditSchedule schedule, int minutes, DateTimeOffset start, params TimeSpanUtc[] reserved) => PanditAvailability.StatesOf(schedule, reserved, [start], minutes).Single();

    [Fact]
    public void StartsAreEveryHalfHour_FromTwentyFourHoursToNinetyDaysAhead()
    {
        var now = At(Friday, "10:00");
        string[] On(DateOnly first, DateOnly last, DateTimeOffset at) => [.. PanditAvailability.Starts(India, first, last, at).Select(start => India.LocalTimeAt(start).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture))];
        Assert.Empty(On(Friday, Friday, now));
        // Exactly 24 hours ahead is allowed, one second less is not.
        Assert.Equal((28, "01-02 10:00", "01-02 23:30"), (On(Friday, Friday.AddDays(1), now).Length, On(Friday, Friday.AddDays(1), now)[0], On(Friday, Friday.AddDays(1), now)[^1]));
        Assert.Equal("01-02 10:30", On(Friday, Friday.AddDays(1), now.AddSeconds(1))[0]);
        // The same at the other end.
        Assert.Equal("04-01 10:00", On(Friday.AddDays(90), Friday.AddDays(95), now)[^1]);
        Assert.Equal("04-01 09:30", On(Friday.AddDays(90), Friday.AddDays(95), now.AddSeconds(-1))[^1]);
        Assert.Empty(On(Friday.AddDays(91), Friday.AddDays(95), now));
        Assert.Equal(48, On(Friday.AddDays(5), Friday.AddDays(5), now).Length);
        // Any date can be sent.
        Assert.Empty(On(DateOnly.MinValue, DateOnly.MinValue, now));
        Assert.Empty(On(DateOnly.MaxValue, DateOnly.MaxValue, now));
        Assert.Equal(89 * 48 + 1, On(DateOnly.MinValue, DateOnly.MaxValue, now).Length);
    }

    [Fact]
    public void TheWholeCeremonyMustLieInTheWorkingTime()
    {
        var schedule = Schedule(India, 60, Period(DayOfWeek.Friday, "09:15", "12:00"), Period(DayOfWeek.Friday, "15:00", "17:00"));
        Assert.Equal(["09:30", "10:00", "15:00"], Free(schedule, 120, Friday));
        // The pause does not have to lie in the working time.
        Assert.Equal(["09:30", "15:00", "15:30"], Free(schedule with { TravelBufferMinutes = 240 }, 90, Friday).Where(time => time is not ("10:00" or "10:30")));
        Assert.Empty(Free(schedule, 180, Friday));
        Assert.Empty(Free(schedule, 60, Friday.AddDays(1)));
        foreach (var (time, state) in new[] { ("06:00", StartState.NotWorking), ("09:00", StartState.TooShort), ("11:30", StartState.TooShort), ("12:00", StartState.NotWorking) })
            Assert.Equal((time, state), (time, StateAt(schedule, 120, At(Friday, time))));
    }

    [Fact]
    public void ExactlyOnePause_LiesBetweenTwoCeremonies()
    {
        var schedule = Schedule(India, 60, Period(DayOfWeek.Friday, "06:00", "22:00"));
        var other = Ceremony(Friday, "12:00", "14:00");
        var free = Free(schedule, 60, Friday, other);
        // 10:00 to 11:00, an hour on the way, 12:00; and 14:00, an hour on the way, 15:00.
        Assert.Equal(["10:00", "15:00"], [free.Last(time => string.CompareOrdinal(time, "12") < 0), free.First(time => string.CompareOrdinal(time, "12") > 0)]);
        Assert.Equal(["11:00", "14:00"], Free(schedule with { TravelBufferMinutes = 0 }, 60, Friday, other).Where(time => time is "11:00" or "11:30" or "12:00" or "13:30" or "14:00"));
        // A pause of 45 minutes ends at a quarter to, so the next start is on the hour.
        Assert.DoesNotContain("14:30", Free(schedule with { TravelBufferMinutes = 45 }, 60, Friday, other));
        Assert.Contains("15:00", Free(schedule with { TravelBufferMinutes = 45 }, 60, Friday, other));
        Assert.Equal(StartState.Reserved, StateAt(schedule, 60, At(Friday, "13:00"), other));
        // The order in which the ceremonies are named does not matter, and those of the day before count, too.
        Assert.Equal(Free(schedule, 60, Friday, Ceremony(Friday, "08:00", "09:00"), other), Free(schedule, 60, Friday, other, Ceremony(Friday, "08:00", "09:00")));
        var early = Schedule(India, 120, Period(DayOfWeek.Friday, "00:00", "04:00"));
        Assert.Equal(["01:30", "02:00", "02:30", "03:00"], Free(early, 60, Friday, new TimeSpanUtc(At(Friday, "00:00").AddHours(-3), At(Friday, "00:00").AddMinutes(-30))));
    }

    [Fact]
    public void ACeremonyCanRunOverMidnight_AndAnExceptionOfTheNextDayCounts()
    {
        var night = Schedule(India, 60, Period(DayOfWeek.Friday, "20:00", "24:00"), Period(DayOfWeek.Saturday, "00:00", "02:00"));
        Assert.Equal(["20:00", "20:30", "21:00", "21:30", "22:00", "22:30", "23:00"], Free(night, 180, Friday));
        Assert.Equal(["20:00", "20:30", "21:00"], Free(night with { Entries = [Entry(CalendarEntryKind.DayOff, Friday.AddDays(1))] }, 180, Friday));
        Assert.Equal(["00:00", "00:30", "01:00"], Free(night, 60, Friday.AddDays(1)));
        // The part before midnight is off, the part after it is not.
        Assert.Equal(["00:00", "00:30", "01:00"], Free(night with { Entries = [Entry(CalendarEntryKind.Holiday, Friday)] }, 60, Friday.AddDays(1)));
    }

    [Fact]
    public void SpecialHoursOfferTimes_AndUnavailableTimeWins()
    {
        var schedule = Schedule(India, 60, Period(DayOfWeek.Friday, "09:00", "12:00"));
        var special = Entry(CalendarEntryKind.SpecialHours, Friday, "12:00", "14:00");
        Assert.Equal(["09:00", "09:30", "10:00", "10:30", "11:00"], Free(schedule with { Entries = [special] }, 180, Friday));
        Assert.Equal(["10:30", "11:00", "11:30", "12:00", "12:30", "13:00"], Free(schedule with { Entries = [special, Entry(CalendarEntryKind.Unavailable, Friday, "09:00", "10:15")] }, 60, Friday));
        // The same time as special hours and as unavailable.
        Assert.Empty(Free(schedule with { Entries = [special, Entry(CalendarEntryKind.Unavailable, Friday, "12:00", "14:00"), Entry(CalendarEntryKind.Unavailable, Friday, "09:00", "12:00")] }, 60, Friday));
    }

    /// <summary>On 28 March 2027 the clocks in Berlin go from 02:00 to 03:00, and on 31 October from 03:00 back to 02:00.</summary>
    [Fact]
    public void WhenTheClocksChange_ACeremonyStillTakesItsRealTime()
    {
        var (spring, autumn) = (new DateOnly(2027, 3, 28), new DateOnly(2027, 10, 31));
        string[] StartsOn(DateOnly date) => [.. PanditAvailability.Starts(Berlin, date, date, Berlin.StartOf(date).AddDays(-10)).Select(start => Berlin.LocalTimeAt(start).ToString("HH:mm zzz", CultureInfo.InvariantCulture))];
        Assert.Equal((46, 50, 48), (StartsOn(spring).Length, StartsOn(autumn).Length, StartsOn(spring.AddDays(1)).Length));
        Assert.DoesNotContain(StartsOn(spring), start => start.StartsWith("02:", StringComparison.Ordinal));
        Assert.Equal(["02:00 +02:00", "02:30 +02:00", "02:00 +01:00", "02:30 +01:00"], StartsOn(autumn).Where(start => start.StartsWith("02:", StringComparison.Ordinal)));

        // From 01:00 to 04:00 on the clock are two hours in spring and four in autumn.
        var schedule = Schedule(Berlin, 60, Period(DayOfWeek.Sunday, "01:00", "04:00"));
        Assert.Equal((StartState.Free, StartState.TooShort), (StateAt(schedule, 120, Berlin.StartOf(spring).AddHours(1)), StateAt(schedule, 150, Berlin.StartOf(spring).AddHours(1))));
        Assert.Equal((StartState.Free, StartState.TooShort), (StateAt(schedule, 240, Berlin.StartOf(autumn).AddHours(1)), StateAt(schedule, 270, Berlin.StartOf(autumn).AddHours(1))));
    }

    /// <summary>The hours have their meaning where the Pandit is, and the date where the ceremony is.</summary>
    [Fact]
    public void APanditInAnotherTimeZone_IsFreeAtTheOwnHours()
    {
        // 09:00 to 11:00 in Berlin are 13:30 to 15:30 in India in winter and 12:30 to 14:30 in summer.
        var schedule = Schedule(Berlin, 60, Period(DayOfWeek.Friday, "09:00", "11:00"));
        Assert.Equal(["13:30", "14:00", "14:30"], Free(schedule, 60, Friday));
        Assert.Equal(["12:30", "13:00", "13:30"], Free(schedule, 60, new DateOnly(2027, 7, 2)));
        // Friday evening there is Saturday here.
        Assert.Equal(["00:30", "01:00"], Free(Schedule(Berlin, 60, Period(DayOfWeek.Friday, "20:00", "21:30")), 60, Friday.AddDays(1)));
    }

    [Fact]
    public void ATimeIsOfferedOnlyIfEnoughPanditsAreFreeAtTheSameTime()
    {
        DateTimeOffset[] starts = [At(Friday, "09:00"), At(Friday, "09:30"), At(Friday, "10:00")];
        StartState[][] pandits = [[StartState.Free, StartState.Free, StartState.Reserved], [StartState.TooShort, StartState.Free, StartState.Free], [StartState.NotWorking, StartState.Free, StartState.NotWorking]];
        DateTimeOffset[] Offered(int required) => [.. PanditAvailability.Offered(pandits, starts, required)];
        Assert.Equal(starts, Offered(1));
        Assert.Equal([starts[1]], Offered(2));
        Assert.Equal([starts[1]], Offered(3));
        Assert.Empty(Offered(4));
        Assert.Throws<ArgumentOutOfRangeException>(() => Offered(0));
    }

    /// <summary>Random Pandits and ceremonies. The slow calculation looks at every quarter of an hour and at every ceremony, one by one.</summary>
    [Fact]
    public void TheFastCalculation_AgreesWithASlowOne()
    {
        var random = new Random(20261231);
        var (free, all) = (0, 0);
        for (var round = 0; round < 250; round++)
        {
            var first = round % 3 == 0 ? new DateOnly(2027, 3, 26) : round % 3 == 1 ? new DateOnly(2027, 10, 29) : Friday.AddDays(random.Next(300));
            var starts = PanditAvailability.Starts(India, first, first.AddDays(3), India.StartOf(first).AddDays(-1).AddHours(-random.Next(30)));
            var (minutes, required) = (random.Next(1, 40) * 15, random.Next(1, 4));
            var pandits = Enumerable.Range(0, 4).Select(_ =>
            {
                var periods = Enum.GetValues<DayOfWeek>().SelectMany(day =>
                {
                    var (start, end) = (random.Next(0, 40) * 15, random.Next(41, 70) * 15);
                    return random.Next(4) == 0 ? new WorkingPeriod[] { new(day, 0, 1440) } : [new(day, start, end), new(day, end + random.Next(3) * 15, 1440)];
                });
                var entries = Enumerable.Range(0, random.Next(4)).Select(_ =>
                {
                    var (kind, day, start) = ((CalendarEntryKind)random.Next(1, 5), first.AddDays(random.Next(-1, 5)), random.Next(90) * 15);
                    return CalendarEntry.HasTimes(kind) ? CalendarEntry.Restore(Guid.NewGuid(), kind, day, day, start, start + 90) : CalendarEntry.Restore(Guid.NewGuid(), kind, day, day, null, null);
                }).ToArray();
                var schedule = new PanditSchedule(random.Next(2) == 0 ? India : Berlin, random.Next(17) * 15, WeeklyHours.Create(periods), entries);
                var reserved = Enumerable.Range(0, random.Next(8)).Select(_ => India.StartOf(first).AddMinutes(random.Next(-100, 500) * 15)).Select(start => new TimeSpanUtc(start, start.AddMinutes(random.Next(1, 20) * 15))).ToArray();
                return (Schedule: schedule, Reserved: reserved);
            }).ToArray();

            var expected = starts.Where(start => pandits.Count(pandit =>
            {
                var working = pandit.Schedule.WorkingTimes(first.AddDays(-4), first.AddDays(8));
                for (var instant = start; instant < start.AddMinutes(minutes); instant = instant.AddMinutes(15))
                    if (!working.Any(part => part.StartsAtUtc <= instant && instant.AddMinutes(15) <= part.EndsAtUtc)) return false;
                var pause = TimeSpan.FromMinutes(pandit.Schedule.TravelBufferMinutes);
                return pandit.Reserved.All(other => start - other.EndsAtUtc >= pause || other.StartsAtUtc - start.AddMinutes(minutes) >= pause);
            }) >= required).ToArray();
            var actual = PanditAvailability.Offered([.. pandits.Select(pandit => PanditAvailability.StatesOf(pandit.Schedule, pandit.Reserved, starts, minutes))], starts, required);
            Assert.Equal(expected, actual);
            (free, all) = (free + actual.Count, all + starts.Count);
        }
        // Otherwise the comparison would say nothing.
        Assert.InRange(free, all / 10, all * 9 / 10);
    }

    [Fact]
    public void AServiceArea_HasUpToTwoHundredDifferentPinCodes()
    {
        var area = ServiceArea.Create(["411002", "411001", "110001"]);
        Assert.Equal(["110001", "411001", "411002"], area.PostalCodes);
        Assert.True(area.Serves("411001") && !area.Serves("411003") && !ServiceArea.None.Serves("411001"));
        Assert.True(area.SameAs(ServiceArea.Create(["110001", "411002", "411001"])) && !area.SameAs(ServiceArea.None));
        foreach (var wrong in new[] { null, "", "41100", "4110011", "011001", "41100a", " 411001", "४११००१" }) Assert.Equal("pin_code_invalid", CodeOf(() => ServiceArea.Create(["110001", wrong])));
        Assert.Equal("pin_code_repeated", CodeOf(() => ServiceArea.Create(["411001", "411002", "411001"])));
        string[] Codes(int count) => [.. Enumerable.Range(400000, count).Select(code => code.ToString(CultureInfo.InvariantCulture))];
        Assert.Equal(200, ServiceArea.Create(Codes(200)).PostalCodes.Count);
        Assert.Equal("service_area_too_large", CodeOf(() => ServiceArea.Create(Codes(201))));
    }

    [Fact]
    public void APandit_PerformsUpToTwoHundredDifferentPoojas()
    {
        Guid[] ids = [.. Enumerable.Range(0, 201).Select(_ => Guid.NewGuid())];
        var performed = PerformedPoojas.Create(ids[..200]);
        Assert.True(performed.Includes(ids[199]) && !performed.Includes(ids[200]) && performed.SameAs(PerformedPoojas.Create([.. ids[..200].Reverse()])) && !performed.SameAs(PerformedPoojas.None));
        foreach (var wrong in new[] { ids, [ids[0], ids[0]], [Guid.Empty] }) Assert.Equal("schedule_poojas_invalid", CodeOf(() => PerformedPoojas.Create(wrong)));
    }

    [Theory]
    [InlineData(CalendarEntryKind.DayOff, 60), InlineData(CalendarEntryKind.Holiday, 60), InlineData(CalendarEntryKind.Unavailable, 200), InlineData(CalendarEntryKind.SpecialHours, 200)]
    public void EachKindOfException_HasALimit_AndWhatIsOverDoesNotCount(CalendarEntryKind kind, int limit)
    {
        CalendarEntry Some(CalendarEntryKind of, DateOnly day) => CalendarEntry.HasTimes(of) ? Entry(of, day, "09:00", "10:00") : Entry(of, day);
        var schedule = PanditSchedule.Initial;
        for (var index = 0; index < limit; index++) schedule = schedule.With(Some(kind, Friday.AddDays(index)), Friday);
        var refusal = Assert.Throws<PanditRuleException>(() => schedule.With(Some(kind, Friday.AddDays(300)), Friday));
        Assert.Equal("schedule_entry_limit", refusal.Code);
        Assert.Contains($" {limit} ", refusal.Message, StringComparison.Ordinal);
        foreach (var other in Enum.GetValues<CalendarEntryKind>())
        {
            // Days off and holidays share one limit.
            if (other == kind || (!CalendarEntry.HasTimes(kind) && !CalendarEntry.HasTimes(other))) Assert.Throws<PanditRuleException>(() => schedule.With(Some(other, Friday), Friday));
            else Assert.Equal(limit + 1, schedule.With(Some(other, Friday), Friday).Entries.Count);
        }
        // The first one is over tomorrow, and a cancelled one is no longer in the list.
        Assert.Equal(limit + 1, schedule.With(Some(kind, Friday.AddDays(300)), Friday.AddDays(1)).Entries.Count);
        Assert.Equal(limit, (schedule with { Entries = [.. schedule.Entries.Skip(1)] }).With(Some(kind, Friday), Friday).Entries.Count);
    }

    [Fact]
    public void RefusalsOfTheNewRules_HaveTheirStatus_AndALimitIsNotAudited()
    {
        foreach (var code in new[] { "pin_code_invalid", "pin_code_repeated", "service_area_too_large", "schedule_poojas_invalid" })
            Assert.Equal((400, code, false), Seen(code));
        Assert.Equal((409, "schedule_entry_limit", false), Seen("schedule_entry_limit"));
        static (int, string, bool) Seen(string code)
        {
            var refusal = PanditException.From(new PanditRuleException(code, "x"));
            return (refusal.Status, refusal.Code, refusal.Audited);
        }
    }

    [Fact]
    public void TheDecidedValues() =>
        Assert.Equal((30, 24, 90, 31, "Asia/Kolkata"), (PanditAvailability.StartStepMinutes, PanditAvailability.MinNoticeHours, PanditAvailability.MaxDaysAhead, PanditAvailability.MaxDaysPerRequest, PanditAvailability.Place.Id));
}
