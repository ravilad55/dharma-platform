using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;

namespace Dharma.Admin.Api.Controllers;

// Requests and answers of the Pandit endpoints. Administrators and Pandits get types of their own: names of record, notes, checks and the ids of
// administrators exist only in the first group. A field named version holds the value for If-Match.

// ---- requests: every field is optional here, so that a missing one is answered with its name ----

public sealed record PanditCreateRequest(string? LegalName, string? DisplayName, string? Description, int? ExperienceYears, string? City, string? State, IReadOnlyList<string>? Languages)
{
    internal PanditRegistration ToInput() => new(LegalName!, new PanditProfile(DisplayName!, Description, ExperienceYears ?? throw PanditException.InvalidField("experienceYears"), City!, State!, Languages!));
}

/// <param name="Check"><c>identity_seen</c>, <c>phone_confirmed</c>, <c>conversation_held</c> or <c>reference_contacted</c>.</param>
/// <param name="Passed">Required.</param>
public sealed record PanditCheckRequest(string? Check, bool? Passed);

public sealed record PanditVerifyRequest(IReadOnlyList<PanditCheckRequest?>? Checks, string? Note);

public sealed record PanditRejectRequest(string? Reason, IReadOnlyList<PanditCheckRequest?>? Checks, string? Note);

public sealed record PanditDecisionRequest(string? Reason, string? Note);

public sealed record PanditNoteRequest(string? Note);

public sealed record PanditMemberRequest(Guid? UserId);

/// <summary>Every field again, also those that stay the same.</summary>
public sealed record PanditProfileRequest(string? LegalName, string? DisplayName, string? Description, int? ExperienceYears, string? City, string? State, IReadOnlyList<string>? Languages)
{
    internal PanditRegistration ToInput() => new PanditCreateRequest(LegalName, DisplayName, Description, ExperienceYears, City, State, Languages).ToInput();
}

internal static class PanditRequest
{
    public static IReadOnlyList<VerificationCheckResult> Checks(IReadOnlyList<PanditCheckRequest?>? checks) =>
        [.. (checks ?? []).Select(check => new VerificationCheckResult(PanditEndpoint.Require<VerificationCheck>(check?.Check, PanditCodes.Of, "checks"), check!.Passed ?? throw PanditException.InvalidField("checks")))];

    public static Guid UserId(Guid? id) => id is { } value && value != Guid.Empty ? value : throw PanditException.InvalidField("userId");
}

// ---- answers ----

public sealed record PanditProfileDto(string DisplayName, string? Description, int ExperienceYears, string City, string State, IReadOnlyList<string> Languages)
{
    internal static PanditProfileDto Of(PanditProfile profile) => new(profile.DisplayName, profile.Description, profile.ExperienceYears, profile.City, profile.State, profile.Languages);
}

public sealed record AdminPanditDeactivationDto(string Reason, string? Note, DateTimeOffset DeactivatedAtUtc, Guid DeactivatedByUserId);

/// <param name="Id">The provider's organisation.</param>
/// <param name="Status"><c>inactive</c> or <c>active</c>.</param>
/// <param name="Deactivation">Not of an active provider and not before the first activation.</param>
/// <param name="Version">For activating and deactivating.</param>
public sealed record AdminPanditProviderDto(Guid Id, string Status, AdminPanditDeactivationDto? Deactivation, string Version);

/// <param name="Status"><c>pending</c>, <c>verified</c>, <c>rejected</c> or <c>revoked</c>.</param>
/// <param name="VerifiedAtUtc">Only while it is verified.</param>
/// <param name="VerifiedByUserId">Likewise.</param>
public sealed record AdminPanditVerificationDto(string Status, DateTimeOffset? VerifiedAtUtc, Guid? VerifiedByUserId);

/// <param name="Id">The Pandit.</param>
/// <param name="LegalName">The full name. Only here.</param>
/// <param name="Profile">The profile.</param>
/// <param name="Provider">Active or inactive, with a version of its own.</param>
/// <param name="Verification">Checks by Dharma. No certificate and no accreditation.</param>
/// <param name="Missing">What still stands in the way: <c>provider_inactive</c>, <c>not_verified</c>, <c>no_active_member</c>.</param>
/// <param name="CreatedAtUtc">When an administrator created it.</param>
/// <param name="Version">For decisions about the verification.</param>
public sealed record AdminPanditDto(
    Guid Id, string LegalName, PanditProfileDto Profile, AdminPanditProviderDto Provider, AdminPanditVerificationDto Verification, IReadOnlyList<string> Missing, DateTimeOffset CreatedAtUtc, string Version)
{
    internal static AdminPanditDto Of(PanditOverview pandit)
    {
        var (details, provider, verification) = (pandit.Details, pandit.Details.Provider, pandit.Details.Verification);
        return new AdminPanditDto(details.Id, pandit.LegalName, PanditProfileDto.Of(details.Profile),
            new AdminPanditProviderDto(provider.OrganizationId, PanditCodes.Of(provider.Status),
                provider.Deactivation is { } end ? new(end.Code, end.Note, end.DeactivatedAtUtc, end.DeactivatedByUserId) : null, PanditETag.Provider(details.ProviderVersion)),
            new AdminPanditVerificationDto(PanditCodes.Of(verification.Status), verification.VerifiedAtUtc, verification.VerifiedByUserId), pandit.Missing, details.CreatedAtUtc, PanditETag.Pandit(details.Version));
    }
}

