using Dharma.Api.Authorization;
using Dharma.Api.Hosting;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Dharma.Order.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthorizationPolicies.CustomerOnly)]
[Route("api/v1/orders")]
public sealed class OrdersController(IOrderCheckoutService checkoutService, IOrderHistoryService orderHistoryService, IOrderActionService orderActions) : ControllerBase
{
    /// <summary>
    /// Creates an order from the customer's cart and reserves its stock (doc 28-C §7). Requires <c>Idempotency-Key</c>; a repetition returns the
    /// first answer. If products cannot be reserved, <c>items</c> in the problem names each of them.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(OrderCreatedDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Create(CreateOrderRequest request, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken cancellationToken)
    {
        try
        {
            var order = await checkoutService.CreateAsync(CustomerId(), request, idempotencyKey ?? string.Empty, this.GetAuditActor().CorrelationId, cancellationToken);
            return Created($"/api/v1/orders/{order.Id}", order);
        }
        catch (OrderCheckoutException exception) { return Problem(exception.Code, exception.Status, exception.Message, "Order creation could not be completed", exception.Shortages); }
        catch (CartRevalidationException exception) { return Problem(exception.Code, 409, exception.Message, "Order creation could not be completed"); }
    }

    [HttpGet]
    [ProducesResponseType(typeof(OrderHistoryPage), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetOrders([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken cancellationToken = default)
    {
        try
        {
            return Ok(await orderHistoryService.GetOrdersAsync(CustomerId(), OrderHistoryQuery.Create(page, pageSize), cancellationToken));
        }
        catch (OrderHistoryException exception) { return Problem(exception.Code, exception.Status, exception.Message, "Order history could not be retrieved"); }
    }

    [HttpGet("{orderId:guid}")]
    [ProducesResponseType(typeof(OrderDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetOrder(Guid orderId, CancellationToken cancellationToken)
    {
        try
        {
            var order = await orderHistoryService.GetOrderAsync(CustomerId(), orderId, cancellationToken);
            return order is null ? NotFound() : Ok(order);
        }
        catch (OrderHistoryException exception) { return Problem(exception.Code, exception.Status, exception.Message, "Order could not be retrieved"); }
    }

    /// <summary>
    /// The customer cancels their own order while it is still <c>Pending</c> (doc 28 §20, B4); never after confirmation (B1). Requires
    /// <c>Idempotency-Key</c>; a repetition returns the first answer. No body and no <c>If-Match</c>.
    /// </summary>
    [HttpPost("{orderId:guid}/cancel")]
    [ProducesResponseType(typeof(OrderActionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Cancel(Guid orderId, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken cancellationToken)
    {
        try
        {
            var result = await orderActions.CancelByCustomerAsync(OrderActionAccess.Customer(this.GetAuditActor()), orderId, idempotencyKey, cancellationToken);
            Response.Headers.ETag = $"\"{result.Version}\"";
            return Ok(result);
        }
        catch (OrderActionException exception) { return Problem(exception.Code, exception.Status, exception.Message, "Order cancellation could not be completed"); }
    }

    /// <summary>A product that could not be reserved. The client knows its name and price from the cart.</summary>
    private sealed record UnavailableItem(Guid ProductId, int RequestedQuantity, int AvailableQuantity);

    private ObjectResult Problem(string code, int status, string detail, string title, IReadOnlyList<OrderCheckoutShortage>? shortages = null)
    {
        var problem = new ProblemDetails { Status = status, Title = title, Detail = detail, Type = $"https://api.dharma.local/problems/{code}", Instance = HttpContext.Request.Path };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = HttpContext.TraceIdentifier;
        if (shortages is { Count: > 0 })
            problem.Extensions["items"] = shortages.Select(shortage => new UnavailableItem(shortage.ProductId, shortage.Requested, shortage.Available)).ToArray();
        return new ObjectResult(problem) { StatusCode = status, ContentTypes = ["application/problem+json"] };
    }

    private Guid CustomerId() => Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ? userId : throw new UnauthorizedAccessException("Authentication is required.");
}