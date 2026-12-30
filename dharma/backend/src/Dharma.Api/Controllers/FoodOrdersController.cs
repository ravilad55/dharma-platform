using Dharma.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.Restaurant.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Api.Controllers;

/// <summary>The food orders of the signed-in customer (doc 34). They are not the orders of Pooja Samagri. Nothing here starts a payment.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.CustomerOnly)]
[Route("api/v1/food/orders")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
public sealed class FoodOrdersController(IFoodOrderService orders) : ControllerBase
{
    /// <summary>
    /// Places an order with the customer's current quote and empties the food cart. Requires <c>Idempotency-Key</c>; a repetition with the same key finds the same
    /// order. An online order waits for its payment and is not passed to the outlet.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(FoodOrderView), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Place(PlaceFoodOrder request, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken cancellationToken)
    {
        try
        {
            var actor = this.GetAuditActor();
            var order = await orders.PlaceAsync(actor.UserId, request, idempotencyKey, actor.CorrelationId, cancellationToken);
            return Created($"/api/v1/food/orders/{order.Id}", order);
        }
        catch (FoodCartException refusal) { return this.Problem(refusal.Code, refusal.Status, "Food order could not be placed", refusal.Message); }
    }

    /// <summary>The orders of this customer, the newest first, without address, phone number and dishes.</summary>
    /// <param name="page">From 1 on.</param>
    /// <param name="pageSize">1 to 50.</param>
    /// <param name="cancellationToken">Of the request.</param>
    [HttpGet]
    [ProducesResponseType(typeof(FoodOrderPage), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List([FromQuery] int page = 1, [FromQuery] int pageSize = FoodOrderPage.DefaultSize, CancellationToken cancellationToken = default) =>
        FoodOrderPage.IsValid(page, pageSize)
            ? Ok(await orders.ListAsync(this.GetAuditActor().UserId, page, pageSize, cancellationToken))
            : this.Problem("food_order_page_invalid", StatusCodes.Status400BadRequest, "Food orders could not be listed", $"Use a page from 1 on and 1 to {FoodOrderPage.MaxSize} orders per page.");

    /// <summary>One order of this customer. An order of somebody else is as unknown as one that never existed.</summary>
    [HttpGet("{orderId:guid}")]
    [ProducesResponseType(typeof(FoodOrderView), StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid orderId, CancellationToken cancellationToken) =>
        await orders.FindAsync(this.GetAuditActor().UserId, orderId, cancellationToken) is { } order ? Ok(order) : this.Problem("food_order_not_found", StatusCodes.Status404NotFound, "Food order was not found");
}
