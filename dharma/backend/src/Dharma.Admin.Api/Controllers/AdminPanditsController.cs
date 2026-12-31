using Dharma.Admin.Api.Authorization;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Pandits and their providers, ADMIN only. Only administrators create them. Every change except a new Pandit and a new link needs <c>If-Match</c>:
/// missing 428 <c>precondition_required</c>, of another resource 400 <c>if_match_invalid</c>, outdated 412 <c>version_mismatch</c>. A decision that the
/// status does not allow is 409. Every change is audited in its own transaction. Pandits of the old catalogue are 404 here.
/// <para>
/// A verification says what Dharma checked. It is no certificate and no accreditation. Never enter the number of an identity document: such
/// text is refused with 400 <c>private_data_not_allowed</c>.
/// </para>
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1/admin/pandits")]
[PanditBindingErrors]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
public sealed class AdminPanditsController(IPanditAdministrationService pandits) : ControllerBase
{
    /// <summary>
    /// The newest first. <c>search</c> looks in display name, city and state; <c>providerStatus</c>: <c>inactive</c> or <c>active</c>; <c>verificationStatus</c>: <c>pending</c>,
    /// <c>verified</c>, <c>rejected</c> or <c>revoked</c>; <c>page</c> and <c>pageSize</c> (1–100).
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(AdminPanditPageDto), StatusCodes.Status200OK)]
    public Task<IActionResult> List([FromQuery] string? search, [FromQuery] string? providerStatus, [FromQuery] string? verificationStatus, [FromQuery] int page = 1,
        [FromQuery] int pageSize = PanditSearch.DefaultPageSize, CancellationToken cancellationToken = default) =>
        this.RunPanditAsync(async () => AdminPanditPageDto.Of(await pandits.ListAsync(PanditSearch.Create(search, providerStatus, verificationStatus, page, pageSize), cancellationToken)));

    /// <summary>
    /// Starts inactive, with a pending verification and without an account. With an <c>Idempotency-Key</c>, a repetition of the same request returns the
    /// original answer and creates nothing; another request with that key is 409 <c>idempotency_conflict</c>. Without the header every request creates a Pandit.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(AdminPanditDto), StatusCodes.Status201Created)]
    public Task<IActionResult> Create([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PanditCreateRequest? request, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken) =>
        this.RunPanditAsync(async () => AdminPanditDto.Of(await pandits.CreateAsync(this.Actor(), (request ?? throw PanditException.InvalidField("legalName")).ToInput(), RequestedKey(idempotencyKey), cancellationToken)),
            pandit => pandit.Version, pandit => $"/api/v1/admin/pandits/{pandit.Id}");

    [HttpGet("{panditId:guid}")]
    [ProducesResponseType(typeof(AdminPanditDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Get(Guid panditId, CancellationToken cancellationToken) => AnswerAsync(() => pandits.GetAsync(panditId, cancellationToken));

    /// <summary>Replaces legal name and profile; <c>If-Match</c> is the version of the Pandit. Verification, provider and account stay as they are.</summary>
    [HttpPut("{panditId:guid}/profile")]
    [ProducesResponseType(typeof(AdminPanditDto), StatusCodes.Status200OK)]
    public Task<IActionResult> UpdateProfile(Guid panditId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PanditProfileRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => pandits.UpdateProfileAsync(this.Actor(), panditId, (request ?? throw PanditException.InvalidField("legalName")).ToInput(), ifMatch, cancellationToken));

    // ---- verification: If-Match is the version of the Pandit ----

    /// <summary>
    /// From <c>pending</c>. All four checks must be passed (400 <c>verification_checks_incomplete</c>) and an active account linked (409 <c>account_required</c>). An
    /// administrator whose account is or was linked to this Pandit is 403 <c>verification_own_profile</c>, also for the other decisions.
    /// </summary>
    [HttpPost("{panditId:guid}/verification/verify")]
    [ProducesResponseType(typeof(AdminPanditDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Verify(Guid panditId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PanditVerifyRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => pandits.VerifyAsync(this.Actor(), panditId, PanditRequest.Checks(request?.Checks), request?.Note, ifMatch, cancellationToken));

    /// <summary>
    /// From <c>pending</c>. Reasons: <c>identity_not_confirmed</c>, <c>phone_not_confirmed</c>, <c>conversation_not_satisfactory</c>, <c>reference_not_confirmed</c> or
    /// <c>other</c>, which needs a note (400 <c>internal_note_required</c>). Checks are optional.
    /// </summary>
    [HttpPost("{panditId:guid}/verification/reject")]
    [ProducesResponseType(typeof(AdminPanditDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Reject(Guid panditId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PanditRejectRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => pandits.RejectAsync(this.Actor(), panditId, PanditEndpoint.Require<VerificationRejectionReason>(request?.Reason, PanditCodes.Of, "reason"), PanditRequest.Checks(request?.Checks), request?.Note, ifMatch, cancellationToken));

    /// <summary>From <c>verified</c>. Reasons: <c>information_incorrect</c>, <c>quality_concern</c>, <c>requested_by_pandit</c> or <c>other</c> (needs a note). The provider keeps its own status.</summary>
    [HttpPost("{panditId:guid}/verification/revoke")]
    [ProducesResponseType(typeof(AdminPanditDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Revoke(Guid panditId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PanditDecisionRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => pandits.RevokeVerificationAsync(this.Actor(), panditId, PanditEndpoint.Require<VerificationRevocationReason>(request?.Reason, PanditCodes.Of, "reason"), request?.Note, ifMatch, cancellationToken));

    /// <summary>From <c>rejected</c> or <c>revoked</c> back to <c>pending</c>. Every check has to be performed again.</summary>
    [HttpPost("{panditId:guid}/verification/reopen")]
    [ProducesResponseType(typeof(AdminPanditDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Reopen(Guid panditId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PanditNoteRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => pandits.ReopenVerificationAsync(this.Actor(), panditId, request?.Note, ifMatch, cancellationToken));

    /// <summary>The whole history, the first step first. Nothing in it can be changed or removed.</summary>
    [HttpGet("{panditId:guid}/verifications")]
    [ProducesResponseType(typeof(IReadOnlyList<PanditVerificationStepDto>), StatusCodes.Status200OK)]
    public Task<IActionResult> ListVerifications(Guid panditId, CancellationToken cancellationToken) =>
        this.RunPanditAsync<IReadOnlyList<PanditVerificationStepDto>>(async () => [.. (await pandits.ListVerificationStepsAsync(panditId, cancellationToken)).Select(PanditVerificationStepDto.Of)]);

    // ---- active or inactive: If-Match is the version of the provider ----

    /// <summary>Needs <c>verified</c> (409 <c>verification_required</c>) and an active account (409 <c>account_required</c>). Customers still see nothing of it.</summary>
    [HttpPost("{panditId:guid}/activate")]
    [ProducesResponseType(typeof(AdminPanditDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Activate(Guid panditId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => pandits.ActivateAsync(this.Actor(), panditId, ifMatch, cancellationToken));

    /// <summary>Reasons: <c>requested_by_pandit</c>, <c>quality_concern</c> or <c>other</c> (needs a note). The verification stays as it is.</summary>
    [HttpPost("{panditId:guid}/deactivate")]
    [ProducesResponseType(typeof(AdminPanditDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Deactivate(Guid panditId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PanditDecisionRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => pandits.DeactivateAsync(this.Actor(), panditId, PanditEndpoint.Require<DeactivationReason>(request?.Reason, PanditCodes.Of, "reason"), request?.Note, ifMatch, cancellationToken));

    // ---- the account: If-Match is the version of the membership ----

    /// <summary>Also revoked memberships.</summary>
    [HttpGet("{panditId:guid}/members")]
    [ProducesResponseType(typeof(IReadOnlyList<PanditMemberDto>), StatusCodes.Status200OK)]
    public Task<IActionResult> ListMembers(Guid panditId, CancellationToken cancellationToken) =>
        this.RunPanditAsync<IReadOnlyList<PanditMemberDto>>(async () => [.. (await pandits.ListMembersAsync(panditId, cancellationToken)).Select(PanditMemberDto.Of)]);

    /// <summary>
    /// Links an existing, active account. 409: <c>member_exists</c>, <c>member_limit_reached</c> (one active account for each Pandit), <c>account_has_pandit</c>,
    /// <c>pandit_is_verified</c> (the checks belong to the earlier account) or <c>user_inactive</c>.
    /// </summary>
    [HttpPost("{panditId:guid}/members")]
    [ProducesResponseType(typeof(PanditMemberDto), StatusCodes.Status201Created)]
    public Task<IActionResult> LinkAccount(Guid panditId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PanditMemberRequest? request, CancellationToken cancellationToken) =>
        this.RunPanditAsync(async () => PanditMemberDto.Of(await pandits.LinkAccountAsync(this.Actor(), panditId, PanditRequest.UserId(request?.UserId), cancellationToken)),
            member => member.Version, _ => $"/api/v1/admin/pandits/{panditId}/members");

    /// <summary>Has effect with the next request of the account. While the provider is active it is 409 <c>provider_is_active</c>.</summary>
    [HttpPost("{panditId:guid}/members/{membershipId:guid}/revoke")]
    [ProducesResponseType(typeof(PanditMemberDto), StatusCodes.Status200OK)]
    public Task<IActionResult> RevokeMember(Guid panditId, Guid membershipId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        this.RunPanditAsync(async () => PanditMemberDto.Of(await pandits.RevokeMemberAsync(this.Actor(), panditId, membershipId, ifMatch, cancellationToken)), member => member.Version);

    /// <summary>With the same conditions as a new link.</summary>
    [HttpPost("{panditId:guid}/members/{membershipId:guid}/restore")]
    [ProducesResponseType(typeof(PanditMemberDto), StatusCodes.Status200OK)]
    public Task<IActionResult> RestoreMember(Guid panditId, Guid membershipId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        this.RunPanditAsync(async () => PanditMemberDto.Of(await pandits.RestoreMemberAsync(this.Actor(), panditId, membershipId, ifMatch, cancellationToken)), member => member.Version);

    /// <summary>
    /// Revokes this active membership and links another account in one step. The provider and the verification stay as they are. 409: <c>account_has_pandit</c>,
    /// <c>account_is_verifier</c> (the administrator who verified this Pandit), <c>member_active</c> (the same account), <c>member_revoked</c> or <c>user_inactive</c>.
    /// 403 <c>replacement_own_account</c>: an administrator who would move a verified Pandit to the own account.
    /// </summary>
    [HttpPost("{panditId:guid}/members/{membershipId:guid}/replace")]
    [ProducesResponseType(typeof(PanditAccountReplacementDto), StatusCodes.Status200OK)]
    public Task<IActionResult> ReplaceAccount(Guid panditId, Guid membershipId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PanditMemberRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch,
        CancellationToken cancellationToken) =>
        this.RunPanditAsync(async () => PanditAccountReplacementDto.Of(await pandits.ReplaceAccountAsync(this.Actor(), panditId, membershipId, PanditRequest.UserId(request?.UserId), ifMatch, cancellationToken)),
            replacement => replacement.Current.Version);

    /// <summary>An empty header is a mistake of the client, not a request without a key; ASP.NET binds both to null.</summary>
    private string? RequestedKey(string? key) => key ?? (Request.Headers.ContainsKey("Idempotency-Key") ? string.Empty : null);

    private Task<IActionResult> AnswerAsync(Func<Task<PanditOverview>> action) => this.RunPanditAsync(async () => AdminPanditDto.Of(await action()), pandit => pandit.Version);
}
