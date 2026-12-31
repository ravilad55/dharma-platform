namespace Dharma.Pandit.Domain;

/// <summary>
/// What Dharma itself checked about a Pandit. It is no certificate, no accreditation and no statement of any authority.
/// </summary>
public enum VerificationStatus
{
    /// <summary>Waits for a decision.</summary>
    Pending = 1,
    Verified = 2,
    /// <summary>Refused. It can be opened again.</summary>
    Rejected = 3,
    /// <summary>Was verified and is not any more. It can be opened again.</summary>
    Revoked = 4
}

/// <summary>The checks that an administrator performs. Only whether each was passed is stored: no document, no copy and no number of one.</summary>
public enum VerificationCheck
{
    /// <summary>An identity document was shown to the administrator. Neither its kind nor its number is recorded.</summary>
    IdentitySeen = 1,
    PhoneConfirmed = 2,
    ConversationHeld = 3,
    ReferenceContacted = 4
}

public enum VerificationRejectionReason
{
    IdentityNotConfirmed = 1,
    PhoneNotConfirmed = 2,
    ConversationNotSatisfactory = 3,
    ReferenceNotConfirmed = 4,
    /// <summary>Needs an internal note.</summary>
    Other = 5
}

public enum VerificationRevocationReason
{
    InformationIncorrect = 1,
    QualityConcern = 2,
    RequestedByPandit = 3,
    /// <summary>Needs an internal note.</summary>
    Other = 4
}

public sealed record VerificationCheckResult(VerificationCheck Check, bool Passed);

/// <summary>One step of a verification. Steps are only ever added.</summary>
/// <param name="Number">1 for the submission, then without a gap.</param>
/// <param name="From">Null exactly for the submission.</param>
/// <param name="To">The status since then.</param>
/// <param name="ReasonCode">Of a rejection or revocation.</param>
/// <param name="Note">For administrators only.</param>
/// <param name="Checks">What was checked for this decision.</param>
/// <param name="DecidedByUserId">The administrator.</param>
/// <param name="AtUtc">When.</param>
public sealed record VerificationStep(
    int Number, VerificationStatus? From, VerificationStatus To, string? ReasonCode, string? Note, IReadOnlyList<VerificationCheckResult> Checks, Guid DecidedByUserId, DateTimeOffset AtUtc);

/// <summary>
/// Where the verification of a Pandit stands. The record is immutable: every decision returns the next one together with the step to add to the history.
/// Pending → verified or rejected; verified → revoked; rejected or revoked → pending. Nothing else.
/// </summary>
public sealed record PanditVerification
{
    public const string InvalidTransition = "verification_status_conflict";
    public const string OwnProfile = "verification_own_profile";
    public const string ChecksIncomplete = "verification_checks_incomplete";
    public const string ChecksInvalid = "verification_checks_invalid";

    private PanditVerification(VerificationStatus status, int number, DateTimeOffset? verifiedAtUtc, Guid? verifiedByUserId) =>
        (Status, Number, VerifiedAtUtc, VerifiedByUserId) = (status, number, verifiedAtUtc, verifiedByUserId);

    public VerificationStatus Status { get; }
    /// <summary>The number of the last step.</summary>
    public int Number { get; }
    /// <summary>Set, like <see cref="VerifiedByUserId"/>, exactly while the status is <see cref="VerificationStatus.Verified"/>.</summary>
    public DateTimeOffset? VerifiedAtUtc { get; }
    public Guid? VerifiedByUserId { get; }

    public static (PanditVerification Verification, VerificationStep Step) Submit(Guid byUserId, DateTimeOffset at) =>
        Move(null, 1, VerificationStatus.Pending, null, null, [], PanditRules.RequireUser(byUserId), at);

    /// <summary>From stored values. Refuses a combination that no decision can produce.</summary>
    public static PanditVerification Restore(VerificationStatus status, int number, DateTimeOffset? verifiedAtUtc, Guid? verifiedByUserId)
    {
        var verified = status == VerificationStatus.Verified;
        if (!Enum.IsDefined(status) || number < 1 || verified != verifiedAtUtc.HasValue || verified != verifiedByUserId.HasValue)
            throw new InvalidOperationException("The stored verification contradicts itself.");
        return new PanditVerification(status, number, verifiedAtUtc, verifiedByUserId);
    }

