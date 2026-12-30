using Dharma.Restaurant.Domain;

namespace Dharma.Unit.Tests;

public sealed class FoodAccessTests
{
    private static readonly Guid User = new("11111111-0000-0000-0000-000000000001");
    private static readonly Guid OtherUser = new("11111111-0000-0000-0000-000000000002");
    private static readonly Guid Business = new("22222222-0000-0000-0000-000000000001");
    private static readonly Guid OtherBusiness = new("22222222-0000-0000-0000-000000000002");
    private static readonly OutletRef Outlet = new(Business, new Guid("33333333-0000-0000-0000-000000000001"));
    private static readonly OutletRef SecondOutlet = new(Business, new Guid("33333333-0000-0000-0000-000000000002"));
    private static readonly OutletRef ForeignOutlet = new(OtherBusiness, new Guid("33333333-0000-0000-0000-000000000003"));

    public static TheoryData<FoodCapability, bool, bool, bool> Matrix => new()
    {
        // capability, owner, manager, kitchen staff
        { FoodCapability.ViewOutlet, true, true, true },
        { FoodCapability.ManageOutletSettings, true, true, false },
        { FoodCapability.ViewMenu, true, true, true },
        { FoodCapability.ManageMenu, true, true, false },
        { FoodCapability.ManageAvailability, true, true, true },
        { FoodCapability.PauseOutlet, true, true, true },
        { FoodCapability.ViewOrders, true, true, true },
        { FoodCapability.PrepareOrders, true, true, true },
        { FoodCapability.CancelOrders, true, true, false },
        { FoodCapability.DecideOrders, true, true, false },
        { FoodCapability.HandOverOrders, true, true, false },
        { FoodCapability.ViewOrderCustomers, true, true, false }
    };

    [Theory]
    [MemberData(nameof(Matrix))]
    public void EachRole_HasExactlyItsCapabilities(FoodCapability capability, bool owner, bool manager, bool kitchenStaff)
    {
        Assert.Equal(Expected(owner), FoodAccess.Check(User, [Member(FoodMemberRole.Owner)], Outlet, capability));
        Assert.Equal(Expected(manager), FoodAccess.Check(User, [Member(FoodMemberRole.Manager, Outlet)], Outlet, capability));
        Assert.Equal(Expected(kitchenStaff), FoodAccess.Check(User, [Member(FoodMemberRole.KitchenStaff, Outlet)], Outlet, capability));

        static FoodAccessResult Expected(bool allowed) => allowed ? FoodAccessResult.Granted : FoodAccessResult.PermissionDenied;
    }

    [Fact]
    public void TheMatrix_CoversEveryCapability() => 
        Assert.Equal(Enum.GetValues<FoodCapability>().Cast<object>(), Matrix.Select(row => row[0]));

    [Fact]
    public void UnknownRolesAndCapabilities_AreDenied()
    {
        Assert.False(FoodRolePermissions.Allows(0, FoodCapability.ViewOutlet));
        foreach (var role in Enum.GetValues<FoodMemberRole>()) Assert.False(FoodRolePermissions.Allows(role, 0));
    }

    [Theory]
    [InlineData(FoodMemberRole.Owner)]
    [InlineData(FoodMemberRole.Manager)]
    [InlineData(FoodMemberRole.KitchenStaff)]
    public void AnInactiveMembership_GivesNothing(FoodMemberRole role)
    {
        Guid[] outlets = role == FoodMemberRole.Owner ? [] : [Outlet.OutletId];
        var membership = FoodMembership.Create(User, Business, role, isActive: false, outlets);

        foreach (var capability in Enum.GetValues<FoodCapability>()) AssertNotReachable([membership], Outlet, capability);
    }

    [Theory]
    [InlineData(FoodMemberRole.Manager)]
    [InlineData(FoodMemberRole.KitchenStaff)]
    public void ManagersAndKitchenStaff_ReachOnlyTheirOutlets(FoodMemberRole role)
    {
        Assert.Equal(FoodAccessResult.Granted, FoodAccess.Check(User, [Member(role, Outlet)], Outlet, FoodCapability.ViewOutlet));
        AssertNotReachable([Member(role, Outlet)], SecondOutlet);
        AssertNotReachable([Member(role)], Outlet);
    }

    [Fact]
    public void AnOwner_ReachesEveryOutletOfTheBusiness_ButNoOther()
    {
        var owner = Member(FoodMemberRole.Owner);

        Assert.Equal(FoodAccessResult.Granted, FoodAccess.Check(User, [owner], Outlet, FoodCapability.ManageMenu));
        Assert.Equal(FoodAccessResult.Granted, FoodAccess.Check(User, [owner], SecondOutlet, FoodCapability.ManageMenu));
        AssertNotReachable([owner], ForeignOutlet);
    }

    [Fact]
    public void AnOutletIdFromAnotherBusiness_GivesNoAccess_EvenIfTheMembershipNamesIt() =>
        AssertNotReachable([Member(FoodMemberRole.Manager, ForeignOutlet)], ForeignOutlet);

    [Fact]
    public void AMembershipOfAnotherUser_GivesNothing() =>
        AssertNotReachable([FoodMembership.Create(OtherUser, Business, FoodMemberRole.Owner, isActive: true)], Outlet);

    [Fact]
    public void RolesInDifferentBusinesses_DoNotMix()
    {
        FoodMembership[] memberships = [FoodMembership.Create(User, OtherBusiness, FoodMemberRole.Owner, isActive: true), Member(FoodMemberRole.KitchenStaff, Outlet)];

        Assert.Equal(FoodAccessResult.PermissionDenied, FoodAccess.Check(User, memberships, Outlet, FoodCapability.ManageMenu));
        Assert.Equal(FoodAccessResult.Granted, FoodAccess.Check(User, memberships, ForeignOutlet, FoodCapability.ManageMenu));
    }

    [Fact]
    public void WithoutMembershipsOrIds_NothingIsReachable()
    {
        AssertNotReachable([], Outlet);
        AssertNotReachable([Member(FoodMemberRole.Owner)], new OutletRef(Business, Guid.Empty));
        AssertNotReachable([Member(FoodMemberRole.Owner)], default);
        Assert.Equal(FoodAccessResult.OutletNotReachable, FoodAccess.Check(Guid.Empty, [Member(FoodMemberRole.Owner)], Outlet, FoodCapability.ViewOutlet));
    }

    [Fact]
    public void InvalidMemberships_CannotBeCreated()
    {
        Assert.Equal(FoodMembership.OwnerWithOutlets, Assert.Throws<FoodRuleException>(() => Member(FoodMemberRole.Owner, Outlet)).Code);
        Assert.Throws<ArgumentOutOfRangeException>(() => Member(0));
        Assert.Throws<ArgumentException>(() => FoodMembership.Create(Guid.Empty, Business, FoodMemberRole.Owner, true));
        Assert.Throws<ArgumentException>(() => FoodMembership.Create(User, Guid.Empty, FoodMemberRole.Owner, true));
        Assert.Throws<ArgumentException>(() => FoodMembership.Create(User, Business, FoodMemberRole.Manager, true, [Guid.Empty]));
    }

    private static FoodMembership Member(FoodMemberRole role, params OutletRef[] outlets) =>
        FoodMembership.Create(User, Business, role, isActive: true, outlets.Select(outlet => outlet.OutletId));

    private static void AssertNotReachable(FoodMembership[] memberships, OutletRef outlet, FoodCapability capability = FoodCapability.ViewOutlet) =>
        Assert.Equal(FoodAccessResult.OutletNotReachable, FoodAccess.Check(User, memberships, outlet, capability));
}
