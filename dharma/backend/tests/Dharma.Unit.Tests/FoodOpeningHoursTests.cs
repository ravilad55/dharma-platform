using System.Globalization;
using Dharma.Restaurant.Domain;

namespace Dharma.Unit.Tests;

/// <summary>Every instant is written out. 21 December 2026 is a Monday; India is at +05:30 all year.</summary>
public sealed class FoodOpeningHoursTests
{
    private const string India = "Asia/Kolkata";
    private const string NewYork = "America/New_York";

    [Theory]
    [InlineData("2026-12-21T09:59:59.9999999+05:30", false)]
    [InlineData("2026-12-21T10:00:00+05:30", true)]
    [InlineData("2026-12-21T14:59:59.9999999+05:30", true)]
    [InlineData("2026-12-21T15:00:00+05:30", false)]
    [InlineData("2026-12-21T17:00:00+05:30", false)]
    [InlineData("2026-12-21T18:00:00+05:30", true)]
    [InlineData("2026-12-21T22:00:00+05:30", false)]
    [InlineData("2026-12-22T11:00:00+05:30", false)]
    public void SeveralPeriodsADay_IncludeTheStart_AndExcludeTheEnd(string instant, bool open)
    {
        var hours = Hours(India, Period(DayOfWeek.Monday, "18:00", "22:00"), Period(DayOfWeek.Monday, "10:00", "15:00"));

        Assert.Equal(open, hours.IsOpenAt(At(instant)));
    }

    [Theory]
    [InlineData("2026-12-25T17:59:00+05:30", false)]
    [InlineData("2026-12-25T18:00:00+05:30", true)]
    [InlineData("2026-12-26T00:00:00+05:30", true)]
    [InlineData("2026-12-26T01:59:00+05:30", true)]
    [InlineData("2026-12-26T02:00:00+05:30", false)]
    [InlineData("2026-12-25T01:00:00+05:30", false)]
    public void AnOvernightPeriod_BelongsToTheDayItOpens(string instant, bool open) =>
        Assert.Equal(open, Hours(India, Period(DayOfWeek.Friday, "18:00", "02:00")).IsOpenAt(At(instant)));

    [Theory]
    [InlineData("2026-12-26T23:00:00+05:30", true)]
    [InlineData("2026-12-27T01:00:00+05:30", true)]
    [InlineData("2026-12-27T02:00:00+05:30", false)]
    [InlineData("2026-12-20T01:00:00+05:30", true)]
    public void AnOvernightPeriod_RunsFromSaturdayIntoSunday(string instant, bool open) =>
        Assert.Equal(open, Hours(India, Period(DayOfWeek.Saturday, "22:00", "02:00")).IsOpenAt(At(instant)));

    [Theory]
    [InlineData("2026-12-21T00:00:00+05:30", true)]
    [InlineData("2026-12-21T23:59:59+05:30", true)]
    [InlineData("2026-12-22T00:00:00+05:30", false)]
    [InlineData("2026-12-20T23:59:59+05:30", false)]
    public void MidnightToMidnight_IsTheWholeDay(string instant, bool open) =>
        Assert.Equal(open, Hours(India, Period(DayOfWeek.Monday, "00:00", "00:00")).IsOpenAt(At(instant)));

    [Fact]
    public void SevenWholeDays_AreAlwaysOpen()
    {
        var hours = Hours(India, [.. Enum.GetValues<DayOfWeek>().Select(day => Period(day, "00:00", "00:00"))]);

        for (var hour = 0; hour < 7 * 24; hour++) Assert.True(hours.IsOpenAt(At("2026-12-20T00:00:00+05:30").AddHours(hour)));
    }

    [Fact]
    public void WithoutPeriods_NeverOpen() => Assert.False(Hours(India).IsOpenAt(At("2026-12-21T12:00:00+05:30")));

