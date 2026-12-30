using Dharma.Restaurant.Domain;

namespace Dharma.Unit.Tests;

public sealed class FoodBusinessTests
{
    private static readonly Guid Id = new("22222222-0000-0000-0000-000000000001");
    private static readonly Guid NewId = new("22222222-0000-0000-0000-000000000002");
    private static readonly DateTimeOffset Later = Food.Noon.AddDays(30);

    [Fact]
    public void ExactlyTheseTransitions_AreAllowed()
    {
        var allowed = new Dictionary<(BusinessStatus, BusinessAction), BusinessStatus>
        {
            [(BusinessStatus.PendingApproval, BusinessAction.Approve)] = BusinessStatus.Approved,
            [(BusinessStatus.PendingApproval, BusinessAction.Reject)] = BusinessStatus.Rejected,
            [(BusinessStatus.Approved, BusinessAction.Suspend)] = BusinessStatus.Suspended,
            [(BusinessStatus.Suspended, BusinessAction.Reinstate)] = BusinessStatus.Approved,
            // Archiving is not a status: it keeps the one it finds.
            [(BusinessStatus.PendingApproval, BusinessAction.Archive)] = BusinessStatus.PendingApproval,
            [(BusinessStatus.Suspended, BusinessAction.Archive)] = BusinessStatus.Suspended,
            [(BusinessStatus.Rejected, BusinessAction.Archive)] = BusinessStatus.Rejected
        };

        foreach (var status in Enum.GetValues<BusinessStatus>())
            foreach (var action in Enum.GetValues<BusinessAction>())
                if (allowed.TryGetValue((status, action), out var expected))
                    Assert.Equal(expected, Perform(In(status), action, Food.Admin).Status);
                else
                    AssertRefused(FoodBusiness.InvalidTransition, () => Perform(In(status), action, Food.Admin));
    }

    [Theory]
    [InlineData(FoodActor.Owner)]
    [InlineData(FoodActor.Manager)]
    [InlineData(FoodActor.KitchenStaff)]
    [InlineData((FoodActor)0)]
    public void OnlyAdministrators_Decide(FoodActor actor)
    {
        // Every status and action, so that a valid transition is never the reason for the refusal.
        foreach (var status in Enum.GetValues<BusinessStatus>())
            foreach (var action in Enum.GetValues<BusinessAction>())
                AssertRefused(FoodBusiness.NotAllowed, () => Perform(In(status), action, Food.Admin with { Actor = actor }));
        Assert.False(FoodBusiness.MayPerform(FoodActor.Administrator, 0));
    }

    [Fact]
    public void ADecision_NeedsAPerson() =>
        Assert.Throws<InvalidOperationException>(() => In(BusinessStatus.Approved).Suspend(new ActingUser(FoodActor.Administrator, Guid.Empty)));

    [Fact]
    public void Approval_NeedsAnOwnerWhoCanSignIn() =>
        AssertRefused(FoodBusiness.OwnerRequired, () => In(BusinessStatus.PendingApproval).Approve(Food.Admin, hasReachableOwner: false));

    [Fact]
    public void ARejection_RecordsReasonNotePersonAndTime()
    {
        var pending = In(BusinessStatus.PendingApproval);

        var rejected = pending.Reject(Food.Admin, RejectionReason.LicenceInvalid, "  number unknown ", Food.At("2026-12-21T12:00:00+05:30"));

        Assert.Equal(("licence_invalid", "number unknown", Food.Admin.UserId, Food.Noon),
            (rejected.Rejection!.Code, rejected.Rejection.Note, rejected.Rejection.RejectedByUserId, rejected.Rejection.RejectedAtUtc));
        Assert.Equal(TimeSpan.Zero, rejected.Rejection.RejectedAtUtc.Offset);
        Assert.Null(rejected.Archived);
        Assert.Equal((BusinessStatus.PendingApproval, null), (pending.Status, pending.Rejection));
    }

    [Fact]
    public void Archiving_KeepsTheRejection()
    {
        var rejected = In(BusinessStatus.Rejected);

        var archived = rejected.Archive(Food.Admin with { UserId = NewId }, ArchiveReason.Rejected, null, Later, 0, 0);

        Assert.Equal(BusinessStatus.Rejected, archived.Status);
        Assert.Same(rejected.Rejection, archived.Rejection);
        Assert.Equal(("rejected", NewId, Later), (archived.Archived!.Code, archived.Archived.ArchivedByUserId, archived.Archived.ArchivedAtUtc));
        Assert.NotEqual(archived.Rejection!.RejectedByUserId, archived.Archived.ArchivedByUserId);
    }

