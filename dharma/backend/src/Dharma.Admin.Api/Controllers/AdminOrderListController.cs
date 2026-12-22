using Dharma.Admin.Api.Authorization;
using Dharma.Order.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Finds orders for administrators, in every shop or in one (doc 28 §10.4). Reads only, and holds no customer data. One order and its actions
/// are in <see cref="AdminOrdersController"/>. Invalid filters answer 400 <c>orders_query_invalid</c> with the fields in <c>errors</c>.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1/admin/orders")]
[OrderBindingErrors(Code = StaffOrderFilter.InvalidCode)]
public sealed class AdminOrderListController(IStaffOrderQueryService orders) : ControllerBase
{
    private OrderActionAccess Access => OrderActionAccess.Administrator(this.Actor());

    /// <summary>
    /// Newest first. <c>search</c> (part of the order number), <c>status</c> (status numbers, separated by commas or repeated), <c>from</c> (inclusive) and
    /// <c>to</c> (exclusive) for the time the order was placed, <c>shopId</c>, <c>page</c> and <c>pageSize</c> (1–100). An unknown shop gives an empty page.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(StaffOrderPage), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public Task<IActionResult> List([FromQuery] string? search, [FromQuery] string[]? status, [FromQuery] string? from, [FromQuery] string? to, [FromQuery] string? shopId,
        [FromQuery] int page = 1, [FromQuery] int pageSize = StaffOrderListQuery.DefaultPageSize, CancellationToken cancellationToken = default) =>
        OrderEndpoint.QueryAsync(this, () => orders.ListAsync(Access,
            StaffOrderListQuery.Create(StaffOrderFilter.Create(search, status, from, to, shopId), page, pageSize), cancellationToken));

    /// <summary>The number of orders per status, with the filters of the list except <c>status</c>.</summary>
    [HttpGet("summary")]
    [ProducesResponseType(typeof(StaffOrderSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Summary([FromQuery] string? search, [FromQuery] string? from, [FromQuery] string? to, [FromQuery] string? shopId,
        CancellationToken cancellationToken = default) =>
        OrderEndpoint.QueryAsync(this, () => orders.SummarizeAsync(Access, StaffOrderFilter.Create(search, null, from, to, shopId), cancellationToken));
}