    /// <summary>Needs every check, each of them passed, and an account that it is about.</summary>
    public (PanditVerification Verification, VerificationStep Step) Verify(VerificationDecider by, IReadOnlyCollection<VerificationCheckResult> checks, string? note, bool hasReachableMember, DateTimeOffset at)
    {
        Require(VerificationStatus.Pending, VerificationStatus.Verified, by);
        var results = Clean(checks);
        if (results.Length != Enum.GetValues<VerificationCheck>().Length || results.Any(result => !result.Passed))
            throw new PanditRuleException(ChecksIncomplete, "Every check has to be passed before a Pandit is verified.");
        if (!hasReachableMember) throw new PanditRuleException(PanditProvider.AccountRequired, "Link an active account to this Pandit first.");
        return Move(Status, Number + 1, VerificationStatus.Verified, null, PanditNote.Accept(note, required: false), results, by.UserId, at);
    }

    /// <param name="by">The administrator.</param>
    /// <param name="reason">Why.</param>
    /// <param name="checks">Those that were performed; may be empty.</param>
    /// <param name="note">Required for <see cref="VerificationRejectionReason.Other"/>.</param>
    /// <param name="at">The current instant.</param>
    public (PanditVerification Verification, VerificationStep Step) Reject(VerificationDecider by, VerificationRejectionReason reason, IReadOnlyCollection<VerificationCheckResult> checks, string? note, DateTimeOffset at)
    {
        Require(VerificationStatus.Pending, VerificationStatus.Rejected, by);
        return Move(Status, Number + 1, VerificationStatus.Rejected, PanditCodes.Of(reason), PanditNote.Accept(note, required: reason == VerificationRejectionReason.Other), Clean(checks), by.UserId, at);
    }

    public (PanditVerification Verification, VerificationStep Step) Revoke(VerificationDecider by, VerificationRevocationReason reason, string? note, DateTimeOffset at)
    {
        Require(VerificationStatus.Verified, VerificationStatus.Revoked, by);
        return Move(Status, Number + 1, VerificationStatus.Revoked, PanditCodes.Of(reason), PanditNote.Accept(note, required: reason == VerificationRevocationReason.Other), [], by.UserId, at);
    }

    /// <summary>Submits it again. Earlier steps stay as they are, and every check has to be performed anew.</summary>
    public (PanditVerification Verification, VerificationStep Step) Reopen(VerificationDecider by, string? note, DateTimeOffset at)
    {
        by.RequireIndependent();
        if (Status is not (VerificationStatus.Rejected or VerificationStatus.Revoked)) throw Conflict(VerificationStatus.Pending);
        return Move(Status, Number + 1, VerificationStatus.Pending, null, PanditNote.Accept(note, required: false), [], by.UserId, at);
    }

    private void Require(VerificationStatus current, VerificationStatus next, VerificationDecider by)
    {
        by.RequireIndependent();
        if (Status != current) throw Conflict(next);
    }

    private PanditRuleException Conflict(VerificationStatus next) => new(InvalidTransition, $"A verification that is {PanditCodes.Of(Status)} cannot become {PanditCodes.Of(next)}.");

    private static VerificationCheckResult[] Clean(IReadOnlyCollection<VerificationCheckResult> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        if (checks.Any(result => !Enum.IsDefined(result.Check)) || checks.DistinctBy(result => result.Check).Count() != checks.Count)
            throw new PanditRuleException(ChecksInvalid, "Name each check at most once.");
        return [.. checks.OrderBy(result => result.Check)];
    }

    private static (PanditVerification, VerificationStep) Move(VerificationStatus? from, int number, VerificationStatus to, string? reason, string? note, VerificationCheckResult[] checks, Guid byUserId, DateTimeOffset at)
    {
        at = at.ToUniversalTime();
        var verified = to == VerificationStatus.Verified;
        return (new PanditVerification(to, number, verified ? at : null, verified ? byUserId : null), new VerificationStep(number, from, to, reason, note, checks, byUserId, at));
    }
}

/// <summary>The administrator behind a decision about a verification.</summary>
/// <param name="UserId">The account.</param>
/// <param name="IsOrWasMember">Whether this account is or ever was linked to the Pandit it decides about.</param>
public readonly record struct VerificationDecider(Guid UserId, bool IsOrWasMember)
{
    /// <summary>Nobody decides about the own profile, also an administrator who is a Pandit.</summary>
    internal void RequireIndependent()
    {
        PanditRules.RequireUser(UserId);
        if (IsOrWasMember) throw new PanditRuleException(PanditVerification.OwnProfile, "Another administrator has to decide: this account is or was linked to this Pandit.");
    }
}
