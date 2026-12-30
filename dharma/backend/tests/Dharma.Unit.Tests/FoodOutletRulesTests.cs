using Dharma.Restaurant.Domain;

namespace Dharma.Unit.Tests;

public sealed class FoodOutletRulesTests
{
    // Every combination of kind and services, sixteen in all.
    [Theory]
    [InlineData(OutletKind.Restaurant, false, false, false, OutletServices.NoService)]
    [InlineData(OutletKind.Restaurant, false, false, true, null)]
    [InlineData(OutletKind.Restaurant, false, true, false, null)]
    [InlineData(OutletKind.Restaurant, false, true, true, null)]
    [InlineData(OutletKind.Restaurant, true, false, false, null)]
    [InlineData(OutletKind.Restaurant, true, false, true, null)]
    [InlineData(OutletKind.Restaurant, true, true, false, null)]
    [InlineData(OutletKind.Restaurant, true, true, true, null)]
    [InlineData(OutletKind.CloudKitchen, false, false, false, OutletServices.NoService)]
    [InlineData(OutletKind.CloudKitchen, false, false, true, null)]
    [InlineData(OutletKind.CloudKitchen, false, true, false, null)]
    [InlineData(OutletKind.CloudKitchen, false, true, true, null)]
    [InlineData(OutletKind.CloudKitchen, true, false, false, OutletServices.CloudKitchenDineIn)]
    [InlineData(OutletKind.CloudKitchen, true, false, true, OutletServices.CloudKitchenDineIn)]
    [InlineData(OutletKind.CloudKitchen, true, true, false, OutletServices.CloudKitchenDineIn)]
    [InlineData(OutletKind.CloudKitchen, true, true, true, OutletServices.CloudKitchenDineIn)]
    public void Services_AllowExactlyTheValidCombinations(OutletKind kind, bool dineIn, bool takeaway, bool delivery, string? refusal)
    {
        if (refusal is not null)
        {
            Assert.Equal(refusal, Assert.Throws<FoodRuleException>(() => OutletServices.Create(kind, dineIn, takeaway, delivery)).Code);
            return;
        }

        var services = OutletServices.Create(kind, dineIn, takeaway, delivery);

        Assert.Equal((kind, dineIn, takeaway, delivery), (services.Kind, services.DineIn, services.Takeaway, services.Delivery));
        Assert.Equal(takeaway, services.Offers(FulfilmentType.Takeaway));
        Assert.Equal(delivery, services.Offers(FulfilmentType.Delivery));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void UnknownKindsAndFulfilmentTypes_AreRefused(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => OutletServices.Create((OutletKind)value, false, true, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => OutletServices.Create(OutletKind.Restaurant, true, true, true).Offers((FulfilmentType)value));
    }

    [Fact]
    public void Outlet_AllowsExactlyTheseTransitions()
    {
        var allowed = new Dictionary<(OutletStatus, OutletAction), OutletStatus>
        {
            [(OutletStatus.Draft, OutletAction.Activate)] = OutletStatus.Active,
            [(OutletStatus.Active, OutletAction.Deactivate)] = OutletStatus.Deactivated,
            [(OutletStatus.Deactivated, OutletAction.Activate)] = OutletStatus.Active,
            // Archiving is not a status: it keeps the one it finds.
            [(OutletStatus.Draft, OutletAction.Archive)] = OutletStatus.Draft,
            [(OutletStatus.Deactivated, OutletAction.Archive)] = OutletStatus.Deactivated
        };

        foreach (var status in Enum.GetValues<OutletStatus>().Append((OutletStatus)0))
            foreach (var action in Enum.GetValues<OutletAction>())
                if (allowed.TryGetValue((status, action), out var expected))
                    Assert.Equal(expected, Change(Food.Ready with { Outlet = status }, action, Food.Admin).Outlet);
                else
                    AssertRefused(OutletLifecycle.InvalidTransition, () => Change(Food.Ready with { Outlet = status }, action, Food.Admin));
    }

    [Theory]
    [InlineData(BusinessStatus.PendingApproval, "business_not_approved")]
    [InlineData(BusinessStatus.Rejected, "business_not_approved")]
    [InlineData(BusinessStatus.Suspended, "business_suspended")]
    public void Outlet_CannotBeActivated_WithoutAnApprovedBusiness_ButCanBeDeactivated(BusinessStatus business, string code)
    {
        foreach (var status in new[] { OutletStatus.Draft, OutletStatus.Deactivated })
            AssertRefused(code, () => Change(Food.Ready with { Business = business, Outlet = status }, OutletAction.Activate, Food.Admin));
        Assert.Equal(OutletStatus.Deactivated, Change(Food.Ready with { Business = business }, OutletAction.Deactivate, Food.Admin).Outlet);
    }

    [Theory]
    [InlineData(OutletStatus.Draft)]
    [InlineData(OutletStatus.Deactivated)]
    public void EveryActivation_NeedsLicenceServicesAndHours(OutletStatus status)
    {
        var outlet = Food.Ready with { Outlet = status };

        AssertRefused("licence_missing", () => Activate(outlet with { Licence = OutletLicence.None }));
        AssertRefused("licence_missing", () => Activate(outlet with { Licence = OutletLicence.None.Submit(Food.Admin, Food.Licence("2030-01-01"), Food.Noon) }));
        AssertRefused("outlet_not_configured", () => Activate(outlet with { Services = null }));
        AssertRefused("outlet_not_configured", () => Activate(outlet with { Hours = null }));
        AssertRefused("outlet_not_configured", () => Activate(outlet with { Hours = OpeningHours.Create("Asia/Kolkata", []) }));
        AssertRefused("licence_expired", () => OutletLifecycle.Activate(outlet with { Licence = Food.VerifiedUntil("2026-12-21") }, Food.Admin, Food.Noon.AddDays(1)));
        Assert.Equal(OutletStatus.Active, Activate(outlet with { Licence = Food.VerifiedUntil("2026-12-21") }).Outlet);

        static OutletOperatingState Activate(OutletOperatingState state) => OutletLifecycle.Activate(state, Food.Admin, Food.Noon);
    }

    [Fact]
    public void AnOutlet_KeepsTheRestOfItsState_AndTheOldValueStays()
    {
        var deactivated = OutletLifecycle.Deactivate(Food.Ready, Food.Admin);

        Assert.Equal(Food.Ready with { Outlet = OutletStatus.Deactivated }, deactivated);
        Assert.Equal(OutletStatus.Active, Food.Ready.Outlet);
    }

    [Fact]
    public void AnOutletWithOpenOrders_CannotBeArchived()
    {
        var closed = Food.Ready with { Outlet = OutletStatus.Deactivated };
        AssertRefused(OutletLifecycle.HasOpenOrders, () => OutletLifecycle.Archive(closed, Food.Admin, ArchiveReason.BusinessClosed, null, Food.Noon, 1));
        // An active one is refused for its status first.
        AssertRefused(OutletLifecycle.InvalidTransition, () => OutletLifecycle.Archive(Food.Ready, Food.Admin, ArchiveReason.BusinessClosed, null, Food.Noon, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => OutletLifecycle.Archive(closed, Food.Admin, ArchiveReason.BusinessClosed, null, Food.Noon, -1));
        Assert.NotNull(OutletLifecycle.Archive(closed, Food.Admin, ArchiveReason.BusinessClosed, null, Food.Noon, 0).Archived);
    }

    /// <summary>An order that waits for its payment counts as well. A new state must be sorted in here deliberately.</summary>
    [Fact]
    public void AnOrderIsOpen_UntilItHasEnded() =>
        Assert.Equal([.. FoodOrderLifecycle.Open.Append(FoodOrderStatus.PendingPayment).Order()], FoodOrderLifecycle.NotOver.Order());

    [Fact]
    public void AnArchivedOutlet_CannotBeChangedAnyMore()
    {
        var archived = OutletLifecycle.Archive(Food.Ready with { Outlet = OutletStatus.Deactivated }, Food.Admin, ArchiveReason.Other, " moved ", Food.Noon, 0);

        Assert.Equal(("other", "moved", Food.Admin.UserId, Food.Noon), (archived.Archived!.Code, archived.Archived.Note, archived.Archived.ArchivedByUserId, archived.Archived.ArchivedAtUtc));
        foreach (var action in Enum.GetValues<OutletAction>()) AssertRefused(OutletLifecycle.AlreadyArchived, () => Change(archived, action, Food.Admin));
        AssertRefused(InternalNote.Required, () => OutletLifecycle.Archive(Food.Ready with { Outlet = OutletStatus.Draft }, Food.Admin, ArchiveReason.Other, " ", Food.Noon, 0));
    }

    [Theory]
    [InlineData(FoodActor.Owner)]
    [InlineData(FoodActor.Manager)]
    [InlineData(FoodActor.KitchenStaff)]
    [InlineData((FoodActor)0)]
    public void OnlyAdministrators_ChangeAnOutletsStatus(FoodActor actor)
    {
        // The transitions themselves are valid, so only the actor can be the reason.
        var by = Food.Admin with { Actor = actor };
        AssertRefused(OutletLifecycle.NotAllowed, () => Change(Food.Ready with { Outlet = OutletStatus.Draft }, OutletAction.Activate, by));
        AssertRefused(OutletLifecycle.NotAllowed, () => Change(Food.Ready with { Outlet = OutletStatus.Draft }, OutletAction.Archive, by));
        AssertRefused(OutletLifecycle.NotAllowed, () => Change(Food.Ready, OutletAction.Deactivate, by));
        Assert.False(OutletLifecycle.MayPerform(FoodActor.Administrator, 0));
    }

    private static OutletOperatingState Change(OutletOperatingState state, OutletAction action, ActingUser by) => action switch
    {
        OutletAction.Activate => OutletLifecycle.Activate(state, by, Food.Noon),
        OutletAction.Deactivate => OutletLifecycle.Deactivate(state, by),
        OutletAction.Archive => OutletLifecycle.Archive(state, by, ArchiveReason.BusinessClosed, null, Food.Noon, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    private static void AssertRefused(string code, Action change) => Assert.Equal(code, Assert.Throws<FoodRuleException>(change).Code);
}
