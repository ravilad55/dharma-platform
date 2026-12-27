using System.Globalization;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using static Dharma.Unit.Tests.Food;

namespace Dharma.Unit.Tests;

/// <summary>What the public sees of an outlet: whether it is listed, when it opens or closes next, and the merged reasons.</summary>
public sealed class FoodPublicListingTests
{
    private static OpeningPeriod Period(DayOfWeek day, string opens, string closes) =>
        new(day, TimeOnly.Parse(opens, CultureInfo.InvariantCulture), TimeOnly.Parse(closes, CultureInfo.InvariantCulture));

    private static OutletOperatingState With(params OpeningPeriod[] periods) => Ready with { Hours = OpeningHours.Create("Asia/Kolkata", periods) };

    private static OutletOperatingState ClosedFrom(OutletOperatingState state, params (string From, string Until)[] closures) =>
        state with { Closures = [.. closures.Select(closure => new TemporaryClosure(At(closure.From), At(closure.Until)))] };

    [Fact]
    public void OnlyOutletsInOperationWithAValidVerifiedLicence_AreListed()
    {
        Assert.True(PublicListing.Includes(Ready, Noon));
        foreach (var hidden in new[]
                 {
                     Ready with { Business = BusinessStatus.Suspended }, Ready with { Business = BusinessStatus.PendingApproval }, Ready with { Business = BusinessStatus.Rejected },
                     Ready with { Outlet = OutletStatus.Draft }, Ready with { Outlet = OutletStatus.Deactivated },
                     Ready with { Archived = ArchiveEntry.Restore("other", "note", Guid.NewGuid(), Noon) },
                     Ready with { Licence = OutletLicence.None }, Ready with { Licence = OutletLicence.None.Submit(Admin, Licence("2030-01-01"), Noon) },
                     Ready with { Licence = VerifiedUntil("2026-12-20") }
                 })
            Assert.False(PublicListing.Includes(hidden, Noon));
        // The accepted rule of phase 1 is as before.
        Assert.True(OrderAcceptance.IsDiscoverable(Ready with { Licence = VerifiedUntil("2026-12-20") }));
        // Closed, paused and dine-in only outlets are listed.
        Assert.True(PublicListing.Includes(Ready with { Hours = null, Pause = OutletPause.UntilResumed, Services = OutletServices.Create(OutletKind.Restaurant, true, false, false) }, Noon));
    }

    [Fact]
    public void TheLastDayOfTheLicence_EndsByTheClockOfTheOutlet()
    {
        var state = Ready with { Licence = VerifiedUntil("2026-12-21") };
        Assert.True(PublicListing.Includes(state, At("2026-12-21T23:59:59+05:30")));
        Assert.False(PublicListing.Includes(state, At("2026-12-22T00:00:00+05:30")));
    }

    [Theory]
    [InlineData("2026-12-21T12:00:00+05:30", true, "2026-12-21T22:00:00+05:30")] // open: closes today
    [InlineData("2026-12-21T09:59:59+05:30", false, "2026-12-21T10:00:00+05:30")] // opens in a second
    [InlineData("2026-12-21T10:00:00+05:30", true, "2026-12-21T22:00:00+05:30")] // the moment of opening is over
    [InlineData("2026-12-21T22:00:00+05:30", false, "2026-12-28T10:00:00+05:30")] // only on Mondays: in a week
    [InlineData("2026-12-22T08:00:00+05:30", false, "2026-12-28T10:00:00+05:30")]
    public void TheNextChange_FollowsTheWeeklyHours(string now, bool open, string next)
    {
        Assert.Equal(open, OutletSchedule.IsOpenAt(Ready, At(now)));
        Assert.Equal(At(next), OutletSchedule.NextChangeAfter(Ready, At(now)));
    }

