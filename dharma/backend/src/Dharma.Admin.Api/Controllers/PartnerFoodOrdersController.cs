using Dharma.Admin.Api.Authorization;
using Dharma.Admin.Api.Food;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Food orders for the members of a business (doc 38). Every step has an endpoint of its own; there is none that sets a state. A step needs <c>If-Match</c> with the version of the order: whoever
/// has seen an older one gets 412 and must look again. The same step sent twice changes nothing the second time. Kitchen staff see no customer and no amount.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.FoodPartner)]
[EnableRateLimiting(FoodOrderLimits.Policy)]
[Route("api/v1/partner/food")]
[FoodBindingErrors]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
public sealed class PartnerFoodOrdersController(IFoodPartnerOrderService orders, TimeProvider clock) : ControllerBase
{
    private const string Order = "outlets/{outletId:guid}/orders/{orderId:guid}";

    /// <summary>Always a member here, also if the account is an administrator.</summary>
    private FoodCaller Caller => new(this.Actor(), IsAdministrator: false);

    /// <summary>The orders of all outlets that the caller reaches, or of one of them. Open orders come oldest first, everything else newest first.</summary>
    [HttpGet("businesses/{businessId:guid}/orders")]
    [ProducesResponseType(typeof(PartnerFoodOrderPage), StatusCodes.Status200OK)]
    public Task<IActionResult> List(Guid businessId, [FromQuery] FoodOrderListRequest request, CancellationToken cancellationToken) =>
        this.RunAsync(clock, () => orders.ListAsync(this.Actor().UserId, businessId, request.ToQuery(), cancellationToken));

    /// <summary>What the kitchen works with, oldest first, without customers and amounts for any role.</summary>
    [HttpGet("outlets/{outletId:guid}/kitchen")]
    [ProducesResponseType(typeof(KitchenBoard), StatusCodes.Status200OK)]
    public Task<IActionResult> Kitchen(Guid outletId, CancellationToken cancellationToken) => this.RunAsync(clock, () => orders.GetKitchenAsync(Caller, outletId, cancellationToken));

    [HttpGet(Order)]
    [ProducesResponseType(typeof(PartnerFoodOrder), StatusCodes.Status200OK)]
    public Task<IActionResult> Get(Guid outletId, Guid orderId, CancellationToken cancellationToken) => AnswerAsync(() => orders.GetAsync(Caller, outletId, orderId, cancellationToken));

    /// <summary>Only in time: afterwards 409 <c>food_order_accept_too_late</c>, and the order has ended.</summary>
    [HttpPost(Order + "/accept")]
    [ProducesResponseType(typeof(PartnerFoodOrder), StatusCodes.Status200OK)]
    public Task<IActionResult> Accept(Guid outletId, Guid orderId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        StepAsync(outletId, orderId, FoodOrderStep.Accept, null, ifMatch, cancellationToken);

    /// <summary>The reason is <c>too_busy</c>, <c>item_unavailable</c>, <c>closing_soon</c>, <c>cannot_deliver</c> or <c>other</c>, which needs a note.</summary>
    [HttpPost(Order + "/reject")]
    [ProducesResponseType(typeof(PartnerFoodOrder), StatusCodes.Status200OK)]
    public Task<IActionResult> Reject(Guid outletId, Guid orderId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodOrderStepRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch,
        CancellationToken cancellationToken) => StepAsync(outletId, orderId, FoodOrderStep.Reject, request, ifMatch, cancellationToken);

    [HttpPost(Order + "/start-preparing")]
    [ProducesResponseType(typeof(PartnerFoodOrder), StatusCodes.Status200OK)]
    public Task<IActionResult> StartPreparing(Guid outletId, Guid orderId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        StepAsync(outletId, orderId, FoodOrderStep.StartPreparing, null, ifMatch, cancellationToken);

    /// <summary>Takeaway only.</summary>
    [HttpPost(Order + "/ready-for-pickup")]
    [ProducesResponseType(typeof(PartnerFoodOrder), StatusCodes.Status200OK)]
    public Task<IActionResult> ReadyForPickup(Guid outletId, Guid orderId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        StepAsync(outletId, orderId, FoodOrderStep.ReadyForPickup, null, ifMatch, cancellationToken);

    /// <summary>Delivery only.</summary>
    [HttpPost(Order + "/ready-for-dispatch")]
    [ProducesResponseType(typeof(PartnerFoodOrder), StatusCodes.Status200OK)]
    public Task<IActionResult> ReadyForDispatch(Guid outletId, Guid orderId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        StepAsync(outletId, orderId, FoodOrderStep.ReadyForDispatch, null, ifMatch, cancellationToken);

    /// <summary>Delivery only. A note is possible and stays internal.</summary>
    [HttpPost(Order + "/dispatch")]
    [ProducesResponseType(typeof(PartnerFoodOrder), StatusCodes.Status200OK)]
    public Task<IActionResult> Dispatch(Guid outletId, Guid orderId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodOrderStepRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch,
        CancellationToken cancellationToken) => StepAsync(outletId, orderId, FoodOrderStep.Dispatch, request, ifMatch, cancellationToken);

    /// <summary>The customer has the order. It says nothing about cash.</summary>
    [HttpPost(Order + "/complete")]
    [ProducesResponseType(typeof(PartnerFoodOrder), StatusCodes.Status200OK)]
    public Task<IActionResult> Complete(Guid outletId, Guid orderId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodOrderStepRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch,
        CancellationToken cancellationToken) => StepAsync(outletId, orderId, FoodOrderStep.Complete, request, ifMatch, cancellationToken);

    /// <summary>After it was accepted. The reason is <c>customer_request</c>, <c>customer_unreachable</c>, <c>not_collected</c>, <c>cannot_fulfil</c> or <c>other</c>, which needs a note.</summary>
    [HttpPost(Order + "/cancel")]
    [ProducesResponseType(typeof(PartnerFoodOrder), StatusCodes.Status200OK)]
    public Task<IActionResult> Cancel(Guid outletId, Guid orderId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodOrderStepRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch,
        CancellationToken cancellationToken) => StepAsync(outletId, orderId, FoodOrderStep.Cancel, request, ifMatch, cancellationToken);

    private Task<IActionResult> StepAsync(Guid outletId, Guid orderId, FoodOrderStep step, FoodOrderStepRequest? request, string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => orders.TakeStepAsync(Caller, outletId, orderId, step, request ?? new FoodOrderStepRequest(), ifMatch, cancellationToken));

    private Task<IActionResult> AnswerAsync(Func<Task<PartnerFoodOrder>> action) => this.RunAsync(clock, action, order => order.Version);
}

/// <summary>The filters of a list of orders. Unknown values are 400.</summary>
/// <param name="Status">Codes, separated by commas.</param>
/// <param name="From">Received at this moment or later.</param>
/// <param name="To">Received before.</param>
public sealed record FoodOrderListRequest(Guid? OutletId, string? Status, string? Fulfilment, string? PaymentMethod, string? Reference, DateTimeOffset? From, DateTimeOffset? To, int? Page, int? PageSize)
{
    internal FoodOrderQuery ToQuery() => FoodOrderQuery.Create(OutletId, Status, Fulfilment, PaymentMethod, Reference, From, To, Page ?? 1, PageSize ?? FoodOrderQuery.DefaultPageSize);
}
