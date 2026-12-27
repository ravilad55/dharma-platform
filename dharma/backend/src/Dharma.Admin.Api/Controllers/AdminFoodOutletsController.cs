using Dharma.Admin.Api.Authorization;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Food outlets and their FSSAI licences, ADMIN only (doc 29 §13). Every change needs <c>If-Match</c> with the outlet's version; pause and resume need
/// the version of the pause. An outdated pause request is 412 with the pause as it is in <c>currentPause</c>.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1/admin/food/outlets/{outletId:guid}")]
[FoodBindingErrors]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
public sealed class AdminFoodOutletsController(IFoodOutletService outlets, TimeProvider clock) : ControllerBase
{
    private FoodCaller Caller => new(this.Actor(), IsAdministrator: true);

    [HttpGet]
    [ProducesResponseType(typeof(AdminFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Get(Guid outletId, CancellationToken cancellationToken) =>
        ChangeAsync(async () => await outlets.GetAsync(Caller, outletId, cancellationToken) ?? throw FoodEndpoint.OutletNotFound());

    /// <summary>Replaces the whole profile with name, address and time zone. The kind never changes.</summary>
    [HttpPut]
    [ProducesResponseType(typeof(AdminFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Update(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodOutletProfileRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() =>
        {
            var input = request ?? throw FoodException.InvalidField("name");
            return outlets.UpdateAsync(this.Actor(), outletId, input.ToProfile(), input.TimeZoneId!, ifMatch, cancellationToken);
        });

    /// <summary>At least one service. A cloud kitchen has no dine-in (400 <c>cloud_kitchen_dine_in</c>).</summary>
    [HttpPut("services")]
    [ProducesResponseType(typeof(AdminFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SetServices(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodServicesRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() =>
        {
            var (dineIn, takeaway, delivery) = (request ?? new(null, null, null)).ToInput();
            return outlets.SetServicesAsync(Caller, outletId, dineIn, takeaway, delivery, ifMatch, cancellationToken);
        });

    /// <summary>Replaces the whole week.</summary>
    [HttpPut("hours")]
    [ProducesResponseType(typeof(AdminFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SetHours(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodHoursRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => outlets.SetHoursAsync(Caller, outletId, (request ?? new(Periods: null)).ToInput(), ifMatch, cancellationToken));

    [HttpPost("closures")]
    [ProducesResponseType(typeof(AdminFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> AddClosure(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodClosureRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => outlets.AddClosureAsync(Caller, outletId, FoodRequest.Instant(request?.StartsAt, "startsAt"), FoodRequest.Instant(request?.EndsAt, "endsAt"), request?.Reason, ifMatch, cancellationToken));

    [HttpPost("closures/{closureId:guid}/cancel")]
    [ProducesResponseType(typeof(AdminFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> CancelClosure(Guid outletId, Guid closureId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => outlets.CancelClosureAsync(Caller, outletId, closureId, ifMatch, cancellationToken));

    /// <summary><c>until</c> is optional: without it, the outlet is paused until somebody resumes.</summary>
    [HttpPost("pause")]
    [ProducesResponseType(typeof(FoodPauseDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Pause(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodPauseRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangePauseAsync(() => outlets.PauseAsync(Caller, outletId, request?.Until is null ? null : FoodRequest.Instant(request.Until, "until"), ifMatch, cancellationToken));

    [HttpPost("resume")]
    [ProducesResponseType(typeof(FoodPauseDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Resume(Guid outletId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangePauseAsync(() => outlets.ResumeAsync(Caller, outletId, ifMatch, cancellationToken));

    /// <summary>Needs an approved business, a verified licence in force, services and opening hours. What is missing is the code of the 409.</summary>
    [HttpPost("activate")]
    [ProducesResponseType(typeof(AdminFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Activate(Guid outletId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => outlets.ActivateAsync(this.Actor(), outletId, ifMatch, cancellationToken));

    [HttpPost("deactivate")]
    [ProducesResponseType(typeof(AdminFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Deactivate(Guid outletId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => outlets.DeactivateAsync(this.Actor(), outletId, ifMatch, cancellationToken));

    /// <summary>Final. Reasons as for a business.</summary>
    [HttpPost("archive")]
    [ProducesResponseType(typeof(AdminFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Archive(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodDecisionRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => outlets.ArchiveAsync(this.Actor(), outletId, FoodCodes.Require<ArchiveReason>(request?.Reason, DecisionCodes.Of, "reason"), request?.Note, ifMatch, cancellationToken));

    /// <summary>Enters a licence for review. It replaces one that still waits, and has no effect on orders before it is accepted.</summary>
    [HttpPost("licence/submit")]
    [ProducesResponseType(typeof(AdminFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SubmitLicence(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodLicenceRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => outlets.SubmitLicenceAsync(this.Actor(), outletId, request?.Number ?? throw FoodException.InvalidField("number"), FoodRequest.Date(request.ExpiresOn, "expiresOn"), ifMatch, cancellationToken));

    /// <summary>After the comparison with the official register. The administrator who submitted it may also accept it; both are recorded.</summary>
    [HttpPost("licence/accept")]
    [ProducesResponseType(typeof(AdminFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> AcceptLicence(Guid outletId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => outlets.AcceptLicenceAsync(this.Actor(), outletId, ifMatch, cancellationToken));

    /// <summary>
    /// Reasons: <c>licence_not_found</c>, <c>licence_details_mismatch</c>, <c>licence_not_in_force</c> or <c>licence_expired</c>. A licence verified earlier keeps its
    /// effect.
    /// </summary>
    [HttpPost("licence/refuse")]
    [ProducesResponseType(typeof(AdminFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> RefuseLicence(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodLicenceRefusalRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => outlets.RefuseLicenceAsync(this.Actor(), outletId, FoodCodes.Require<LicenceRefusalReason>(request?.Reason, LicenceRefusal.CodeOf, "reason"), ifMatch, cancellationToken));

    private Task<IActionResult> ChangeAsync(Func<Task<FoodOutletDetails>> change) =>
        this.RunAsync(clock, async () => AdminFoodOutletDto.Of(await change(), clock.GetUtcNow()), outlet => outlet.Version);

    private Task<IActionResult> ChangePauseAsync(Func<Task<FoodPauseDetails>> change) =>
        this.RunAsync(clock, async () => FoodPauseDto.Of(await change(), clock.GetUtcNow()), pause => pause.Version);
}
