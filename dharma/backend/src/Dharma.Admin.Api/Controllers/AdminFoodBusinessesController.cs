using Dharma.Admin.Api.Authorization;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Applications and food businesses, ADMIN only (doc 29 §13). Every change except a new application needs <c>If-Match</c>: missing 428
/// <c>precondition_required</c>, of another resource 400 <c>if_match_invalid</c>, outdated 412 <c>version_mismatch</c>. A decision the status does not
/// allow is 409, for example <c>business_status_conflict</c>. Every change is audited in its own transaction.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1/admin/food/businesses")]
[FoodBindingErrors]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
public sealed class AdminFoodBusinessesController(IFoodBusinessService businesses, IFoodOutletService outlets, TimeProvider clock) : ControllerBase
{
    /// <summary>
    /// Oldest application first. <c>status</c>: <c>pending_approval</c>, <c>approved</c>, <c>suspended</c> or <c>rejected</c>; <c>archived</c>: only archived ones instead
    /// of only the others; <c>page</c> and <c>pageSize</c> (1–100).
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(AdminFoodBusinessPageDto), StatusCodes.Status200OK)]
    public Task<IActionResult> List([FromQuery] string? status, [FromQuery] bool archived = false, [FromQuery] int page = 1, [FromQuery] int pageSize = FoodBusinessQuery.DefaultPageSize,
        CancellationToken cancellationToken = default) =>
        this.RunAsync(clock, async () => AdminFoodBusinessPageDto.Of(await businesses.ListAsync(FoodBusinessQuery.Create(status, archived, page, pageSize), cancellationToken)));

    /// <summary>Businesses without an owner who can sign in, worked out from the memberships each time.</summary>
    [HttpGet("without-owner")]
    [ProducesResponseType(typeof(IReadOnlyList<FoodOwnerAlertDto>), StatusCodes.Status200OK)]
    public Task<IActionResult> ListWithoutOwner(CancellationToken cancellationToken) =>
        this.RunAsync<IReadOnlyList<FoodOwnerAlertDto>>(clock, async () => [.. (await businesses.ListNeedingAnOwnerAsync(cancellationToken)).Select(alert => new FoodOwnerAlertDto(alert.BusinessId, OwnerAlert.Code))]);

    [HttpGet("{businessId:guid}")]
    [ProducesResponseType(typeof(AdminFoodBusinessDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Get(Guid businessId, CancellationToken cancellationToken) =>
        this.RunAsync(clock, async () => await WithNamesAsync(await businesses.GetAsync(businessId, cancellationToken) ?? throw FoodEndpoint.BusinessNotFound(), cancellationToken), business => business.Version);

    /// <summary>An application on behalf of its first owner, an existing and active account.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(AdminFoodBusinessDto), StatusCodes.Status201Created)]
    public Task<IActionResult> Create([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodAdminApplicationRequest? request, CancellationToken cancellationToken) =>
        this.RunAsync(clock, async () => await WithNamesAsync(await businesses.CreateAsync(this.Actor(), (request ?? new(null, null, null, null, null, null, null)).ToInput(), cancellationToken), cancellationToken),
            business => business.Version, business => $"/api/v1/admin/food/businesses/{business.Id}");

    /// <summary>Replaces contact and tax number.</summary>
    [HttpPut("{businessId:guid}/profile")]
    [ProducesResponseType(typeof(AdminFoodBusinessDto), StatusCodes.Status200OK)]
    public Task<IActionResult> UpdateProfile(Guid businessId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodBusinessProfileRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => businesses.UpdateProfileAsync(this.Actor(), businessId, (request ?? new(null, null, null)).ToInput(), ifMatch, cancellationToken), cancellationToken);

    /// <summary>The names have a version of their own: <c>names.version</c> of the business.</summary>
    [HttpPut("{businessId:guid}/names")]
    [ProducesResponseType(typeof(FoodNamesDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Rename(Guid businessId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodNamesRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        this.RunAsync(clock, async () => FoodNamesDto.Of(await businesses.RenameAsync(this.Actor(), businessId, request?.LegalName!, request?.DisplayName!, ifMatch, cancellationToken)), names => names.Version);

    /// <summary>Needs an owner who can sign in (409 <c>business_owner_required</c>).</summary>
    [HttpPost("{businessId:guid}/approve")]
    [ProducesResponseType(typeof(AdminFoodBusinessDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Approve(Guid businessId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => businesses.ApproveAsync(this.Actor(), businessId, ifMatch, cancellationToken), cancellationToken);

    /// <summary>
    /// Final. Reasons: <c>not_vegetarian</c>, <c>licence_invalid</c>, <c>documents_incomplete</c>, <c>duplicate_application</c>, <c>not_eligible</c> or <c>other</c>, which needs
    /// a note (400 <c>internal_note_required</c>). The applicant sees the reason, never the note.
    /// </summary>
    [HttpPost("{businessId:guid}/reject")]
    [ProducesResponseType(typeof(AdminFoodBusinessDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Reject(Guid businessId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodDecisionRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => businesses.RejectAsync(this.Actor(), businessId, FoodCodes.Require<RejectionReason>(request?.Reason, DecisionCodes.Of, "reason"), request?.Note, ifMatch, cancellationToken), cancellationToken);

    /// <summary>None of its outlets takes orders until it is reinstated.</summary>
    [HttpPost("{businessId:guid}/suspend")]
    [ProducesResponseType(typeof(AdminFoodBusinessDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Suspend(Guid businessId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => businesses.SuspendAsync(this.Actor(), businessId, ifMatch, cancellationToken), cancellationToken);

    [HttpPost("{businessId:guid}/reinstate")]
    [ProducesResponseType(typeof(AdminFoodBusinessDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Reinstate(Guid businessId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => businesses.ReinstateAsync(this.Actor(), businessId, ifMatch, cancellationToken), cancellationToken);

    /// <summary>Final. Reasons: <c>withdrawn</c>, <c>rejected</c>, <c>business_closed</c> or <c>other</c> (needs a note). All outlets must be archived before.</summary>
    [HttpPost("{businessId:guid}/archive")]
    [ProducesResponseType(typeof(AdminFoodBusinessDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Archive(Guid businessId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodDecisionRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => businesses.ArchiveAsync(this.Actor(), businessId, FoodCodes.Require<ArchiveReason>(request?.Reason, DecisionCodes.Of, "reason"), request?.Note, ifMatch, cancellationToken), cancellationToken);

    /// <summary>All outlets by name, also archived ones.</summary>
    [HttpGet("{businessId:guid}/outlets")]
    [ProducesResponseType(typeof(IReadOnlyList<FoodOutletListItemDto>), StatusCodes.Status200OK)]
    public Task<IActionResult> ListOutlets(Guid businessId, CancellationToken cancellationToken) =>
        this.RunAsync<IReadOnlyList<FoodOutletListItemDto>>(clock, async () =>
            [.. (await businesses.ListOutletsAsync(businessId, cancellationToken) ?? throw FoodEndpoint.BusinessNotFound()).Select(outlet => FoodOutletListItemDto.Of(outlet, clock.GetUtcNow()))]);

    /// <summary>Starts as <c>draft</c>.</summary>
    [HttpPost("{businessId:guid}/outlets")]
    [ProducesResponseType(typeof(AdminFoodOutletDto), StatusCodes.Status201Created)]
    public Task<IActionResult> CreateOutlet(Guid businessId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodOutletRequest? request, CancellationToken cancellationToken) =>
        this.RunAsync(clock, async () =>
        {
            var input = request ?? throw FoodException.InvalidField("kind");
            return AdminFoodOutletDto.Of(await outlets.CreateAsync(this.Actor(), businessId, input.ToKind(), input.ToProfile(), input.TimeZoneId!, cancellationToken), clock.GetUtcNow());
        }, outlet => outlet.Version, outlet => $"/api/v1/admin/food/outlets/{outlet.Id}");

    private Task<IActionResult> ChangeAsync(Func<Task<FoodBusinessDetails>> change, CancellationToken cancellationToken) =>
        this.RunAsync(clock, async () => await WithNamesAsync(await change(), cancellationToken), business => business.Version);

    private async Task<AdminFoodBusinessDto> WithNamesAsync(FoodBusinessDetails details, CancellationToken cancellationToken) =>
        AdminFoodBusinessDto.Of(details, await businesses.GetOrganizationAsync(details.Business.Id, cancellationToken) ?? throw FoodEndpoint.BusinessNotFound());
}