    [Fact]
    public void PeriodsPastMidnight_AndPeriodsThatTouch_AreOneOpening()
    {
        var late = With(Period(DayOfWeek.Sunday, "18:00", "02:00"));
        Assert.True(OutletSchedule.IsOpenAt(late, At("2026-12-21T01:00:00+05:30")));
        Assert.Equal(At("2026-12-21T02:00:00+05:30"), OutletSchedule.NextChangeAfter(late, At("2026-12-21T01:00:00+05:30")));
        var touching = With(Period(DayOfWeek.Monday, "10:00", "15:00"), Period(DayOfWeek.Monday, "15:00", "00:00"), Period(DayOfWeek.Tuesday, "00:00", "03:00"));
        Assert.Equal(At("2026-12-22T03:00:00+05:30"), OutletSchedule.NextChangeAfter(touching, Noon));
    }

    [Fact]
    public void Closures_EndAnOpening_AndDelayTheNextOne()
    {
        var always = With([.. Enum.GetValues<DayOfWeek>().Select(day => Period(day, "00:00", "00:00"))]);
        Assert.Null(OutletSchedule.NextChangeAfter(always, Noon));
        Assert.Null(OutletSchedule.NextChangeAfter(Ready with { Hours = null }, Noon));
        // A closure that begins, two that overlap, and one of several weeks.
        Assert.Equal(At("2026-12-21T14:00:00+05:30"), OutletSchedule.NextChangeAfter(ClosedFrom(Ready, ("2026-12-21T14:00:00+05:30", "2026-12-21T15:00:00+05:30")), Noon));
        var overlapping = ClosedFrom(always, ("2026-12-21T10:00:00+05:30", "2026-12-21T13:00:00+05:30"), ("2026-12-21T12:30:00+05:30", "2026-12-21T16:00:00+05:30"));
        Assert.False(OutletSchedule.IsOpenAt(overlapping, Noon));
        Assert.Equal(At("2026-12-21T16:00:00+05:30"), OutletSchedule.NextChangeAfter(overlapping, Noon));
        var weeks = ClosedFrom(Ready, ("2026-12-20T00:00:00+05:30", "2027-02-03T00:00:00+05:30"));
        Assert.Equal(At("2027-02-08T10:00:00+05:30"), OutletSchedule.NextChangeAfter(weeks, Noon));
    }

    [Fact]
    public void WhenClocksChange_TheAnswerIsTheMomentAtWhichTheOutletReallyOpens()
    {
        // In Berlin the clock jumps from 02:00 to 03:00 on 28 March 2027.
        var state = Ready with { TimeZone = OutletTimeZone.Find("Europe/Berlin"), Hours = OpeningHours.Create("Europe/Berlin", [Period(DayOfWeek.Sunday, "02:30", "05:00")]) };
        var next = OutletSchedule.NextChangeAfter(state, At("2027-03-27T12:00:00Z"));
        Assert.Equal(At("2027-03-28T01:00:00Z"), next);
        Assert.False(OutletSchedule.IsOpenAt(state, next!.Value.AddSeconds(-1)));
        // It shows 02:00 to 03:00 twice on 31 October 2027.
        var zone = OutletTimeZone.Find("Europe/Berlin");
        Assert.Equal([At("2027-10-31T00:30:00Z"), At("2027-10-31T01:30:00Z")], zone.InstantsOf(new DateOnly(2027, 10, 31), new TimeOnly(2, 30)).Order());
    }

