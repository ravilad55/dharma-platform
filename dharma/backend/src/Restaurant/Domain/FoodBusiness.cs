namespace Dharma.Restaurant.Domain;

public enum BusinessStatus
{
    /// <summary>Also while the applicant corrects something: a fixable application is not rejected.</summary>
    PendingApproval = 1,
    /// <summary>Approved and trading.</summary>
    Approved = 2,
    /// <summary>None of its outlets takes orders, whatever their own status is.</summary>
    Suspended = 3,
    /// <summary>Final. A new attempt is a new application.</summary>
    Rejected = 4
}

public enum BusinessAction
{
    Approve = 1,
    Suspend = 2,
    Reinstate = 3,
    Reject = 4,
    Archive = 5
}

/// <summary>
/// A food business from its application on. Its status is the only place that says whether Dharma approved it. Only administrators decide.
/// <para>
/// The record is immutable: every decision returns a new one, and nothing can take a rejection back or change it. Archiving is separate from the
/// status, so an archived application still shows that, why, when and by whom it was rejected.
/// </para>
/// </summary>
public sealed record FoodBusiness
{
    public const string NotAllowed = "business_action_forbidden";
    public const string InvalidTransition = "business_status_conflict";
    public const string AlreadyArchived = "business_archived";
    public const string OwnerRequired = "business_owner_required";
    public const string HasOutlets = "business_has_outlets";
    public const string HasOpenOrders = "business_has_open_orders";
    public const string ArchiveReasonMismatch = "archive_reason_conflict";
    public const string PreviousNotRejected = "previous_application_not_rejected";

    private FoodBusiness(Guid id, Guid? previousApplicationId)
    {
        if (id == Guid.Empty) throw new ArgumentException("A business is required.", nameof(id));
        Id = id;
        PreviousApplicationId = previousApplicationId;
        Status = BusinessStatus.PendingApproval;
    }

    public Guid Id { get; }

    /// <summary>The rejected application that this one follows, if any. That one is only referred to and stays as it is.</summary>
    public Guid? PreviousApplicationId { get; }

    public BusinessStatus Status { get; private init; }

    /// <summary>Set exactly if the status is <see cref="BusinessStatus.Rejected"/>.</summary>
    public BusinessRejection? Rejection { get; private init; }

    public ArchiveEntry? Archived { get; private init; }

    public static FoodBusiness Apply(Guid id) => new(id, null);

    /// <summary>A new application after a rejection, with an identity of its own.</summary>
    public static FoodBusiness ApplyAgain(Guid id, FoodBusiness previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        if (id == previous.Id) throw new ArgumentException("A new application needs a new identity.", nameof(id));
        if (previous.Status != BusinessStatus.Rejected)
            throw new FoodRuleException(PreviousNotRejected, "Only a rejected application is followed by a new one. Another one is still open or was approved.");
        return new FoodBusiness(id, previous.Id);
    }

    /// <summary>From stored values. Refuses a combination that no decision can produce.</summary>
    public static FoodBusiness Restore(Guid id, Guid? previousApplicationId, BusinessStatus status, BusinessRejection? rejection, ArchiveEntry? archived)
    {
        if (!Enum.IsDefined(status) || (status == BusinessStatus.Rejected) != (rejection is not null) || (status == BusinessStatus.Approved && archived is not null))
            throw new InvalidOperationException("The stored business contradicts itself.");
        return new FoodBusiness(id, previousApplicationId) { Status = status, Rejection = rejection, Archived = archived };
    }

    public static bool MayPerform(FoodActor actor, BusinessAction action) => Enum.IsDefined(action) && actor == FoodActor.Administrator;

    /// <param name="by">The administrator.</param>
    /// <param name="hasReachableOwner">See <see cref="FoodOwnership.HasReachableOwner"/>.</param>
    public FoodBusiness Approve(ActingUser by, bool hasReachableOwner)
    {
        var next = Next(BusinessAction.Approve, by);
        return hasReachableOwner ? next : throw new FoodRuleException(OwnerRequired, "A business needs an owner who can sign in before it is approved.");
    }

    public FoodBusiness Suspend(ActingUser by) => Next(BusinessAction.Suspend, by);

    public FoodBusiness Reinstate(ActingUser by) => Next(BusinessAction.Reinstate, by);

    public FoodBusiness Reject(ActingUser by, RejectionReason reason, string? note, DateTimeOffset at) =>
        Next(BusinessAction.Reject, by) with { Rejection = new BusinessRejection(reason, note, by, at) };

    /// <summary>Puts the business away for good. One that is trading must be suspended first.</summary>
    /// <param name="by">The administrator.</param>
    /// <param name="reason"><see cref="ArchiveReason.Rejected"/> and <see cref="ArchiveReason.Withdrawn"/> must agree with the status.</param>
    /// <param name="note">Required for <see cref="ArchiveReason.Other"/>.</param>
    /// <param name="at">The current instant.</param>
    /// <param name="outletsNotArchived">How many of its outlets are not archived yet.</param>
    /// <param name="openOrders">How many orders of all its outlets have not ended yet, also of archived ones.</param>
    public FoodBusiness Archive(ActingUser by, ArchiveReason reason, string? note, DateTimeOffset at, int outletsNotArchived, int openOrders)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(outletsNotArchived);
        ArgumentOutOfRangeException.ThrowIfNegative(openOrders);
        Require(BusinessAction.Archive, by);
        if (Status == BusinessStatus.Approved) throw Conflict(BusinessAction.Archive);
        var entry = new ArchiveEntry(reason, note, by, at);
        // Otherwise a withdrawn application could look like a rejected one, or the other way round.
        if ((reason == ArchiveReason.Rejected && Status != BusinessStatus.Rejected) || (reason == ArchiveReason.Withdrawn && Status != BusinessStatus.PendingApproval))
            throw new FoodRuleException(ArchiveReasonMismatch, $"The reason {entry.Code} does not fit a business that is {Status}.");
        if (outletsNotArchived > 0) throw new FoodRuleException(HasOutlets, "Archive all outlets of the business first.");
        if (openOrders > 0) throw new FoodRuleException(HasOpenOrders, "The business still has orders that have not ended. Archive it when they have.");
        return this with { Archived = entry };
    }

    private FoodBusiness Next(BusinessAction action, ActingUser by)
    {
        Require(action, by);
        return this with
        {
            Status = (Status, action) switch
            {
                (BusinessStatus.PendingApproval, BusinessAction.Approve) => BusinessStatus.Approved,
                (BusinessStatus.PendingApproval, BusinessAction.Reject) => BusinessStatus.Rejected,
                (BusinessStatus.Approved, BusinessAction.Suspend) => BusinessStatus.Suspended,
                (BusinessStatus.Suspended, BusinessAction.Reinstate) => BusinessStatus.Approved,
                _ => throw Conflict(action)
            }
        };
    }

    private void Require(BusinessAction action, ActingUser by)
    {
        if (!MayPerform(by.Actor, action)) throw new FoodRuleException(NotAllowed, $"{by.Actor} may not perform {action} on a business.");
        by.RequireId();
        if (Archived is not null) throw new FoodRuleException(AlreadyArchived, "An archived business cannot be changed.");
    }

    private FoodRuleException Conflict(BusinessAction action) => new(InvalidTransition, $"A business that is {Status} does not allow {action}.");
}
