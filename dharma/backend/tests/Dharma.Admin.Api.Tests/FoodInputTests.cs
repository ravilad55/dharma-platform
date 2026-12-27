using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;

namespace Dharma.Admin.Api.Tests;

/// <summary>What people type for a food business, the ETags, and the status of each refusal. Without a database.</summary>
public sealed class FoodInputTests
{
    private static readonly FoodBusinessProfile Profile = new("+912012345678");
    private static readonly FoodOutletProfile Outlet = new("Kothrud", "+912012345678", "1 Temple Road", "Pune", "MH", "411038", "IN");

    [Fact]
    public void TextIsTrimmed_AndAnEmptyOptionalValueIsNull()
    {
        Assert.Equal(new FoodBusinessProfile("+912012345678", "a@example.com", "27ABCDE1234F1Z5"), FoodInput.Clean(new FoodBusinessProfile(" +91 2012-345678 ", " a@example.com ", " 27abcde1234f1z5 ")));
        Assert.Equal(Profile, FoodInput.Clean(Profile with { ContactEmail = " ", Gstin = "" }));
        var cleaned = FoodInput.Clean(Outlet with { Country = "in", Latitude = 18.50735149m, Longitude = -73.8076505m });
        Assert.Equal(("IN", 18.507351m, -73.807650m), (cleaned.Country, cleaned.Latitude, cleaned.Longitude));
    }

    [Theory]
    [InlineData("2012345678", null, null)]
    [InlineData("+91201234\n5678", null, null)]
    [InlineData("+9120123", null, null)]
    [InlineData("+912012345678", "not an address", null)]
    [InlineData("+912012345678", "Name <a@example.com>", null)]
    [InlineData("+912012345678", null, "27ABCDE1234F1Z")]
    [InlineData("+912012345678", null, "27ABCDE1234F1Z-")]
    public void AWrongProfile_IsRefused(string phone, string? email, string? gstin) => Refused(() => FoodInput.Clean(new FoodBusinessProfile(phone, email, gstin)));

    [Fact]
    public void AWrongOutlet_IsRefused()
    {
        foreach (var wrong in new[]
                 {
                     Outlet with { Name = " " }, Outlet with { Name = new string('x', 201) }, Outlet with { City = "Pu\0ne" }, Outlet with { Country = "IND" }, Outlet with { Country = "1N" },
                     Outlet with { Latitude = 18 }, Outlet with { Longitude = 73 }, Outlet with { Latitude = 90.1m, Longitude = 0 }, Outlet with { Latitude = 0, Longitude = -180.1m }
                 })
            Refused(() => FoodInput.Clean(wrong));
        Assert.Equal(200, FoodInput.Clean(Outlet with { Name = new string('x', 200) }).Name.Length);
    }

    [Fact]
    public void AnETag_IsAcceptedOnlyForItsOwnKind()
    {
        Assert.Equal(17, FoodETag.Require(FoodETag.Outlet(17), 'o'));
        Assert.Equal(17, FoodETag.Require("\"o1-17\"", 'o'));
        Assert.Equal(5, new[] { FoodETag.Organization(1), FoodETag.Business(1), FoodETag.Member(1), FoodETag.Outlet(1), FoodETag.Pause(1) }.Distinct().Count());
        foreach (var missing in new[] { null, "", " " }) Assert.Equal(428, Assert.Throws<FoodException>(() => FoodETag.Require(missing, 'o')).Status);
        foreach (var wrong in new[] { "p1-17", "o1-0", "o1--1", "o1-", "17", "*", "o1-99999999999999999999", "O1-17", "o2-17" })
            Assert.Equal(("if_match_invalid", 400), Of(Assert.Throws<FoodException>(() => FoodETag.Require(wrong, 'o'))));
        Assert.Equal(("version_mismatch", 412), Of(Assert.Throws<FoodException>(() => FoodETag.RequireCurrent(1, 2))));
        FoodETag.RequireCurrent(2, 2);
    }

    [Theory]
    [InlineData(FssaiLicence.InvalidNumber, 400, false)]
    [InlineData(InternalNote.Required, 400, false)]
    [InlineData(OpeningHours.OverlappingPeriods, 400, false)]
    [InlineData(FoodBusiness.NotAllowed, 403, true)]
    [InlineData(OutletLicence.NotAllowed, 403, true)]
    [InlineData(FoodOwnership.LastOwner, 409, true)]
    [InlineData(FoodBusiness.AlreadyArchived, 409, true)]
    public void ARefusalOfTheDomain_KeepsItsCode(string code, int status, bool audited)
    {
        var refusal = FoodException.From(new FoodRuleException(code, "text"));
        Assert.Equal((code, status, audited), (refusal.Code, refusal.Status, refusal.Audited));
    }

    private static (string, int) Of(FoodException refusal) => (refusal.Code, refusal.Status);

    private static void Refused(Action action)
    {
        var refusal = Assert.Throws<FoodException>(action);
        Assert.Equal(("food_request_invalid", 400, false), (refusal.Code, refusal.Status, refusal.Audited));
    }
}
