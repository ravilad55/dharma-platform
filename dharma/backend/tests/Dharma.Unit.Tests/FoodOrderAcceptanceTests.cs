using Dharma.Restaurant.Domain;

namespace Dharma.Unit.Tests;

public sealed class FoodOrderAcceptanceTests
{
    private static readonly DateTimeOffset Noon = Food.Noon;
    private static readonly OpeningHours Hours = Food.Ready.Hours!;
    private static readonly OutletOperatingState Open = Food.Ready;

    [Theory]
    [InlineData(FulfilmentType.Takeaway)]
    [InlineData(FulfilmentType.Delivery)]
    public void AnOpenOutlet_Accepts(FulfilmentType fulfilment)
    {
        var decision = OrderAcceptance.Decide(Open, fulfilment, Noon);

        Assert.True(decision.IsAccepted);
        Assert.Equal("accepted", decision.Code);
    }

    [Theory]
    [InlineData(BusinessStatus.PendingApproval, OrderAcceptanceReason.BusinessNotApproved)]
    [InlineData(BusinessStatus.Rejected, OrderAcceptanceReason.BusinessNotApproved)]
    [InlineData(BusinessStatus.Suspended, OrderAcceptanceReason.BusinessSuspended)]
    [InlineData((BusinessStatus)0, OrderAcceptanceReason.BusinessNotApproved)]
    public void WithoutATradingBusiness_AnActiveOutletRefuses(BusinessStatus business, OrderAcceptanceReason reason) =>
        AssertRefused(reason, Open with { Business = business });

    [Theory]
    [InlineData(OutletStatus.Draft)]
    [InlineData(OutletStatus.Deactivated)]
    [InlineData((OutletStatus)0)]
    public void AnOutletThatIsNotActive_Refuses_AlthoughItsBusinessIsApproved(OutletStatus outlet) =>
        AssertRefused(OrderAcceptanceReason.OutletInactive, Open with { Outlet = outlet });

    [Fact]
    public void AnArchivedOutlet_Refuses_EvenIfItWereActive()
    {
        var archived = OutletLifecycle.Archive(Open with { Outlet = OutletStatus.Draft }, Food.Admin, ArchiveReason.BusinessClosed, null, Noon, 0) with { Outlet = OutletStatus.Active };

        AssertRefused(OrderAcceptanceReason.OutletInactive, archived);
        Assert.False(OrderAcceptance.IsDiscoverable(archived));
    }

    [Fact]
    public void WithoutAVerifiedLicence_Refuses_AlsoWhileOneWaitsForReview()
    {
        AssertRefused(OrderAcceptanceReason.LicenceMissing, Open with { Licence = OutletLicence.None });
        AssertRefused(OrderAcceptanceReason.LicenceMissing, Open with { Licence = OutletLicence.None.Submit(Food.Admin, Food.Licence("2030-01-01"), Noon) });
    }

    /// <summary>Dine-in is information for guests. Such an outlet operates and is shown, but Dharma takes no food order for it.</summary>
    [Fact]
    public void ADineInOnlyOutlet_IsDiscoverable_ButTakesNoOrders()
    {
        var dineIn = OutletLifecycle.Activate(Open with { Outlet = OutletStatus.Draft, Services = OutletServices.Create(OutletKind.Restaurant, true, false, false) }, Food.Admin, Noon);

        Assert.True(OrderAcceptance.IsDiscoverable(dineIn));
        foreach (var fulfilment in Enum.GetValues<FulfilmentType>())
            Assert.Equal("fulfilment_not_offered", OrderAcceptance.Decide(dineIn, fulfilment, Noon).Code);
    }

    [Fact]
    public void OnlyActiveOutletsOfApprovedBusinesses_AreDiscoverable()
    {
        foreach (var business in Enum.GetValues<BusinessStatus>())
            foreach (var outlet in Enum.GetValues<OutletStatus>())
                Assert.Equal(business == BusinessStatus.Approved && outlet == OutletStatus.Active, OrderAcceptance.IsDiscoverable(Open with { Business = business, Outlet = outlet }));
        Assert.True(OrderAcceptance.IsDiscoverable(Open with { Pause = OutletPause.UntilResumed, Licence = OutletLicence.None }));
    }

