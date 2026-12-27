using Dharma.Restaurant.Domain;

namespace Dharma.Unit.Tests;

public sealed class FoodLicenceTests
{
    private static readonly OpeningPeriod[] Always = [.. Enum.GetValues<DayOfWeek>().Select(day => new OpeningPeriod(day, TimeOnly.MinValue, TimeOnly.MinValue))];

    /// <summary>The last moment of the expiry date and the first of the next day, on the outlet's calendar.</summary>
    [Theory]
    [InlineData("Asia/Kolkata", "2026-12-31", "2026-12-31T18:29:59.9999999Z", "2026-12-31T18:30:00Z")]
    [InlineData("America/New_York", "2026-12-31", "2027-01-01T04:59:59.9999999Z", "2027-01-01T05:00:00Z")]
    [InlineData("Pacific/Auckland", "2026-12-31", "2026-12-31T10:59:59.9999999Z", "2026-12-31T11:00:00Z")]
    [InlineData("UTC", "2026-12-31", "2026-12-31T23:59:59.9999999Z", "2027-01-01T00:00:00Z")]
    // Leap years, the century rule, and ends of months.
    [InlineData("Asia/Kolkata", "2028-02-29", "2028-02-29T18:29:59Z", "2028-02-29T18:30:00Z")]
    [InlineData("Asia/Kolkata", "2028-02-28", "2028-02-28T18:29:59Z", "2028-02-28T18:30:00Z")]
    [InlineData("Asia/Kolkata", "2027-02-28", "2027-02-28T18:29:59Z", "2027-02-28T18:30:00Z")]
    [InlineData("UTC", "2100-02-28", "2100-02-28T23:59:59Z", "2100-03-01T00:00:00Z")]
    [InlineData("Asia/Kolkata", "2027-04-30", "2027-04-30T18:29:59Z", "2027-04-30T18:30:00Z")]
    // The day on which clocks go back has 25 hours, the one on which they go forward 23.
    [InlineData("America/New_York", "2026-11-01", "2026-11-02T04:59:59Z", "2026-11-02T05:00:00Z")]
    [InlineData("America/New_York", "2027-03-14", "2027-03-15T03:59:59Z", "2027-03-15T04:00:00Z")]
    public void ALicence_CountsThroughItsLastLocalDay(string zone, string expiresOn, string lastInstant, string firstInstantAfter)
    {
        var outlet = OpenAllWeek(zone, expiresOn);

        Assert.Equal("accepted", CodeAt(outlet, Food.At(lastInstant)));
        Assert.Equal("licence_expired", CodeAt(outlet, Food.At(firstInstantAfter)));
    }

    [Fact]
    public void TheSameInstant_CanBeTheLastDayInOnePlace_AndTheNextDayInAnother()
    {
        var instant = Food.At("2026-12-31T20:00:00Z");

        Assert.Equal("licence_expired", CodeAt(OpenAllWeek("Asia/Kolkata", "2026-12-31"), instant));
        Assert.Equal("accepted", CodeAt(OpenAllWeek("America/New_York", "2026-12-31"), instant));
        // How the instant is written makes no difference.
        Assert.Equal("licence_expired", CodeAt(OpenAllWeek("Asia/Kolkata", "2026-12-31"), instant.ToOffset(TimeSpan.FromHours(-5))));
    }

    [Fact]
    public void AfterExpiry_TheOutletStaysActive_AndARenewalRestoresOrders_WithoutAnActivation()
    {
        var outlet = OpenAllWeek("Asia/Kolkata", "2026-12-31");
        var newYear = Food.At("2027-01-01T12:00:00+05:30");
        Assert.Equal("licence_expired", CodeAt(outlet, newYear));
        Assert.Equal(OutletStatus.Active, outlet.Outlet);

        var submitted = outlet with { Licence = outlet.Licence.Submit(Food.Admin, Food.Licence("2027-12-31", "20098765432109"), newYear) };
        Assert.Equal("licence_expired", CodeAt(submitted, newYear));

        var renewed = submitted with { Licence = submitted.Licence.Accept(Food.Admin, newYear, outlet.TimeZone) };
        Assert.Equal("accepted", CodeAt(renewed, newYear));
        // The renewal removes only this obstacle.
        Assert.Equal("outlet_paused", CodeAt(renewed with { Pause = OutletPause.UntilResumed }, newYear));
        Assert.Equal("business_suspended", CodeAt(renewed with { Business = BusinessStatus.Suspended }, newYear));
    }

    [Fact]
    public void ARenewal_LeavesTheOldLicenceInForce_UntilItIsAccepted_OrIfItIsRefused()
    {
        var licence = Food.VerifiedUntil("2026-12-31");
        var old = licence.Verified;

        var waiting = licence.Submit(Food.Admin, Food.Licence("2027-12-31", "20098765432109"), Food.Noon);
        var refused = waiting.Refuse(Food.Admin, LicenceRefusalReason.DetailsMismatch, Food.Noon.AddHours(1));
        var again = refused.Submit(Food.Admin, Food.Licence("2027-12-31", "20098765432109"), Food.Noon.AddHours(2));
        var accepted = again.Accept(Food.Admin, Food.Noon.AddHours(3), Food.India);

        Assert.All([waiting, refused, again], step => Assert.Same(old, step.Verified));
        Assert.Equal(("licence_details_mismatch", Food.Noon.AddHours(1)), (refused.LastRefusal!.Code, refused.LastRefusal.RefusedAtUtc));
        Assert.Null(refused.Submitted);
        Assert.Null(again.LastRefusal);
        Assert.Equal((Food.Noon.AddHours(2), Food.Admin.UserId), (again.Submitted!.SubmittedAtUtc, again.Submitted.SubmittedByUserId));
        Assert.Equal(("20098765432109", new DateOnly(2027, 12, 31), Food.Noon.AddHours(3), Food.Admin.UserId),
            (accepted.Verified!.Licence.Number, accepted.Verified.Licence.ExpiresOn, accepted.Verified.VerifiedAtUtc, accepted.Verified.VerifiedByUserId));
        Assert.Null(accepted.Submitted);
    }

