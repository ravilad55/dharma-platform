using Dharma.Admin.Api.Authorization;
using Dharma.Order.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Finds the orders of a shop owner's own shop, the one of the route (doc 28 §10.4). There is no shop filter. Another owner's shop, a
/// Dharma-operated shop and an unknown shop all answer 404 <c>shop_not_found</c>. Reads only, and holds no customer data. One order and its
/// actions are in <see cref="PartnerOrdersController"/>.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.PoojaShopOnly)]
[Route("api/v1/partner/shops/{shopId:guid}/orders")]
[OrderBindingErrors(Code = StaffOrderFilter.InvalidCode)]
public sealed class PartnerOrderListController(IStaffOrderQueryService orders) : ControllerBase
{
    private OrderActionAccess AccessTo(Guid shopId) => OrderActionAccess.ShopOwner(this.Actor(), shopId);

    /// <summary>Newest first, with the filters of the administrators' list except <c>shopId</c>.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(StaffOrderPage), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> List([FromRoute] Guid shopId, [FromQuery] string? search, [FromQuery] string[]? status, [FromQuery] string? from, [FromQuery] string? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = StaffOrderListQuery.DefaultPageSize, CancellationToken cancellationToken = default) =>
        OrderEndpoint.QueryAsync(this, () => orders.ListAsync(AccessTo(shopId),
            StaffOrderListQuery.Create(StaffOrderFilter.Create(search, status, from, to), page, pageSize), cancellationToken));

    /// <summary>The number of orders per status, with the filters of the list except <c>status</c>.</summary>
    [HttpGet("summary")]
    [ProducesResponseType(typeof(StaffOrderSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Summary([FromRoute] Guid shopId, [FromQuery] string? search, [FromQuery] string? from, [FromQuery] string? to,
        CancellationToken cancellationToken = default) =>
        OrderEndpoint.QueryAsync(this, () => orders.SummarizeAsync(AccessTo(shopId), StaffOrderFilter.Create(search, null, from, to), cancellationToken));
}
