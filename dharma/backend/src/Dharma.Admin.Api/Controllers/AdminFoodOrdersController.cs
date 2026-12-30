using Dharma.Admin.Api.Authorization;
using Dharma.Admin.Api.Food;
using Dharma.Restaurant.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Dharma.Admin.Api.Controllers;

/// <summary>Food orders for administrators, who only look (doc 38 §3). The outlets work with them.</summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[EnableRateLimiting(FoodOrderLimits.Policy)]
[Route("api/v1/admin/food/orders")]
[FoodBindingErrors]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
public sealed class AdminFoodOrdersController(IFoodPartnerOrderService orders, TimeProvider clock) : ControllerBase
{
    /// <summary>No names of customers.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(PartnerFoodOrderPage), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> List([FromQuery] Guid? businessId, [FromQuery] FoodOrderListRequest request, CancellationToken cancellationToken) =>
        this.RunAsync(clock, () => orders.SearchAsync(businessId, request.ToQuery(), cancellationToken));

    [HttpGet("{orderId:guid}")]
    [ProducesResponseType(typeof(PartnerFoodOrder), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Get(Guid orderId, CancellationToken cancellationToken) => this.RunAsync(clock,
        async () => await orders.FindAsync(orderId, cancellationToken) ?? throw new FoodException(FoodOrderStepErrors.NotFound, StatusCodes.Status404NotFound, "The order was not found.", audited: false), order => order.Version);
}
