using System.Globalization;
using System.Text.RegularExpressions;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Pandit.Application;

/// <summary>Every refusal about Pandit providers, with the code and status that the API answers.</summary>
/// <param name="code">Part of the API.</param>
/// <param name="status">The HTTP status.</param>
/// <param name="message">For people. It never repeats what was sent.</param>
/// <param name="audited">Whether the refusal is recorded. Mistakes in a request are not.</param>
/// <param name="field">The field of the request, if it is about one.</param>
public sealed class PanditException(string code, int status, string message, bool audited = true, string? field = null) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
    public bool Audited { get; } = audited;
    public string? Field { get; } = field;

    public static PanditException InvalidField(string field) => new("pandit_request_invalid", 400, $"The field {field} is missing or invalid.", audited: false, field: field);

    /// <summary>The same for an unknown Pandit, one of the old catalogue and, for a partner, somebody else's.</summary>
    public static PanditException NotFound() => new("pandit_not_found", 404, "The Pandit was not found.", audited: false);

    /// <summary>A refusal of the domain: 400 for what somebody typed, 403 for the wrong person, otherwise 409.</summary>
    public static PanditException From(PanditRuleException refusal) => refusal.Code switch
    {
        PanditNote.Required or PanditNote.TooLong or PanditVerification.ChecksInvalid or PanditVerification.ChecksIncomplete
            or PanditTimeZone.Unknown or WeeklyHours.Invalid or WeeklyHours.Overlap or CalendarEntry.Invalid
            or ServiceArea.InvalidPostalCode or ServiceArea.RepeatedPostalCode or ServiceArea.TooManyPostalCodes or PerformedPoojas.Invalid => new PanditException(refusal.Code, 400, refusal.Message, audited: false),
        // Not audited: the audit cannot be cleared either, and the limit is there to keep such tables small.
        CalendarEntry.TooMany => new PanditException(refusal.Code, 409, refusal.Message, audited: false),
        PanditVerification.OwnProfile => new PanditException(refusal.Code, 403, refusal.Message),
        _ => new PanditException(refusal.Code, 409, refusal.Message)
    };
}

/// <summary>ETags: a letter for the kind and the stored version, for example <c>d1-3</c>. The ETag of one resource is never accepted for another.</summary>
public static partial class PanditETag
{
    /// <summary>Profile and verification.</summary>
    public static string Pandit(long version) => Of('d', version);
    /// <summary>Active or inactive.</summary>
    public static string Provider(long version) => Of('v', version);
    public static string Member(long version) => Of('m', version);
    /// <summary>Everything about the schedule together, also area and Poojas.</summary>
    public static string Schedule(long version) => Of('s', version);

    internal static long Require(string? ifMatch, char kind)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) throw new PanditException("precondition_required", 428, "Send the current version in the If-Match header.", audited: false);
        var match = Form().Match(EntityVersion.FromIfMatch(ifMatch)!);
        if (match.Success && match.Groups[1].Value[0] == kind && long.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var version)) return version;
        throw new PanditException("if_match_invalid", 400, "The If-Match header does not hold a version of this resource.", audited: false);
    }

    internal static void RequireCurrent(long expected, long current)
    {
        if (expected != current) throw new PanditException("version_mismatch", 412, "This was changed since you loaded it. Reload and try again.");
    }

    internal static string Of(char kind, long version) => string.Create(CultureInfo.InvariantCulture, $"{kind}1-{version}");

    [GeneratedRegex(@"^([dvmpcs])1-([1-9][0-9]{0,18})\z")]
    private static partial Regex Form();
}

/// <param name="DisplayName">As customers will know the Pandit.</param>
/// <param name="Description">Optional.</param>
/// <param name="ExperienceYears">As stated by the Pandit.</param>
/// <param name="City">Where the Pandit works from.</param>
/// <param name="State">Its state.</param>
/// <param name="Languages">At least one.</param>
public sealed record PanditProfile(string DisplayName, string? Description, int ExperienceYears, string City, string State, IReadOnlyList<string> Languages);

/// <summary>What an administrator enters for a new Pandit.</summary>
/// <param name="LegalName">The full name of the person. Only administrators see it.</param>
/// <param name="Profile">The profile.</param>
public sealed record PanditRegistration(string LegalName, PanditProfile Profile);

/// <summary>A Pandit with a provider. Provider status, verification and memberships are three separate things.</summary>
public sealed record PanditDetails(Guid Id, PanditProvider Provider, long ProviderVersion, PanditProfile Profile, PanditVerification Verification, long Version, DateTimeOffset CreatedAtUtc);

/// <param name="Details">The stored state.</param>
/// <param name="LegalName">For administrators only.</param>
/// <param name="Missing">See <see cref="PanditReadiness"/>.</param>
public sealed record PanditOverview(PanditDetails Details, string LegalName, IReadOnlyList<string> Missing);

/// <param name="Id">The membership.</param>
/// <param name="PanditId">The Pandit.</param>
/// <param name="UserId">The linked account.</param>
/// <param name="IsActive">Of the membership.</param>
/// <param name="AccountIsActive">Whether the account can sign in at all.</param>
/// <param name="Version">Of the membership.</param>
public sealed record PanditMember(Guid Id, Guid PanditId, Guid UserId, bool IsActive, bool AccountIsActive, long Version);

