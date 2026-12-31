namespace Dharma.Pandit.Domain;

/// <summary>What customers can see of a Pooja as a whole. Its content is in numbered revisions.</summary>
public enum PoojaPublication
{
    /// <summary>No revision was ever released.</summary>
    NeverPublished = 1,
    Published = 2,
    /// <summary>Taken back. The released revision can be published again as it is.</summary>
    Unpublished = 3,
    /// <summary>Final.</summary>
    Archived = 4
}

/// <summary>Where one version of the content stands.</summary>
public enum PoojaRevisionStatus
{
    Draft = 1,
    PendingApproval = 2,
    Rejected = 3,
    Approved = 4,
    /// <summary>It was published once. From then on its content never changes, so that a later booking can refer to it.</summary>
    Released = 5
}

/// <summary>One entry of the history of a Pooja.</summary>
public enum PoojaStep
{
    Created = 1,
    RevisionStarted = 2,
    Submitted = 3,
    Withdrawn = 4,
    Approved = 5,
    Rejected = 6,
    Published = 7,
    Unpublished = 8,
    Archived = 9
}

/// <summary>Who brings something (decision D11).</summary>
public enum SamagriSupplier
{
    /// <summary>The customer arranges it.</summary>
    Customer = 1,
    /// <summary>Dharma supplies it through the Pooja Samagri shop.</summary>
    Dharma = 2,
    /// <summary>The Pandit brings it.</summary>
    Pandit = 3
}

/// <summary>
/// The life of a Pooja. Revisions are numbered from 1. Those up to <see cref="LiveNumber"/> are released, and at most one later revision is being
/// worked on. Customers see the revision <see cref="LiveNumber"/>, and only while the Pooja is published: a change of the content reaches
/// them only through an approval and a publication, and then as a whole.
/// </summary>
public sealed record PoojaLife
{
    public const string StepNotPossible = "pooja_step_not_possible";
    public const string IsArchived = "pooja_archived";
    public const string DraftExists = "pooja_draft_exists";

    private PoojaLife(PoojaPublication publication, int liveNumber, int lastNumber, PoojaRevisionStatus lastStatus) =>
        (Publication, LiveNumber, LastNumber, LastStatus) = (publication, liveNumber, lastNumber, lastStatus);

    public PoojaPublication Publication { get; private init; }
    /// <summary>The latest released revision, or 0.</summary>
    public int LiveNumber { get; private init; }
    public int LastNumber { get; private init; }
    /// <summary>Of the revision <see cref="LastNumber"/>.</summary>
    public PoojaRevisionStatus LastStatus { get; private init; }
    /// <summary>The revision that is being worked on, or null.</summary>
    public int? WorkingNumber => LastNumber > LiveNumber ? LastNumber : null;

    /// <summary>A new Pooja with an empty history and the draft 1.</summary>
    public static PoojaLife Create() => new(PoojaPublication.NeverPublished, 0, 1, PoojaRevisionStatus.Draft);

    /// <summary>The stored state.</summary>
    public static PoojaLife Restore(PoojaPublication publication, int liveNumber, int lastNumber, PoojaRevisionStatus lastStatus)
    {
        var consistent = Enum.IsDefined(publication) && Enum.IsDefined(lastStatus) && liveNumber >= 0 && lastNumber >= 1 && lastNumber - liveNumber is 0 or 1
            && (lastStatus == PoojaRevisionStatus.Released) == (lastNumber == liveNumber)
            && publication switch { PoojaPublication.NeverPublished => liveNumber == 0, PoojaPublication.Archived => true, _ => liveNumber > 0 };
        return consistent ? new PoojaLife(publication, liveNumber, lastNumber, lastStatus) : throw new InvalidOperationException("The stored state of a Pooja is inconsistent.");
    }

    /// <summary>Begins the next revision, as a copy of the released one.</summary>
    public PoojaLife StartRevision()
    {
        RequireNotArchived();
        return WorkingNumber is null
            ? this with { LastNumber = LastNumber + 1, LastStatus = PoojaRevisionStatus.Draft }
            : throw new PanditRuleException(DraftExists, "A new version of this Pooja is already being worked on.");
    }

    /// <summary>A rejected revision becomes a draft again. One that waits for an approval, or has it, must be withdrawn first.</summary>
    public PoojaLife Edit() => Move(PoojaRevisionStatus.Draft, PoojaRevisionStatus.Draft, PoojaRevisionStatus.Rejected);

    public PoojaLife Submit() => Move(PoojaRevisionStatus.PendingApproval, PoojaRevisionStatus.Draft);

    /// <summary>Back to a draft. An approval is lost.</summary>
    public PoojaLife Withdraw() => Move(PoojaRevisionStatus.Draft, PoojaRevisionStatus.PendingApproval, PoojaRevisionStatus.Approved);

