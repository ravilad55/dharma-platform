using Dharma.Restaurant.Domain;

namespace Dharma.Unit.Tests;

public sealed class FoodOwnershipTests
{
    private static readonly Guid Business = new("22222222-0000-0000-0000-000000000001");
    private static readonly Guid Second = new("22222222-0000-0000-0000-000000000002");
    private static readonly Guid Third = new("22222222-0000-0000-0000-000000000003");
    private static readonly Guid Ann = new("11111111-0000-0000-0000-000000000001");
    private static readonly Guid Ben = new("11111111-0000-0000-0000-000000000002");
    private static readonly Guid Cook = new("11111111-0000-0000-0000-000000000003");

    [Fact]
    public void AReachableOwner_NeedsRoleMembershipAndAccount()
    {
        Assert.True(FoodOwnership.HasReachableOwner(Business, [Member(Ann)]));
        Assert.False(FoodOwnership.HasReachableOwner(Business, []));
        Assert.False(FoodOwnership.HasReachableOwner(Business, [Member(Ann, active: false)]));
        Assert.False(FoodOwnership.HasReachableOwner(Business, [Member(Ann, account: false)]));
        Assert.False(FoodOwnership.HasReachableOwner(Business, [Member(Ann, FoodMemberRole.Manager)]));
        Assert.False(FoodOwnership.HasReachableOwner(Business, [Member(Ann, business: Second)]));
        Assert.Throws<ArgumentNullException>(() => new FoodMember(null!, AccountIsActive: true));
    }

    [Fact]
    public void TheLastOwner_CannotBeRevokedDemotedOrReplacedByAnUnreachableOne()
    {
        FoodMember[] before = [Member(Ann), Member(Cook, FoodMemberRole.KitchenStaff)];

        AssertLastOwner(before, [Member(Ann, active: false), before[1]]);
        AssertLastOwner(before, [Member(Ann, FoodMemberRole.Manager), before[1]]);
        AssertLastOwner(before, [before[1]]);
        AssertLastOwner(before, [Member(Ann, active: false), Member(Ben, account: false)]);
        AssertLastOwner([Member(Ann), Member(Ben, account: false)], [Member(Ann, active: false), Member(Ben, account: false)]);
    }

    [Fact]
    public void ATransfer_OrTheRemovalOfOneOfTwoOwners_IsAllowed()
    {
        FoodOwnership.RequireOwner(Business, [Member(Ann)], [Member(Ann, FoodMemberRole.Manager), Member(Ben)]);
        FoodOwnership.RequireOwner(Business, [Member(Ann), Member(Ben)], [Member(Ann, active: false), Member(Ben)]);
    }

    [Theory]
    [InlineData(FoodActor.Administrator, true)]
    [InlineData(FoodActor.Owner, false)]
    [InlineData(FoodActor.Manager, false)]
    [InlineData(FoodActor.KitchenStaff, false)]
    public void OwnerAlerts_AreForAdministratorsOnly(FoodActor actor, bool sees) => Assert.Equal(sees, OwnerAlert.MaySee(actor));

    [Fact]
    public void DeactivatingTheLastOwnersAccount_IsNeverRefused_KeepsTheMembership_AndRaisesAnAlert()
    {
        FoodMember[] members = [Member(Ann), Member(Cook, FoodMemberRole.KitchenStaff)];

        var alerts = FoodOwnership.LeftWithoutOwner(Ann, members);

        Assert.Equal([new OwnerAlert(Business)], alerts);
        Assert.Equal("business_without_owner", OwnerAlert.Code);
        Assert.Equal((FoodMemberRole.Owner, true), (members[0].Membership.Role, members[0].Membership.IsActive));
    }

    [Fact]
    public void AnAlert_IsRaisedOnlyForBusinessesThatLoseTheirLastReachableOwner()
    {
        FoodMember[] members =
        [
            Member(Ann), Member(Ben),
            Member(Ann, business: Second), Member(Ben, business: Second, account: false),
            Member(Ann, FoodMemberRole.Manager, Third), Member(Ben, business: Third)
        ];

        Assert.Equal([new OwnerAlert(Second)], FoodOwnership.LeftWithoutOwner(Ann, members));
        Assert.Empty(FoodOwnership.LeftWithoutOwner(Cook, members));
        // Already deactivated: the alert exists, a repeated deactivation adds none.
        Assert.Empty(FoodOwnership.LeftWithoutOwner(Ann, [Member(Ann, account: false)]));
    }

    /// <summary>The exception is no way around the rule: the unreachable owner still cannot be removed before there is a new one.</summary>
    [Fact]
    public void WithoutAReachableOwner_TheBusinessCanBeRepaired_ButLosesNoFurtherOwner()
    {
        FoodMember[] stranded = [Member(Ann, account: false), Member(Cook, FoodMemberRole.KitchenStaff)];

        AssertLastOwner(stranded, [Member(Ann, active: false, account: false), stranded[1]]);
        FoodOwnership.RequireOwner(Business, stranded, [stranded[0]]);
        FoodOwnership.RequireOwner(Business, stranded, [.. stranded, Member(Ben)]);
        FoodOwnership.RequireOwner(Business, [.. stranded, Member(Ben)], [Member(Ann, active: false, account: false), stranded[1], Member(Ben)]);
    }

    [Fact]
    public void Administrators_FindEveryBusinessThatNeedsAnOwner()
    {
        var covered = Approved(Business);
        var stranded = Approved(Second);
        var suspended = Approved(Third).Suspend(Food.Admin);
        var empty = FoodBusiness.Apply(new Guid("22222222-0000-0000-0000-000000000004"));
        var rejected = FoodBusiness.Apply(new Guid("22222222-0000-0000-0000-000000000005")).Reject(Food.Admin, RejectionReason.NotEligible, null, Food.Noon);
        var archived = Approved(new Guid("22222222-0000-0000-0000-000000000006")).Suspend(Food.Admin).Archive(Food.Admin, ArchiveReason.BusinessClosed, null, Food.Noon, 0, 0);
        FoodMember[] members = [Member(Ann), Member(Ben, business: Second, account: false), Member(Ben, business: Third, active: false)];

        var alerts = FoodOwnership.NeedingAnOwner([covered, stranded, suspended, empty, rejected, archived], members);

        Assert.Equal([Second, Third, empty.Id], alerts.Select(alert => alert.BusinessId));
        // It disappears by itself once there is an owner again.
        Assert.DoesNotContain(new OwnerAlert(Second), FoodOwnership.NeedingAnOwner([stranded], [.. members, Member(Ann, business: Second)]));
    }

    private static FoodBusiness Approved(Guid id) => FoodBusiness.Apply(id).Approve(Food.Admin, hasReachableOwner: true);

    private static FoodMember Member(Guid user, FoodMemberRole role = FoodMemberRole.Owner, Guid? business = null, bool active = true, bool account = true) =>
        new(FoodMembership.Create(user, business ?? Business, role, active), account);

    private static void AssertLastOwner(FoodMember[] before, FoodMember[] after) =>
        Assert.Equal(FoodOwnership.LastOwner, Assert.Throws<FoodRuleException>(() => FoodOwnership.RequireOwner(Business, before, after)).Code);
}