    [Fact]
    public void OpeningHoursInAnotherTimeZone_AreAnError() =>
        Assert.Throws<ArgumentException>(() => OrderAcceptance.Decide(Open with { TimeZone = OutletTimeZone.Find("Asia/Dubai") }, FulfilmentType.Delivery, Noon));

    [Fact]
    public void AnIncompleteConfiguration_Refuses()
    {
        AssertRefused(OrderAcceptanceReason.OutletNotConfigured, Open with { Services = null });
        AssertRefused(OrderAcceptanceReason.OutletNotConfigured, Open with { Hours = null });
        AssertRefused(OrderAcceptanceReason.OutletNotConfigured, Open with { Hours = OpeningHours.Create("Asia/Kolkata", []) });
    }

    [Fact]
    public void OnlyTheOfferedFulfilment_IsAccepted()
    {
        var deliveryOnly = Open with { Services = OutletServices.Create(OutletKind.CloudKitchen, false, false, true) };
        var dineInOnly = Open with { Services = OutletServices.Create(OutletKind.Restaurant, true, false, false) };

        Assert.True(OrderAcceptance.Decide(deliveryOnly, FulfilmentType.Delivery, Noon).IsAccepted);
        Assert.Equal(OrderAcceptanceReason.FulfilmentNotOffered, OrderAcceptance.Decide(deliveryOnly, FulfilmentType.Takeaway, Noon).Reason);
        Assert.Equal(OrderAcceptanceReason.FulfilmentNotOffered, OrderAcceptance.Decide(dineInOnly, FulfilmentType.Takeaway, Noon).Reason);
        Assert.Equal(OrderAcceptanceReason.FulfilmentNotOffered, OrderAcceptance.Decide(dineInOnly, FulfilmentType.Delivery, Noon).Reason);
    }

    [Fact]
    public void AClosure_RefusesDuringOpeningHours_AndOnlyWhileItLasts()
    {
        var state = Open with { Closures = [new TemporaryClosure(Noon.AddDays(1), Noon.AddDays(2)), new TemporaryClosure(Noon, Noon.AddHours(1))] };

        AssertRefused(OrderAcceptanceReason.TemporarilyClosed, state);
        Assert.True(OrderAcceptance.Decide(state, FulfilmentType.Delivery, Noon.AddTicks(-1)).IsAccepted);
        Assert.True(OrderAcceptance.Decide(state, FulfilmentType.Delivery, Noon.AddHours(1)).IsAccepted);
    }

    [Fact]
    public void OutsideTheHours_Refuses() =>
        Assert.Equal(OrderAcceptanceReason.OutsideOpeningHours, OrderAcceptance.Decide(Open, FulfilmentType.Delivery, Noon.AddHours(10)).Reason);

    [Fact]
    public void APause_LastsUntilItsEnd_OrUntilSomebodyResumes()
    {
        var timed = Open with { Pause = OutletPause.Until(Noon.AddMinutes(30)) };
        var openEnded = Open with { Pause = OutletPause.UntilResumed };

        AssertRefused(OrderAcceptanceReason.OutletPaused, timed);
        Assert.True(OrderAcceptance.Decide(timed, FulfilmentType.Delivery, Noon.AddMinutes(30)).IsAccepted);
        AssertRefused(OrderAcceptanceReason.OutletPaused, openEnded);
        Assert.Equal(OrderAcceptanceReason.OutletPaused, OrderAcceptance.Decide(openEnded, FulfilmentType.Delivery, Noon.AddDays(7)).Reason);
    }