    [Theory]
    [InlineData(BusinessStatus.PendingApproval)]
    [InlineData(BusinessStatus.Suspended)]
    [InlineData(BusinessStatus.Rejected)]
    public void AnArchive_IsFinal(BusinessStatus status)
    {
        var archived = Perform(In(status), BusinessAction.Archive, Food.Admin);

        foreach (var action in Enum.GetValues<BusinessAction>()) AssertRefused(FoodBusiness.AlreadyArchived, () => Perform(archived, action, Food.Admin));
    }

    [Theory]
    [InlineData(ArchiveReason.Withdrawn, BusinessStatus.PendingApproval)]
    [InlineData(ArchiveReason.Rejected, BusinessStatus.Rejected)]
    public void WithdrawnAndRejected_MustAgreeWithTheStatus(ArchiveReason reason, BusinessStatus only)
    {
        foreach (var status in new[] { BusinessStatus.PendingApproval, BusinessStatus.Suspended, BusinessStatus.Rejected })
            if (status == only) Assert.NotNull(In(status).Archive(Food.Admin, reason, null, Later, 0, 0).Archived);
            else AssertRefused(FoodBusiness.ArchiveReasonMismatch, () => In(status).Archive(Food.Admin, reason, null, Later, 0, 0));
    }

    [Fact]
    public void ABusinessWithOutlets_CannotBeArchived()
    {
        AssertRefused(FoodBusiness.HasOutlets, () => In(BusinessStatus.Suspended).Archive(Food.Admin, ArchiveReason.BusinessClosed, null, Later, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => In(BusinessStatus.Suspended).Archive(Food.Admin, ArchiveReason.BusinessClosed, null, Later, -1, 0));
    }

    /// <summary>Its outlets can be archived already and still have an order, if that happened before this rule.</summary>
    [Fact]
    public void ABusinessWithOpenOrders_CannotBeArchived()
    {
        var suspended = In(BusinessStatus.Suspended);
        AssertRefused(FoodBusiness.HasOpenOrders, () => suspended.Archive(Food.Admin, ArchiveReason.BusinessClosed, null, Later, 0, 1));
        AssertRefused(FoodBusiness.HasOutlets, () => suspended.Archive(Food.Admin, ArchiveReason.BusinessClosed, null, Later, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => suspended.Archive(Food.Admin, ArchiveReason.BusinessClosed, null, Later, 0, -1));
        Assert.Null(suspended.Archived);
        Assert.NotNull(suspended.Archive(Food.Admin, ArchiveReason.BusinessClosed, null, Later, 0, 0).Archived);
    }

    [Fact]
    public void ANewApplication_RefersToTheRejectedOne_AndLeavesItAsItIs()
    {
        var rejected = In(BusinessStatus.Rejected);
        var before = rejected with { };

        var again = FoodBusiness.ApplyAgain(NewId, rejected);
        var approved = again.Approve(Food.Admin, hasReachableOwner: true);

        Assert.Equal((NewId, (Guid?)Id, BusinessStatus.PendingApproval), (again.Id, again.PreviousApplicationId, again.Status));
        Assert.Null(again.Rejection);
        Assert.Equal((Guid?)Id, approved.PreviousApplicationId);
        Assert.Equal(before, rejected);
        Assert.Equal((Id, BusinessStatus.Rejected), (rejected.Id, rejected.Status));
        Assert.Null(In(BusinessStatus.PendingApproval).PreviousApplicationId);
    }

    [Fact]
    public void ANewApplication_CanFollowAnArchivedRejection_AndAnotherRejection()
    {
        var archived = Perform(In(BusinessStatus.Rejected), BusinessAction.Archive, Food.Admin);
        var second = FoodBusiness.ApplyAgain(NewId, archived).Reject(Food.Admin, RejectionReason.NotEligible, null, Later);

        var third = FoodBusiness.ApplyAgain(Guid.Parse("22222222-0000-0000-0000-000000000003"), second);

        Assert.Equal(((Guid?)NewId, (Guid?)Id), (third.PreviousApplicationId, second.PreviousApplicationId));
        Assert.Equal((RejectionReason.NotVegetarian, RejectionReason.NotEligible), (archived.Rejection!.Reason, second.Rejection!.Reason));
    }

    [Fact]
    public void ANewApplication_NeedsARejectedOne_AndItsOwnId()
    {
        foreach (var status in new[] { BusinessStatus.PendingApproval, BusinessStatus.Approved, BusinessStatus.Suspended })
            AssertRefused(FoodBusiness.PreviousNotRejected, () => FoodBusiness.ApplyAgain(NewId, In(status)));
        Assert.Throws<ArgumentException>(() => FoodBusiness.ApplyAgain(Id, In(BusinessStatus.Rejected)));
        Assert.Throws<ArgumentException>(() => FoodBusiness.Apply(Guid.Empty));
    }

    [Theory]
    [InlineData(RejectionReason.NotVegetarian, "not_vegetarian")]
    [InlineData(RejectionReason.LicenceInvalid, "licence_invalid")]
    [InlineData(RejectionReason.DocumentsIncomplete, "documents_incomplete")]
    [InlineData(RejectionReason.DuplicateApplication, "duplicate_application")]
    [InlineData(RejectionReason.NotEligible, "not_eligible")]
    [InlineData(RejectionReason.Other, "other")]
    public void RejectionReasons_HaveStableCodes_AndOnlyOtherNeedsANote(RejectionReason reason, string code)
    {
        Assert.Equal(code, DecisionCodes.Of(reason));
        AssertNoteRule(reason == RejectionReason.Other, note => In(BusinessStatus.PendingApproval).Reject(Food.Admin, reason, note, Food.Noon).Rejection!.Note);
    }

    [Theory]
    [InlineData(ArchiveReason.Withdrawn, "withdrawn", BusinessStatus.PendingApproval)]
    [InlineData(ArchiveReason.Rejected, "rejected", BusinessStatus.Rejected)]
    [InlineData(ArchiveReason.BusinessClosed, "business_closed", BusinessStatus.Suspended)]
    [InlineData(ArchiveReason.Other, "other", BusinessStatus.Suspended)]
    public void ArchiveReasons_HaveStableCodes_AndOnlyOtherNeedsANote(ArchiveReason reason, string code, BusinessStatus status)
    {
        Assert.Equal(code, DecisionCodes.Of(reason));
        AssertNoteRule(reason == ArchiveReason.Other, note => In(status).Archive(Food.Admin, reason, note, Later, 0, 0).Archived!.Note);
    }

    [Fact]
    public void TheListsOfReasons_AreComplete_AndUnknownOnesAreRefused()
    {
        Assert.Equal(6, Enum.GetValues<RejectionReason>().Select(DecisionCodes.Of).Distinct().Count());
        Assert.Equal(4, Enum.GetValues<ArchiveReason>().Select(DecisionCodes.Of).Distinct().Count());
        Assert.Throws<ArgumentOutOfRangeException>(() => In(BusinessStatus.PendingApproval).Reject(Food.Admin, 0, "note", Food.Noon));
        Assert.Throws<ArgumentOutOfRangeException>(() => In(BusinessStatus.Suspended).Archive(Food.Admin, 0, "note", Later, 0, 0));
    }

    private static void AssertNoteRule(bool required, Func<string?, string?> decide)
    {
        foreach (var blank in new[] { null, "", " \t\n" })
            if (required) AssertRefused(InternalNote.Required, () => decide(blank));
            else Assert.Null(decide(blank));
        Assert.Equal("a reason", decide(" a reason "));
        Assert.Equal(InternalNote.MaxLength, decide(new string('x', InternalNote.MaxLength))!.Length);
        AssertRefused(InternalNote.TooLong, () => decide(new string('x', InternalNote.MaxLength + 1)));
    }

    /// <summary>Reached only through real decisions.</summary>
    internal static FoodBusiness In(BusinessStatus status) => status switch
    {
        BusinessStatus.PendingApproval => FoodBusiness.Apply(Id),
        BusinessStatus.Approved => FoodBusiness.Apply(Id).Approve(Food.Admin, hasReachableOwner: true),
        BusinessStatus.Suspended => In(BusinessStatus.Approved).Suspend(Food.Admin),
        BusinessStatus.Rejected => FoodBusiness.Apply(Id).Reject(Food.Admin, RejectionReason.NotVegetarian, null, Food.Noon),
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };

    private static FoodBusiness Perform(FoodBusiness business, BusinessAction action, ActingUser by) => action switch
    {
        BusinessAction.Approve => business.Approve(by, hasReachableOwner: true),
        BusinessAction.Suspend => business.Suspend(by),
        BusinessAction.Reinstate => business.Reinstate(by),
        BusinessAction.Reject => business.Reject(by, RejectionReason.NotEligible, null, Food.Noon),
        BusinessAction.Archive => business.Archive(by, ArchiveReason.Other, "test", Later, 0, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    private static void AssertRefused(string code, Action change) => Assert.Equal(code, Assert.Throws<FoodRuleException>(change).Code);
}
