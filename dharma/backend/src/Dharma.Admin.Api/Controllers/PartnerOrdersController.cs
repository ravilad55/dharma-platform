using Dharma.Admin.Api.Authorization;
using Dharma.Order.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Order actions of a shop owner, in the shop of the route only (doc 28 §20, 28-B §8). The action compares the shop with the signed-in
/// owner under the shop lock; the order must belong to it. Another owner's shop and a Dharma-operated shop answer 404 <c>shop_not_found</c>, an
/// order of another shop 404 <c>order_not_found</c>, and both are audited as <c>Denied</c>. Dispatching and cancelling also settle the reserved stock.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.PoojaShopOnly)]
[Route("api/v1/partner/shops/{shopId:guid}/orders/{orderId:guid}")]
[OrderBindingErrors]
public sealed class PartnerOrdersController(IOrderActionService orders) : ControllerBase
{
    private OrderActionAccess AccessTo(Guid shopId) => OrderActionAccess.ShopOwner(this.Actor(), shopId);

    /// <summary>The order with the customer's delivery contact and address, and its version as ETag.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(StaffOrderDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Get(Guid shopId, Guid orderId, CancellationToken cancellationToken) =>
        OrderEndpoint.GetAsync(this, () => orders.GetAsync(AccessTo(shopId), orderId, cancellationToken));

    [HttpPost("confirm")]
    [ProducesResponseType(typeof(OrderActionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Confirm(Guid shopId, Guid orderId, [FromHeader(Name = "If-Match")] string? ifMatch,
        [FromHeader(Name = OrderEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        OrderEndpoint.ActAsync(this, () => orders.ConfirmAsync(AccessTo(shopId), orderId, ifMatch, idempotencyKey, cancellationToken));

    [HttpPost("start-processing")]
    [ProducesResponseType(typeof(OrderActionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> StartProcessing(Guid shopId, Guid orderId, [FromHeader(Name = "If-Match")] string? ifMatch,
        [FromHeader(Name = OrderEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        OrderEndpoint.ActAsync(this, () => orders.StartProcessingAsync(AccessTo(shopId), orderId, ifMatch, idempotencyKey, cancellationToken));

    [HttpPost("ready")]
    [ProducesResponseType(typeof(OrderActionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Ready(Guid shopId, Guid orderId, [FromHeader(Name = "If-Match")] string? ifMatch,
        [FromHeader(Name = OrderEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        OrderEndpoint.ActAsync(this, () => orders.MarkReadyAsync(AccessTo(shopId), orderId, ifMatch, idempotencyKey, cancellationToken));

    /// <summary>The whole order leaves the shop: its reserved units come off the stock. No body. A second dispatch with another key answers 409.</summary>
    [HttpPost("dispatch")]
    [ProducesResponseType(typeof(OrderActionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Dispatch(Guid shopId, Guid orderId, [FromHeader(Name = "If-Match")] string? ifMatch,
        [FromHeader(Name = OrderEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        OrderEndpoint.ActAsync(this, () => orders.DispatchAsync(AccessTo(shopId), orderId, ifMatch, idempotencyKey, cancellationToken));

    /// <summary>The parcel was handed over. Final. No body, no change of stock, and nothing about payment. An order already delivered answers 200 unchanged.</summary>
    [HttpPost("deliver")]
    [ProducesResponseType(typeof(OrderActionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Deliver(Guid shopId, Guid orderId, [FromHeader(Name = "If-Match")] string? ifMatch,
        [FromHeader(Name = OrderEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        OrderEndpoint.ActAsync(this, () => orders.DeliverAsync(AccessTo(shopId), orderId, ifMatch, idempotencyKey, cancellationToken));

    [HttpPost("cancel")]
    [ProducesResponseType(typeof(OrderActionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Cancel(Guid shopId, Guid orderId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] OrderCancellationRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, [FromHeader(Name = OrderEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        OrderEndpoint.ActAsync(this, () => orders.CancelAsync(AccessTo(shopId), orderId, (request ?? new OrderCancellationRequest(null, null)).ToInput(), ifMatch, idempotencyKey, cancellationToken));
}
