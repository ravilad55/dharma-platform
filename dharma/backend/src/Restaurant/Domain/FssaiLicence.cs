namespace Dharma.Restaurant.Domain;

/// <summary>A food licence as printed on the document: 14 digits, valid through <see cref="ExpiresOn"/>.</summary>
public sealed record FssaiLicence
{
    public const string InvalidNumber = "licence_number_invalid";
    public const int NumberLength = 14;

    public FssaiLicence(string number, DateOnly expiresOn)
    {
        // Only 0 to 9: char.IsDigit would also accept digits of other scripts.
        if (number is null || number.Length != NumberLength || !number.All(char.IsAsciiDigit))
            throw new FoodRuleException(InvalidNumber, $"An FSSAI licence number has exactly {NumberLength} digits.");
        Number = number;
        ExpiresOn = expiresOn;
    }

    public string Number { get; }

    /// <summary>The last day on which it is valid, as a date where the outlet is.</summary>
    public DateOnly ExpiresOn { get; }

    public bool IsValidAt(DateTimeOffset instant, OutletTimeZone timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        return timeZone.DateAt(instant) <= ExpiresOn;
    }
}

/// <summary>A licence that an administrator compared with the official register.</summary>
public sealed record VerifiedLicence
{
    internal VerifiedLicence(FssaiLicence licence, ActingUser by, DateTimeOffset at)
    {
        Licence = licence;
        VerifiedByUserId = by.RequireId();
        VerifiedAtUtc = at.ToUniversalTime();
    }

    /// <summary>From stored values.</summary>
    public static VerifiedLicence Restore(FssaiLicence licence, Guid verifiedByUserId, DateTimeOffset at) => new(licence, new ActingUser(FoodActor.Administrator, verifiedByUserId), at);

    public FssaiLicence Licence { get; }
    public DateTimeOffset VerifiedAtUtc { get; }
    public Guid VerifiedByUserId { get; }
}

/// <summary>A licence that waits for its review. It has no effect on orders.</summary>
public sealed record LicenceSubmission
{
    internal LicenceSubmission(FssaiLicence licence, ActingUser by, DateTimeOffset at)
    {
        Licence = licence;
        SubmittedByUserId = by.RequireId();
        SubmittedAtUtc = at.ToUniversalTime();
    }

    /// <summary>From stored values.</summary>
    public static LicenceSubmission Restore(FssaiLicence licence, Guid submittedByUserId, DateTimeOffset at) => new(licence, new ActingUser(FoodActor.Administrator, submittedByUserId), at);

    public FssaiLicence Licence { get; }
    public DateTimeOffset SubmittedAtUtc { get; }
    public Guid SubmittedByUserId { get; }
}

public enum LicenceRefusalReason
{
    /// <summary>The official register does not know the number.</summary>
    NotFound = 1,
    /// <summary>Name, address or date differ from the register.</summary>
    DetailsMismatch = 2,
    /// <summary>Known, but suspended or cancelled by the authority.</summary>
    NotInForce = 3,
    Expired = 4
}

/// <summary>The outcome of the last review, if it was a refusal. Shown until the next submission.</summary>
public sealed record LicenceRefusal
{
    internal LicenceRefusal(LicenceRefusalReason reason, DateTimeOffset at)
    {
        Code = CodeOf(reason);
        Reason = reason;
        RefusedAtUtc = at.ToUniversalTime();
    }

    /// <summary>From stored values.</summary>
    public static LicenceRefusal Restore(string code, DateTimeOffset at) => new(DecisionCodes.Parse<LicenceRefusalReason>(code, CodeOf), at);

    public static string CodeOf(LicenceRefusalReason reason) => reason switch
    {
        LicenceRefusalReason.NotFound => "licence_not_found",
        LicenceRefusalReason.DetailsMismatch => "licence_details_mismatch",
        LicenceRefusalReason.NotInForce => "licence_not_in_force",
        LicenceRefusalReason.Expired => "licence_expired",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown refusal reason.")
    };

    public LicenceRefusalReason Reason { get; }
    public string Code { get; }
    public DateTimeOffset RefusedAtUtc { get; }
}

public enum LicenceAction
{
    Submit = 1,
    Accept = 2,
    Refuse = 3
}

/// <summary>
/// The licence of an outlet: the verified one, which alone counts for orders, and a renewal that waits for review. The verified licence keeps its
/// effect until its own expiry date, whatever happens to the renewal. Expiry is never stored: it follows from the date and the instant.
/// <para>Immutable; every step returns a new value. The history belongs to the audit trail.</para>
/// </summary>
public sealed record OutletLicence
{
    public const string NotAllowed = "licence_action_forbidden";
    public const string NothingSubmitted = "licence_not_submitted";
    public const string Expired = "licence_expired";

    private OutletLicence() { }

    public static OutletLicence None { get; } = new();

    /// <summary>From stored values. A refusal is cleared by the next submission, so both together cannot occur.</summary>
    public static OutletLicence Restore(VerifiedLicence? verified, LicenceSubmission? submitted, LicenceRefusal? lastRefusal) =>
        submitted is not null && lastRefusal is not null
            ? throw new InvalidOperationException("The stored licence contradicts itself.")
            : new OutletLicence { Verified = verified, Submitted = submitted, LastRefusal = lastRefusal };

    public VerifiedLicence? Verified { get; private init; }
    public LicenceSubmission? Submitted { get; private init; }
    public LicenceRefusal? LastRefusal { get; private init; }

    /// <summary>All three belong to administrators for now. Owners may submit in a later phase; managers and kitchen staff never do.</summary>
    public static bool MayPerform(FoodActor actor, LicenceAction action) => Enum.IsDefined(action) && actor == FoodActor.Administrator;

    /// <summary>Replaces a submission that is still waiting, and clears the last refusal.</summary>
    public OutletLicence Submit(ActingUser by, FssaiLicence licence, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(licence);
        Require(LicenceAction.Submit, by);
        return this with { Submitted = new LicenceSubmission(licence, by, at), LastRefusal = null };
    }

    /// <summary>The submitted licence takes the place of the verified one. From this moment it counts for orders.</summary>
    public OutletLicence Accept(ActingUser by, DateTimeOffset at, OutletTimeZone timeZone)
    {
        var submission = Require(LicenceAction.Accept, by);
        if (!submission!.Licence.IsValidAt(at, timeZone)) throw new FoodRuleException(Expired, "The submitted licence has already expired.");
        return this with { Verified = new VerifiedLicence(submission.Licence, by, at), Submitted = null, LastRefusal = null };
    }

    /// <summary>Drops the submission. The verified licence is not affected.</summary>
    public OutletLicence Refuse(ActingUser by, LicenceRefusalReason reason, DateTimeOffset at)
    {
        Require(LicenceAction.Refuse, by);
        return this with { Submitted = null, LastRefusal = new LicenceRefusal(reason, at) };
    }

    private LicenceSubmission? Require(LicenceAction action, ActingUser by)
    {
        if (!MayPerform(by.Actor, action)) throw new FoodRuleException(NotAllowed, $"{by.Actor} may not perform {action} on a licence.");
        by.RequireId();
        if (action != LicenceAction.Submit && Submitted is null) throw new FoodRuleException(NothingSubmitted, "No licence waits for a review.");
        return Submitted;
    }
}