    /// <summary>Starts with every obstacle and removes one after another, so each step shows the next reason in the documented order.</summary>
    [Fact]
    public void WithSeveralObstacles_TheMostLastingOneIsNamed()
    {
        var closedHours = OpeningHours.Create("Asia/Kolkata", [new OpeningPeriod(DayOfWeek.Tuesday, new TimeOnly(10, 0), new TimeOnly(22, 0))]);
        var state = new OutletOperatingState(BusinessStatus.Suspended, OutletStatus.Deactivated, Open.TimeZone, OutletLicence.None, null, closedHours,
            [new TemporaryClosure(Noon, Noon.AddHours(1))], OutletPause.UntilResumed);

        AssertRefused(OrderAcceptanceReason.BusinessSuspended, state);
        AssertRefused(OrderAcceptanceReason.OutletInactive, state = state with { Business = BusinessStatus.Approved });
        AssertRefused(OrderAcceptanceReason.LicenceMissing, state = state with { Outlet = OutletStatus.Active });
        AssertRefused(OrderAcceptanceReason.LicenceExpired, state = state with { Licence = Food.VerifiedUntil("2026-12-20") });
        AssertRefused(OrderAcceptanceReason.OutletNotConfigured, state = state with { Licence = Food.VerifiedUntil("2026-12-21") });
        AssertRefused(OrderAcceptanceReason.FulfilmentNotOffered, state = state with { Services = OutletServices.Create(OutletKind.CloudKitchen, false, true, false) });
        AssertRefused(OrderAcceptanceReason.TemporarilyClosed, state = state with { Services = Open.Services });
        AssertRefused(OrderAcceptanceReason.OutsideOpeningHours, state = state with { Closures = [] });
        AssertRefused(OrderAcceptanceReason.OutletPaused, state = state with { Hours = Hours });
        Assert.True(OrderAcceptance.Decide(state with { Pause = null }, FulfilmentType.Delivery, Noon).IsAccepted);
    }

    [Theory]
    [InlineData(OrderAcceptanceReason.Accepted, "accepted")]
    [InlineData(OrderAcceptanceReason.BusinessNotApproved, "business_not_approved")]
    [InlineData(OrderAcceptanceReason.BusinessSuspended, "business_suspended")]
    [InlineData(OrderAcceptanceReason.OutletInactive, "outlet_inactive")]
    [InlineData(OrderAcceptanceReason.LicenceMissing, "licence_missing")]
    [InlineData(OrderAcceptanceReason.LicenceExpired, "licence_expired")]
    [InlineData(OrderAcceptanceReason.OutletNotConfigured, "outlet_not_configured")]
    [InlineData(OrderAcceptanceReason.FulfilmentNotOffered, "fulfilment_not_offered")]
    [InlineData(OrderAcceptanceReason.TemporarilyClosed, "temporarily_closed")]
    [InlineData(OrderAcceptanceReason.OutsideOpeningHours, "outside_opening_hours")]
    [InlineData(OrderAcceptanceReason.OutletPaused, "outlet_paused")]
    public void TheCodes_AreStable(OrderAcceptanceReason reason, string code) => Assert.Equal(code, OrderAcceptanceCodes.Of(reason));

    [Fact]
    public void EveryReason_HasItsOwnCode()
    {
        var reasons = Enum.GetValues<OrderAcceptanceReason>();

        Assert.Equal(reasons.Length, reasons.Select(OrderAcceptanceCodes.Of).Distinct().Count());
        Assert.DoesNotContain("outlet_not_approved", reasons.Select(OrderAcceptanceCodes.Of));
    }

    [Fact]
    public void AnUnknownFulfilmentType_IsAnError_AlsoForAClosedOutlet() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => OrderAcceptance.Decide(Open with { Business = BusinessStatus.Suspended }, 0, Noon));

    private static void AssertRefused(OrderAcceptanceReason reason, OutletOperatingState state)
    {
        var decision = OrderAcceptance.Decide(state, FulfilmentType.Delivery, Noon);

        Assert.Equal(reason, decision.Reason);
        Assert.False(decision.IsAccepted);
    }
}