/// <param name="Previous">Revoked now.</param>
/// <param name="Current">The only active membership.</param>
public sealed record PanditAccountReplacement(PanditMember Previous, PanditMember Current);

/// <summary>
/// Pandits and their providers. For administrators only: the API must check its administrator policy before it calls a method. Every change is one
/// transaction with its audit record, locks the organisation first and compares the version that the caller saw.
/// </summary>
public interface IPanditAdministrationService
{
    /// <summary>An inactive provider with a pending verification and no account.</summary>
    /// <param name="administrator">Who creates.</param>
    /// <param name="registration">The entries.</param>
    /// <param name="idempotencyKey">
    /// The <c>Idempotency-Key</c> header, if any. A repetition with the same entries returns the original answer and creates nothing; with other
    /// entries it is refused with 409 <c>idempotency_conflict</c>. Without a key every call creates a Pandit.
    /// </param>
    /// <param name="cancellationToken">Cancels until the commit starts.</param>
    Task<PanditOverview> CreateAsync(AuditActor administrator, PanditRegistration registration, string? idempotencyKey = null, CancellationToken cancellationToken = default);
    /// <summary>The newest first.</summary>
    Task<PanditSearchPage> ListAsync(PanditSearch query, CancellationToken cancellationToken = default);
    /// <summary>Replaces all entries. Provider status, verification and account stay as they are.</summary>
    Task<PanditOverview> UpdateProfileAsync(AuditActor administrator, Guid panditId, PanditRegistration registration, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PanditOverview> GetAsync(Guid panditId, CancellationToken cancellationToken = default);

    Task<PanditOverview> VerifyAsync(AuditActor administrator, Guid panditId, IReadOnlyCollection<VerificationCheckResult> checks, string? note, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PanditOverview> RejectAsync(AuditActor administrator, Guid panditId, VerificationRejectionReason reason, IReadOnlyCollection<VerificationCheckResult> checks, string? note, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PanditOverview> RevokeVerificationAsync(AuditActor administrator, Guid panditId, VerificationRevocationReason reason, string? note, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PanditOverview> ReopenVerificationAsync(AuditActor administrator, Guid panditId, string? note, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>Every step, the first one first.</summary>
    Task<IReadOnlyList<VerificationStep>> ListVerificationStepsAsync(Guid panditId, CancellationToken cancellationToken = default);

    /// <param name="administrator">Who decides.</param>
    /// <param name="panditId">The Pandit.</param>
    /// <param name="ifMatch">The version of the provider, not of the Pandit.</param>
    /// <param name="cancellationToken">Cancels until the commit starts.</param>
    Task<PanditOverview> ActivateAsync(AuditActor administrator, Guid panditId, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PanditOverview> DeactivateAsync(AuditActor administrator, Guid panditId, DeactivationReason reason, string? note, string? ifMatch, CancellationToken cancellationToken = default);

    /// <summary>Also revoked memberships.</summary>
    Task<IReadOnlyList<PanditMember>> ListMembersAsync(Guid panditId, CancellationToken cancellationToken = default);
    /// <summary>Links an existing, active account. In V1 a Pandit has at most one active account and an account at most one Pandit.</summary>
    Task<PanditMember> LinkAccountAsync(AuditActor administrator, Guid panditId, Guid userId, CancellationToken cancellationToken = default);
    /// <summary>Has effect with the next request of the account. Refused while the provider is active.</summary>
    Task<PanditMember> RevokeMemberAsync(AuditActor administrator, Guid panditId, Guid membershipId, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PanditMember> RestoreMemberAsync(AuditActor administrator, Guid panditId, Guid membershipId, string? ifMatch, CancellationToken cancellationToken = default);

    /// <summary>
    /// Revokes the active membership and links another account, both or neither. The provider and the verification stay exactly as they are, also while
    /// they are active and verified. The administrator who verified the Pandit cannot become its account.
    /// </summary>
    /// <param name="administrator">Who decides.</param>
    /// <param name="panditId">The Pandit.</param>
    /// <param name="membershipId">The active membership that ends.</param>
    /// <param name="userId">The new account.</param>
    /// <param name="ifMatch">The version of the membership that ends.</param>
    /// <param name="cancellationToken">Cancels until the commit starts.</param>
    Task<PanditAccountReplacement> ReplaceAccountAsync(AuditActor administrator, Guid panditId, Guid membershipId, Guid userId, string? ifMatch, CancellationToken cancellationToken = default);
}

/// <summary>What a Pandit sees of the own provider. Without an active membership of the caller it does not exist, also for an administrator.</summary>
public interface IPanditPartnerService
{
    Task<IReadOnlyList<PanditOverview>> ListAsync(Guid userId, CancellationToken cancellationToken = default);
    /// <summary>Null if it does not exist for the caller.</summary>
    Task<PanditOverview?> FindAsync(Guid userId, Guid panditId, CancellationToken cancellationToken = default);
}