public sealed record PanditCheckDto(string Check, bool Passed);

/// <param name="Number">1 for the submission, then without a gap.</param>
/// <param name="FromStatus">Null for the submission.</param>
/// <param name="ToStatus">The status since then.</param>
/// <param name="Reason">Of a rejection or revocation.</param>
/// <param name="Note">Internal.</param>
/// <param name="Checks">What was checked for this decision.</param>
/// <param name="DecidedByUserId">The administrator.</param>
/// <param name="AtUtc">When.</param>
public sealed record PanditVerificationStepDto(int Number, string? FromStatus, string ToStatus, string? Reason, string? Note, IReadOnlyList<PanditCheckDto> Checks, Guid DecidedByUserId, DateTimeOffset AtUtc)
{
    internal static PanditVerificationStepDto Of(VerificationStep step) => new(step.Number, step.From is { } from ? PanditCodes.Of(from) : null, PanditCodes.Of(step.To), step.ReasonCode, step.Note,
        [.. step.Checks.Select(result => new PanditCheckDto(PanditCodes.Of(result.Check), result.Passed))], step.DecidedByUserId, step.AtUtc);
}

/// <param name="Id">The membership.</param>
/// <param name="UserId">The linked account.</param>
/// <param name="Status"><c>active</c> or <c>revoked</c>.</param>
/// <param name="AccountIsActive">Whether the account can sign in at all.</param>
/// <param name="Version">For revoking and restoring.</param>
public sealed record PanditMemberDto(Guid Id, Guid UserId, string Status, bool AccountIsActive, string Version)
{
    internal static PanditMemberDto Of(PanditMember member) => new(member.Id, member.UserId, member.IsActive ? "active" : "revoked", member.AccountIsActive, PanditETag.Member(member.Version));
}

/// <param name="Previous">The membership that was revoked.</param>
/// <param name="Current">The active one, with its version.</param>
public sealed record PanditAccountReplacementDto(PanditMemberDto Previous, PanditMemberDto Current)
{
    internal static PanditAccountReplacementDto Of(PanditAccountReplacement replacement) => new(PanditMemberDto.Of(replacement.Previous), PanditMemberDto.Of(replacement.Current));
}

/// <summary>One line of the list, without the legal name.</summary>
/// <param name="Id">The Pandit.</param>
/// <param name="DisplayName">As customers will know the Pandit.</param>
/// <param name="City">Where the Pandit works from.</param>
/// <param name="State">Its state.</param>
/// <param name="ProviderStatus"><c>inactive</c> or <c>active</c>.</param>
/// <param name="VerificationStatus"><c>pending</c>, <c>verified</c>, <c>rejected</c> or <c>revoked</c>.</param>
/// <param name="Missing">As in the details.</param>
/// <param name="CreatedAtUtc">When an administrator created it.</param>
public sealed record AdminPanditListItemDto(Guid Id, string DisplayName, string City, string State, string ProviderStatus, string VerificationStatus, IReadOnlyList<string> Missing, DateTimeOffset CreatedAtUtc)
{
    internal static AdminPanditListItemDto Of(PanditListItem item) => new(item.Details.Id, item.Details.Profile.DisplayName, item.Details.Profile.City, item.Details.Profile.State,
        PanditCodes.Of(item.Details.Provider.Status), PanditCodes.Of(item.Details.Verification.Status), item.Missing, item.Details.CreatedAtUtc);
}

public sealed record AdminPanditPageDto(IReadOnlyList<AdminPanditListItemDto> Items, int Page, int PageSize, int TotalCount)
{
    internal static AdminPanditPageDto Of(PanditSearchPage page) => new([.. page.Items.Select(AdminPanditListItemDto.Of)], page.Page, page.PageSize, page.TotalCount);
}

/// <summary>What a Pandit sees of the own provider: the present states, without reasons, notes, checks or administrators.</summary>
/// <param name="Id">The Pandit.</param>
/// <param name="Profile">The profile.</param>
/// <param name="ProviderStatus"><c>inactive</c> or <c>active</c>.</param>
/// <param name="VerificationStatus"><c>pending</c>, <c>verified</c>, <c>rejected</c> or <c>revoked</c>.</param>
/// <param name="MembershipStatus">Always <c>active</c>: without an active membership there is no answer.</param>
/// <param name="Missing">As for administrators.</param>
public sealed record PartnerPanditDto(Guid Id, PanditProfileDto Profile, string ProviderStatus, string VerificationStatus, string MembershipStatus, IReadOnlyList<string> Missing)
{
    internal static PartnerPanditDto Of(PanditOverview pandit) => new(pandit.Details.Id, PanditProfileDto.Of(pandit.Details.Profile), PanditCodes.Of(pandit.Details.Provider.Status),
        PanditCodes.Of(pandit.Details.Verification.Status), "active", pandit.Missing);
}
