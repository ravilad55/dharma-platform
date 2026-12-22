using Dharma.Admin.Api.Authorization;
using Dharma.Order.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Order actions of administrators, in every shop (doc 28 §20, 28-B §8). The route names no shop: the action reads it from the
/// order and locks it first. Every action needs <c>Idempotency-Key</c> and <c>If-Match</c> with the order's version. Dispatching and
/// cancelling also settle the reserved stock.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1/admin/orders/{orderId:guid}")]
[OrderBindingErrors]
public sealed class AdminOrdersController(IOrderActionService orders) : ControllerBase
{
    private OrderActionAccess Access => OrderActionAccess.Administrator(this.Actor());

    /// <summary>The order with the customer's delivery contact and address, and its version as ETag.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(StaffOrderDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Get(Guid orderId, CancellationToken cancellationToken) =>
        OrderEndpoint.GetAsync(this, () => orders.GetAsync(Access, orderId, cancellationToken));

    [HttpPost("confirm")]
    [ProducesResponseType(typeof(OrderActionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Confirm(Guid orderId, [FromHeader(Name = "If-Match")] string? ifMatch,
        [FromHeader(Name = OrderEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        OrderEndpoint.ActAsync(this, () => orders.ConfirmAsync(Access, orderId, ifMatch, idempotencyKey, cancellationToken));

    [HttpPost("start-processing")]
    [ProducesResponseType(typeof(OrderActionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> StartProcessing(Guid orderId, [FromHeader(Name = "If-Match")] string? ifMatch,
        [FromHeader(Name = OrderEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        OrderEndpoint.ActAsync(this, () => orders.StartProcessingAsync(Access, orderId, ifMatch, idempotencyKey, cancellationToken));

    [HttpPost("ready")]
    [ProducesResponseType(typeof(OrderActionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Ready(Guid orderId, [FromHeader(Name = "If-Match")] string? ifMatch,
        [FromHeader(Name = OrderEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        OrderEndpoint.ActAsync(this, () => orders.MarkReadyAsync(Access, orderId, ifMatch, idempotencyKey, cancellationToken));

    /// <summary>The whole order leaves the shop: its reserved units come off the stock. No body. A second dispatch with another key answers 409.</summary>
    [HttpPost("dispatch")]
    [ProducesResponseType(typeof(OrderActionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Dispatch(Guid orderId, [FromHeader(Name = "If-Match")] string? ifMatch,
        [FromHeader(Name = OrderEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        OrderEndpoint.ActAsync(this, () => orders.DispatchAsync(Access, orderId, ifMatch, idempotencyKey, cancellationToken));

    /// <summary>The parcel was handed over. Final. No body, no change of stock, and nothing about payment. An order already delivered answers 200 unchanged.</summary>
    [HttpPost("deliver")]
    [ProducesResponseType(typeof(OrderActionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Deliver(Guid orderId, [FromHeader(Name = "If-Match")] string? ifMatch,
        [FromHeader(Name = OrderEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        OrderEndpoint.ActAsync(this, () => orders.DeliverAsync(Access, orderId, ifMatch, idempotencyKey, cancellationToken));

    [HttpPost("cancel")]
    [ProducesResponseType(typeof(OrderActionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Cancel(Guid orderId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] OrderCancellationRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, [FromHeader(Name = OrderEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        OrderEndpoint.ActAsync(this, () => orders.CancelAsync(Access, orderId, (request ?? new OrderCancellationRequest(null, null)).ToInput(), ifMatch, idempotencyKey, cancellationToken));
}
