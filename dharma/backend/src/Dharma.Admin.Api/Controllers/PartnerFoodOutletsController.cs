using Dharma.Admin.Api.Authorization;
using Dharma.Restaurant.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// One food outlet for its owner and assigned staff (doc 29 §13). The business is read from the outlet, never from the request. An outlet the caller does
/// not reach answers 404 <c>outlet_not_found</c>, exactly like an unknown one; a reachable one for which the role is not enough 403
/// <c>permission_denied</c>. Kitchen staff only look, pause and resume. Activating, archiving, licences, name and address belong to administrators.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.FoodPartner)]
[Route("api/v1/partner/food/outlets/{outletId:guid}")]
[FoodBindingErrors]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
public sealed class PartnerFoodOutletsController(IFoodOutletService outlets, TimeProvider clock) : ControllerBase
{
    /// <summary>Always a member here, also if the account is an administrator.</summary>
    private FoodCaller Caller => new(this.Actor(), IsAdministrator: false);

    [HttpGet]
    [ProducesResponseType(typeof(PartnerFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Get(Guid outletId, CancellationToken cancellationToken) =>
        ChangeAsync(async () => await outlets.GetAsync(Caller, outletId, cancellationToken) ?? throw FoodEndpoint.OutletNotFound());

    /// <summary>Contact phone and description. Name, address and time zone are changed by administrators.</summary>
    [HttpPut("contact")]
    [ProducesResponseType(typeof(PartnerFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> UpdateContact(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodOutletContactRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => outlets.UpdateContactAsync(Caller, outletId, request?.ContactPhone!, request?.Description, ifMatch, cancellationToken));

    /// <summary>At least one service. A cloud kitchen has no dine-in (400 <c>cloud_kitchen_dine_in</c>).</summary>
    [HttpPut("services")]
    [ProducesResponseType(typeof(PartnerFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SetServices(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodServicesRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() =>
        {
            var (dineIn, takeaway, delivery) = (request ?? new(null, null, null)).ToInput();
            return outlets.SetServicesAsync(Caller, outletId, dineIn, takeaway, delivery, ifMatch, cancellationToken);
        });

    /// <summary>Replaces the whole week.</summary>
    [HttpPut("hours")]
    [ProducesResponseType(typeof(PartnerFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SetHours(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodHoursRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => outlets.SetHoursAsync(Caller, outletId, (request ?? new(Periods: null)).ToInput(), ifMatch, cancellationToken));

    /// <summary>
    /// Replaces the whole list of PIN codes to which the outlet delivers: at most 200, each with six digits and not twice. Administrators only see it. It may be
    /// set before delivery is offered.
    /// </summary>
    [HttpPut("delivery-area")]
    [ProducesResponseType(typeof(PartnerFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SetDeliveryArea(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodDeliveryAreaRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => outlets.SetDeliveryAreaAsync(this.Actor(), outletId, request?.PostalCodes ?? throw FoodException.InvalidField("postalCodes"), ifMatch, cancellationToken));

    /// <summary>
    /// Minimum order, flat delivery fee and collection instructions, always all three. Administrators only see them. Customers get them with their next quote; orders
    /// that exist do not change.
    /// </summary>
    [HttpPut("order-terms")]
    [ProducesResponseType(typeof(PartnerFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SetOrderTerms(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodOrderTermsRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => outlets.SetOrderTermsAsync(this.Actor(), outletId, request?.MinimumOrderMinor ?? throw FoodException.InvalidField("minimumOrderMinor"),
            request.DeliveryFeeMinor ?? throw FoodException.InvalidField("deliveryFeeMinor"), request.CollectionInstructions, ifMatch, cancellationToken));

    /// <summary>Whether customers may pay in cash, and up to which total. Off until somebody turns it on. Orders that exist do not change.</summary>
    [HttpPut("cash-on-delivery")]
    [ProducesResponseType(typeof(PartnerFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SetCashTerms(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodCashTermsRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => outlets.SetCashTermsAsync(this.Actor(), outletId, request?.Enabled ?? throw FoodException.InvalidField("enabled"), request.MaximumMinor, ifMatch, cancellationToken));

    [HttpPost("closures")]
    [ProducesResponseType(typeof(PartnerFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> AddClosure(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodClosureRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => outlets.AddClosureAsync(Caller, outletId, FoodRequest.Instant(request?.StartsAt, "startsAt"), FoodRequest.Instant(request?.EndsAt, "endsAt"), request?.Reason, ifMatch, cancellationToken));

    [HttpPost("closures/{closureId:guid}/cancel")]
    [ProducesResponseType(typeof(PartnerFoodOutletDto), StatusCodes.Status200OK)]
    public Task<IActionResult> CancelClosure(Guid outletId, Guid closureId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => outlets.CancelClosureAsync(Caller, outletId, closureId, ifMatch, cancellationToken));

    /// <summary>
    /// <c>until</c> is optional: without it, the outlet is paused until somebody resumes. <c>If-Match</c> is <c>pause.version</c> of the outlet. If somebody else was
    /// faster, 412 with the pause as it is in <c>currentPause</c>.
    /// </summary>
    [HttpPost("pause")]
    [ProducesResponseType(typeof(FoodPauseDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Pause(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodPauseRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangePauseAsync(() => outlets.PauseAsync(Caller, outletId, request?.Until is null ? null : FoodRequest.Instant(request.Until, "until"), ifMatch, cancellationToken));

    [HttpPost("resume")]
    [ProducesResponseType(typeof(FoodPauseDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Resume(Guid outletId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangePauseAsync(() => outlets.ResumeAsync(Caller, outletId, ifMatch, cancellationToken));

    private Task<IActionResult> ChangeAsync(Func<Task<FoodOutletDetails>> change) =>
        this.RunAsync(clock, async () => PartnerFoodOutletDto.Of(await change(), clock.GetUtcNow()), outlet => outlet.Version);

    private Task<IActionResult> ChangePauseAsync(Func<Task<FoodPauseDetails>> change) =>
        this.RunAsync(clock, async () => FoodPauseDto.Of(await change(), clock.GetUtcNow()), pause => pause.Version);
}