    [Fact]
    public void EveryInternalReason_HasAPublicCode_ThatTellsNoMoreThanIntended()
    {
        string Takeaway(OrderAcceptanceReason reason) => CatalogueAvailability.Of(reason, FulfilmentType.Takeaway, true, null);
        Assert.Equal("available", Takeaway(OrderAcceptanceReason.Accepted));
        Assert.Equal("sold_out", CatalogueAvailability.Of(OrderAcceptanceReason.Accepted, FulfilmentType.Takeaway, false, true));
        Assert.Equal("sold_out", CatalogueAvailability.Of(OrderAcceptanceReason.Accepted, FulfilmentType.Delivery, false, true));
        Assert.Equal("not_offered", Takeaway(OrderAcceptanceReason.FulfilmentNotOffered));
        Assert.Equal(["closed", "closed"], new[] { OrderAcceptanceReason.TemporarilyClosed, OrderAcceptanceReason.OutsideOpeningHours }.Select(Takeaway));
        var others = Enum.GetValues<OrderAcceptanceReason>().Except([OrderAcceptanceReason.Accepted, OrderAcceptanceReason.FulfilmentNotOffered, OrderAcceptanceReason.TemporarilyClosed, OrderAcceptanceReason.OutsideOpeningHours]);
        Assert.All(others, reason => Assert.Equal("not_taking_orders", Takeaway(reason)));
        // The PIN code matters only for delivery, and only if nothing else prevents it.
        string Delivery(OrderAcceptanceReason reason, bool? serves) => CatalogueAvailability.Of(reason, FulfilmentType.Delivery, true, serves);
        Assert.Equal(["pin_required", "pin_not_served", "available"], new bool?[] { null, false, true }.Select(serves => Delivery(OrderAcceptanceReason.Accepted, serves)));
        foreach (var serves in new bool?[] { null, false, true })
        {
            Assert.Equal("available", CatalogueAvailability.Of(OrderAcceptanceReason.Accepted, FulfilmentType.Takeaway, true, serves));
            Assert.All(Enum.GetValues<OrderAcceptanceReason>().Except([OrderAcceptanceReason.Accepted]), reason => Assert.Equal(Takeaway(reason), Delivery(reason, serves)));
        }
    }

    [Theory]
    [InlineData("a", null, null, 1, 20, "search")]
    [InlineData(null, "bakery", null, 1, 20, "kind")]
    [InlineData(null, "Restaurant", null, 1, 20, "kind")]
    [InlineData(null, null, "pickup", 1, 20, "service")]
    [InlineData(null, null, null, 0, 20, "page")]
    [InlineData(null, null, null, 1, 0, "pageSize")]
    [InlineData(null, null, null, 1, 51, "pageSize")]
    [InlineData(null, null, null, int.MaxValue, 50, "page")]
    public void AWrongRequest_IsRefusedForItsField(string? search, string? kind, string? service, int page, int pageSize, string field)
    {
        Assert.Null(CatalogueQuery.Create(search, kind, service is null ? null : [service], false, null, false, page, pageSize, out var errors));
        Assert.Equal([field], errors.Keys);
    }

    [Theory]
    [InlineData("41103", false)]
    [InlineData("4110381", false)]
    [InlineData("011038", false)]
    [InlineData(" 411038", false)]
    [InlineData("41103a", false)]
    [InlineData("\u0664\u0661\u0661\u0660\u0663\u0668", false)] // digits of another script
    [InlineData("41103\n", false)]
    [InlineData(null, true)]
    [InlineData("", true)]
    public void AWrongPinCode_OrNoneWhereOneIsNeeded_IsRefused_WithoutRepeatingIt(string? pin, bool deliversToPin)
    {
        Assert.Null(CatalogueQuery.Create(null, null, null, false, pin, deliversToPin, 1, 20, out var errors));
        Assert.Equal(["pin"], errors.Keys);
        if (!string.IsNullOrEmpty(pin)) Assert.DoesNotContain(pin, Assert.Single(errors["pin"]), StringComparison.Ordinal);
    }

    [Fact]
    public void ARightRequest_IsTidiedUp()
    {
        var query = CatalogueQuery.Create("  dosa ", "cloud_kitchen", ["delivery", "delivery"], true, "411038", true, 3, 50, out var errors)!;
        Assert.Empty(errors);
        Assert.Equal(("dosa", OutletKind.CloudKitchen, "delivery", 100), (query.Search, query.Kind, Assert.Single(query.Services), query.Skip));
        Assert.Equal(("411038", true), (query.Pin, query.DeliversToPin));
        Assert.Null(CatalogueQuery.Create("   ", "", [], false, "", false, 1, 20, out _)!.Search);
        Assert.NotNull(CatalogueQuery.Create(new string('a', 100), null, null, false, null, false, 1, 20, out _));
        Assert.Null(CatalogueQuery.Create(new string('a', 101), null, null, false, null, false, 1, 20, out _));
    }
}