    [Fact]
    public void TheSameInstant_IsJudgedInTheZoneOfTheOutlet()
    {
        // 04:30 UTC on Monday: 10:00 on Monday in India, 23:30 on Sunday in New York.
        var instant = At("2026-12-21T04:30:00Z");

        Assert.True(Hours(India, Period(DayOfWeek.Monday, "10:00", "11:00")).IsOpenAt(instant));
        Assert.False(Hours(NewYork, Period(DayOfWeek.Monday, "10:00", "11:00")).IsOpenAt(instant));
        Assert.True(Hours(NewYork, Period(DayOfWeek.Sunday, "23:00", "00:00")).IsOpenAt(instant));
    }

    [Fact]
    public void TheOffsetOfTheSuppliedInstant_DoesNotMatter()
    {
        var hours = Hours(India, Period(DayOfWeek.Monday, "10:00", "11:00"));

        Assert.True(hours.IsOpenAt(At("2026-12-21T04:30:00Z")));
        Assert.True(hours.IsOpenAt(At("2026-12-20T23:30:00-05:00")));
    }

    // 8 March 2026 in New York: at 02:00 the clock jumps to 03:00 (07:00 UTC).
    [Theory]
    [InlineData("2026-03-08T06:29:59Z", false)]
    [InlineData("2026-03-08T06:30:00Z", true)]
    [InlineData("2026-03-08T06:59:59Z", true)]
    [InlineData("2026-03-08T07:00:00Z", true)]
    [InlineData("2026-03-08T07:59:59Z", true)]
    [InlineData("2026-03-08T08:00:00Z", false)]
    public void WhenClocksGoForward_ThePeriodIsAnHourShorter(string instant, bool open) =>
        Assert.Equal(open, Hours(NewYork, Period(DayOfWeek.Sunday, "01:30", "04:00")).IsOpenAt(At(instant)));

    [Theory]
    [InlineData("2026-03-08T06:59:59Z")]
    [InlineData("2026-03-08T07:00:00Z")]
    [InlineData("2026-03-08T07:30:00Z")]
    public void APeriodInsideTheSkippedHour_DoesNotOpenThatDay(string instant) =>
        Assert.False(Hours(NewYork, Period(DayOfWeek.Sunday, "02:00", "03:00")).IsOpenAt(At(instant)));

    // 1 November 2026 in New York: at 02:00 the clock goes back to 01:00 (06:00 UTC), so 01:00 to 02:00 occurs twice.
    [Theory]
    [InlineData("2026-11-01T04:59:59Z", false)]
    [InlineData("2026-11-01T05:00:00Z", true)]
    [InlineData("2026-11-01T05:30:00Z", false)]
    [InlineData("2026-11-01T06:00:00Z", true)]
    [InlineData("2026-11-01T06:29:59Z", true)]
    [InlineData("2026-11-01T06:30:00Z", false)]
    public void WhenClocksGoBack_TheRepeatedHourCountsBothTimes(string instant, bool open) =>
        Assert.Equal(open, Hours(NewYork, Period(DayOfWeek.Sunday, "01:00", "01:30")).IsOpenAt(At(instant)));

    [Theory]
    [InlineData("2026-11-01T01:59:59Z", false)]
    [InlineData("2026-11-01T02:00:00Z", true)]
    [InlineData("2026-11-01T07:59:59Z", true)]
    [InlineData("2026-11-01T08:00:00Z", false)]
    public void AnOvernightPeriod_KeepsItsLocalTimes_WhenClocksGoBack(string instant, bool open) =>
        Assert.Equal(open, Hours(NewYork, Period(DayOfWeek.Saturday, "22:00", "03:00")).IsOpenAt(At(instant)));

    [Fact]
    public void OverlappingPeriods_AreRefused_InAnyOrder()
    {
        AssertOverlap(Period(DayOfWeek.Monday, "14:00", "18:00"), Period(DayOfWeek.Monday, "10:00", "15:00"));
        AssertOverlap(Period(DayOfWeek.Monday, "10:00", "18:00"), Period(DayOfWeek.Monday, "12:00", "13:00"));
        AssertOverlap(Period(DayOfWeek.Monday, "10:00", "15:00"), Period(DayOfWeek.Monday, "10:00", "15:00"));
    }

