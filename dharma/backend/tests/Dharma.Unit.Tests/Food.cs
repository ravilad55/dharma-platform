using System.Globalization;
using Dharma.Restaurant.Domain;

namespace Dharma.Unit.Tests;

/// <summary>Fixed values for the tests of the food domain. No test reads a clock.</summary>
internal static class Food
{
    public static readonly ActingUser Admin = new(FoodActor.Administrator, new Guid("aaaaaaaa-0000-0000-0000-000000000001"));

    /// <summary>Monday, 21 December 2026, 12:00 in India.</summary>
    public static readonly DateTimeOffset Noon = new(2026, 12, 21, 6, 30, 0, TimeSpan.Zero);

    public static readonly OutletTimeZone India = OutletTimeZone.Find("Asia/Kolkata");

    /// <summary>An outlet that takes takeaway and delivery orders at <see cref="Noon"/>.</summary>
    public static readonly OutletOperatingState Ready = new(
        BusinessStatus.Approved, OutletStatus.Active, India, VerifiedUntil("2027-12-31"),
        OutletServices.Create(OutletKind.Restaurant, true, true, true),
        OpeningHours.Create("Asia/Kolkata", [new OpeningPeriod(DayOfWeek.Monday, new TimeOnly(10, 0), new TimeOnly(22, 0))]), [], null);

    public static DateTimeOffset At(string instant) => DateTimeOffset.Parse(instant, CultureInfo.InvariantCulture);

    public static FssaiLicence Licence(string expiresOn, string number = "10012345678901") =>
        new(number, DateOnly.ParseExact(expiresOn, "yyyy-MM-dd", CultureInfo.InvariantCulture));

    /// <summary>Verified on 1 January 2020, so that every later expiry date can be used.</summary>
    public static OutletLicence VerifiedUntil(string expiresOn)
    {
        var verifiedAt = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        return OutletLicence.None.Submit(Admin, Licence(expiresOn), verifiedAt).Accept(Admin, verifiedAt, India);
    }
}