    [Fact]
    public void AReview_NeedsASubmission_AndCannotAcceptAnExpiredLicence()
    {
        AssertRefused(OutletLicence.NothingSubmitted, () => OutletLicence.None.Accept(Food.Admin, Food.Noon, Food.India));
        AssertRefused(OutletLicence.NothingSubmitted, () => OutletLicence.None.Refuse(Food.Admin, LicenceRefusalReason.NotFound, Food.Noon));
        AssertRefused(OutletLicence.Expired, () => OutletLicence.None.Submit(Food.Admin, Food.Licence("2026-12-20"), Food.Noon).Accept(Food.Admin, Food.Noon, Food.India));
        Assert.NotNull(OutletLicence.None.Submit(Food.Admin, Food.Licence("2026-12-21"), Food.Noon).Accept(Food.Admin, Food.Noon, Food.India).Verified);
    }

    /// <summary>Submitting is reserved for administrators in this phase, reviewing always.</summary>
    [Theory]
    [InlineData(FoodActor.Owner)]
    [InlineData(FoodActor.Manager)]
    [InlineData(FoodActor.KitchenStaff)]
    [InlineData((FoodActor)0)]
    public void NobodyButAnAdministrator_SubmitsOrReviews(FoodActor actor)
    {
        var by = Food.Admin with { Actor = actor };
        var waiting = OutletLicence.None.Submit(Food.Admin, Food.Licence("2027-12-31"), Food.Noon);

        AssertRefused(OutletLicence.NotAllowed, () => OutletLicence.None.Submit(by, Food.Licence("2027-12-31"), Food.Noon));
        AssertRefused(OutletLicence.NotAllowed, () => waiting.Accept(by, Food.Noon, Food.India));
        AssertRefused(OutletLicence.NotAllowed, () => waiting.Refuse(by, LicenceRefusalReason.NotFound, Food.Noon));
        Assert.False(OutletLicence.MayPerform(FoodActor.Administrator, 0));
    }

    [Theory]
    [InlineData(LicenceRefusalReason.NotFound, "licence_not_found")]
    [InlineData(LicenceRefusalReason.DetailsMismatch, "licence_details_mismatch")]
    [InlineData(LicenceRefusalReason.NotInForce, "licence_not_in_force")]
    [InlineData(LicenceRefusalReason.Expired, "licence_expired")]
    public void RefusalReasons_HaveStableCodes(LicenceRefusalReason reason, string code)
    {
        var waiting = OutletLicence.None.Submit(Food.Admin, Food.Licence("2027-12-31"), Food.Noon);

        Assert.Equal(code, waiting.Refuse(Food.Admin, reason, Food.Noon).LastRefusal!.Code);
        Assert.Throws<ArgumentOutOfRangeException>(() => waiting.Refuse(Food.Admin, 0, Food.Noon));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1001234567890")]
    [InlineData("100123456789012")]
    [InlineData("1001234567890a")]
    [InlineData(" 0012345678901")]
    [InlineData("\u0967\u0966\u0966\u0967\u0968\u0969\u096A\u096B\u096C\u096D\u096E\u096F\u0966\u0967")]
    public void ALicenceNumber_HasExactlyFourteenDigits(string number) =>
        AssertRefused(FssaiLicence.InvalidNumber, () => Food.Licence("2027-12-31", number));

    /// <summary>There is no food order yet. What exists is the decision at acceptance and the permission to go on processing; neither looks at the licence again.</summary>
    [Fact]
    public void AnOrderAcceptedBeforeExpiry_StaysAccepted_AndCanBeProcessed()
    {
        var outlet = OpenAllWeek("Asia/Kolkata", "2026-12-31");
        var accepted = OrderAcceptance.Decide(outlet, FulfilmentType.Delivery, Food.At("2026-12-31T23:55:00+05:30"));

        Assert.Equal("licence_expired", CodeAt(outlet, Food.At("2027-01-01T00:05:00+05:30")));

        Assert.True(accepted.IsAccepted);
        var business = new Guid("22222222-0000-0000-0000-000000000001");
        var cook = FoodMembership.Create(Food.Admin.UserId, business, FoodMemberRole.KitchenStaff, isActive: true, [business]);
        Assert.Equal(FoodAccessResult.Granted, FoodAccess.Check(cook.UserId, [cook], new OutletRef(business, business), FoodCapability.ProcessOrders));
    }

    private static OutletOperatingState OpenAllWeek(string zone, string expiresOn) =>
        Food.Ready with { TimeZone = OutletTimeZone.Find(zone), Licence = Food.VerifiedUntil(expiresOn), Hours = OpeningHours.Create(zone, Always) };

    private static string CodeAt(OutletOperatingState outlet, DateTimeOffset instant) => OrderAcceptance.Decide(outlet, FulfilmentType.Delivery, instant).Code;

    private static void AssertRefused(string code, Action change) => Assert.Equal(code, Assert.Throws<FoodRuleException>(change).Code);
}