    [Fact]
    public void OverlapsAcrossMidnight_AreRefused_AlsoAtTheEndOfTheWeek()
    {
        AssertOverlap(Period(DayOfWeek.Friday, "18:00", "02:00"), Period(DayOfWeek.Saturday, "01:00", "05:00"));
        AssertOverlap(Period(DayOfWeek.Sunday, "01:00", "05:00"), Period(DayOfWeek.Saturday, "18:00", "02:00"));
    }

    [Fact]
    public void PeriodsThatOnlyTouch_AreAllowed_AndLeaveNoGap()
    {
        var hours = Hours(India,
            Period(DayOfWeek.Sunday, "02:00", "05:00"), Period(DayOfWeek.Saturday, "18:00", "02:00"),
            Period(DayOfWeek.Monday, "10:00", "15:00"), Period(DayOfWeek.Monday, "15:00", "18:00"));

        Assert.True(hours.IsOpenAt(At("2026-12-27T02:00:00+05:30")));
        Assert.True(hours.IsOpenAt(At("2026-12-21T15:00:00+05:30")));
    }

    [Fact]
    public void InvalidPeriods_AreRefused()
    {
        Assert.Equal(OpeningHours.InvalidPeriod, Assert.Throws<FoodRuleException>(() => Period(DayOfWeek.Monday, "10:00", "10:00")).Code);
        Assert.Throws<ArgumentOutOfRangeException>(() => Period((DayOfWeek)7, "10:00", "11:00"));
    }

    [Theory]
    [InlineData("Asia/Nowhere")]
    [InlineData("India Standard Time")]
    public void UnknownAndWindowsTimeZones_AreRefused(string timeZoneId) =>
        Assert.Equal(OpeningHours.UnknownTimeZone, Assert.Throws<FoodRuleException>(() => Hours(timeZoneId)).Code);

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(null)]
    public void AMissingTimeZone_IsRefused_InsteadOfUsingTheServers(string? timeZoneId) =>
        Assert.ThrowsAny<ArgumentException>(() => Hours(timeZoneId!));

    [Fact]
    public void AClosure_IncludesTheStart_AndExcludesTheEnd()
    {
        var closure = new TemporaryClosure(At("2026-12-21T10:00:00+05:30"), At("2026-12-21T12:00:00+05:30"));

        Assert.Equal(TimeSpan.Zero, closure.FromUtc.Offset);
        Assert.False(closure.Covers(At("2026-12-21T04:29:59Z")));
        Assert.True(closure.Covers(At("2026-12-21T04:30:00Z")));
        Assert.True(closure.Covers(At("2026-12-21T06:29:59Z")));
        Assert.False(closure.Covers(At("2026-12-21T06:30:00Z")));
    }

    [Theory]
    [InlineData("2026-12-21T04:30:00Z")]
    [InlineData("2026-12-21T04:00:00Z")]
    public void AClosure_MustEndAfterItStarts(string until) =>
        Assert.Equal(OpeningHours.InvalidClosure, Assert.Throws<FoodRuleException>(() => new TemporaryClosure(At("2026-12-21T10:00:00+05:30"), At(until))).Code);

    private static void AssertOverlap(params OpeningPeriod[] periods) =>
        Assert.Equal(OpeningHours.OverlappingPeriods, Assert.Throws<FoodRuleException>(() => Hours(India, periods)).Code);

    private static OpeningHours Hours(string timeZoneId, params OpeningPeriod[] periods) => OpeningHours.Create(timeZoneId, periods);

    private static OpeningPeriod Period(DayOfWeek day, string opens, string closes) =>
        new(day, TimeOnly.Parse(opens, CultureInfo.InvariantCulture), TimeOnly.Parse(closes, CultureInfo.InvariantCulture));

    private static DateTimeOffset At(string instant) => DateTimeOffset.Parse(instant, CultureInfo.InvariantCulture);
}