    public PoojaLife Approve() => Move(PoojaRevisionStatus.Approved, PoojaRevisionStatus.PendingApproval);

    public PoojaLife Reject() => Move(PoojaRevisionStatus.Rejected, PoojaRevisionStatus.PendingApproval);

    /// <summary>Publishes exactly the revision that the caller names: the approved one, or after a withdrawal from customers the released one.</summary>
    public PoojaLife Publish(int number)
    {
        RequireNotArchived();
        if (number == WorkingNumber && LastStatus == PoojaRevisionStatus.Approved)
            return this with { Publication = PoojaPublication.Published, LiveNumber = number, LastStatus = PoojaRevisionStatus.Released };
        if (number == LiveNumber && Publication == PoojaPublication.Unpublished) return this with { Publication = PoojaPublication.Published };
        throw NotPossible();
    }

    public PoojaLife Unpublish()
    {
        RequireNotArchived();
        return Publication == PoojaPublication.Published ? this with { Publication = PoojaPublication.Unpublished } : throw NotPossible();
    }

    /// <summary>Final. Whatever customers can see must be taken back first.</summary>
    public PoojaLife Archive()
    {
        RequireNotArchived();
        return Publication == PoojaPublication.Published ? throw NotPossible() : this with { Publication = PoojaPublication.Archived };
    }

    private PoojaLife Move(PoojaRevisionStatus to, params PoojaRevisionStatus[] from)
    {
        RequireNotArchived();
        return WorkingNumber is not null && from.Contains(LastStatus) ? this with { LastStatus = to } : throw NotPossible();
    }

    private void RequireNotArchived()
    {
        if (Publication == PoojaPublication.Archived) throw new PanditRuleException(IsArchived, "An archived Pooja cannot be changed.");
    }

    private static PanditRuleException NotPossible() => new(StepNotPossible, "The present state of the Pooja does not allow this.");
}

/// <summary>Limits of the catalogue. The upper ones only catch typing mistakes; they are no business rules.</summary>
public static class PoojaLimits
{
    public const int Name = 200;
    public const int ShortDescription = 300;
    public const int LongText = 4000;
    public const int LocationNotes = 1000;
    public const int PartDescription = 1000;
    public const int Unit = 30;
    /// <summary>Planned in quarters of an hour, as the reserved times of later bookings.</summary>
    public const int DurationStepMinutes = 15;
    public const int MaxDurationMinutes = 24 * 60;
    public const int MaxPandits = 100;
    /// <summary>₹10,00,000 in paise.</summary>
    public const long MaxAmountMinor = 100_000_000;
    public const int MaxCharges = 20;
    public const int MaxSamagriItems = 100;
    public const decimal MaxQuantity = 100_000m;
    public const int QuantityDecimals = 3;
    public const int MaxDisplayOrder = 10_000;
}

/// <summary>Spelled out, so that renaming an enum member can never change what is stored or what clients receive.</summary>
public static class PoojaCodes
{
    public static string Of(PoojaPublication publication) => publication switch
    {
        PoojaPublication.NeverPublished => "never_published",
        PoojaPublication.Published => "published",
        PoojaPublication.Unpublished => "unpublished",
        PoojaPublication.Archived => "archived",
        _ => throw Unknown(nameof(publication), publication)
    };

    public static string Of(PoojaRevisionStatus status) => status switch
    {
        PoojaRevisionStatus.Draft => "draft",
        PoojaRevisionStatus.PendingApproval => "pending_approval",
        PoojaRevisionStatus.Rejected => "rejected",
        PoojaRevisionStatus.Approved => "approved",
        PoojaRevisionStatus.Released => "released",
        _ => throw Unknown(nameof(status), status)
    };

    public static string Of(PoojaStep step) => step switch
    {
        PoojaStep.Created => "created",
        PoojaStep.RevisionStarted => "revision_started",
        PoojaStep.Submitted => "submitted",
        PoojaStep.Withdrawn => "withdrawn",
        PoojaStep.Approved => "approved",
        PoojaStep.Rejected => "rejected",
        PoojaStep.Published => "published",
        PoojaStep.Unpublished => "unpublished",
        PoojaStep.Archived => "archived",
        _ => throw Unknown(nameof(step), step)
    };

    public static string Of(SamagriSupplier supplier) => supplier switch
    {
        SamagriSupplier.Customer => "customer",
        SamagriSupplier.Dharma => "dharma",
        SamagriSupplier.Pandit => "pandit",
        _ => throw Unknown(nameof(supplier), supplier)
    };

    private static ArgumentOutOfRangeException Unknown(string name, Enum value) => new(name, value, "Unknown value.");
}
