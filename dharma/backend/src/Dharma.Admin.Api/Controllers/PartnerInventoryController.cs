using Dharma.Admin.Api.Authorization;
using Dharma.PoojaSamagri.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// The stock of a product in a shop the caller owns (doc 28 §10.2, step 2). The shop comes from the route and is compared with the signed-in
/// owner by the operation, under the shop lock, and by the query; the product must belong to it. Another owner's shop, a Dharma-operated
/// shop and a product of another shop all answer 404, like a missing one; a refused change is still audited as <c>Denied</c> by the
/// operation. Owners never see who made a change, only whether it was an administrator (D5).
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.PoojaShopOnly)]
[Route("api/v1/partner/shops/{shopId:guid}/inventory/{productId:guid}")]
[InventoryBindingErrors]
public sealed class PartnerInventoryController(IInventoryAdministrationService inventory, IInventoryQueryService queries) : ControllerBase
{
    private ProductAccess AccessTo(Guid shopId) => ProductAccess.ShopOwner(this.Actor(), shopId);

    /// <summary>The current stock. Its ETag is the version a stock count sends in <c>If-Match</c>; a product without opening stock has none.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(InventoryItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Get(Guid shopId, Guid productId, CancellationToken cancellationToken) =>
        InventoryEndpoint.GetAsync(this, () => queries.GetAsync(AccessTo(shopId), productId, cancellationToken));

    /// <summary>
    /// The ledger, newest first. <c>actorName</c> is always null here. Units reserved for orders and released again are left out unless
    /// <c>includeReservations=true</c>; dispatches are always there.
    /// </summary>
    [HttpGet("movements")]
    [ProducesResponseType(typeof(PagedResult<InventoryMovementHistoryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Movements(
        Guid shopId,
        Guid productId,
        [FromQuery] string[]? type,
        [FromQuery] string? from,
        [FromQuery] string? to,
        [FromQuery] bool includeReservations = false,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default) =>
        InventoryEndpoint.ListAsync(this, () => queries.ListMovementsAsync(AccessTo(shopId), productId,
            InventoryMovementQuery.Create(page, pageSize, type, from, to, includeReservations), cancellationToken));

    [HttpPost("opening-stock")]
    [ProducesResponseType(typeof(OpeningStockDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> OpeningStock(Guid shopId, Guid productId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] OpeningStockRequest? request,
        [FromHeader(Name = InventoryEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        InventoryEndpoint.ChangeAsync(this, () => inventory.OpenStockAsync(AccessTo(shopId), productId,
            (request ?? new OpeningStockRequest(null, null, null, null)).ToInput(), idempotencyKey, cancellationToken), result => result.Version);

    [HttpPost("receipts")]
    [ProducesResponseType(typeof(StockChangeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Receipt(Guid shopId, Guid productId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReceiptRequest? request,
        [FromHeader(Name = InventoryEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        InventoryEndpoint.ChangeAsync(this, () => inventory.ReceiveStockAsync(AccessTo(shopId), productId,
            (request ?? new ReceiptRequest(null, null, null)).ToInput(), idempotencyKey, cancellationToken), result => result.Version);

    [HttpPost("adjustments")]
    [ProducesResponseType(typeof(StockChangeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Adjustment(Guid shopId, Guid productId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] AdjustmentRequest? request,
        [FromHeader(Name = InventoryEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        InventoryEndpoint.ChangeAsync(this, () => inventory.AdjustStockAsync(AccessTo(shopId), productId,
            (request ?? new AdjustmentRequest(null, null, null)).ToInput(), idempotencyKey, cancellationToken), result => result.Version);

    [HttpPost("write-offs")]
    [ProducesResponseType(typeof(StockChangeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> WriteOff(Guid shopId, Guid productId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] WriteOffRequest? request,
        [FromHeader(Name = InventoryEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        InventoryEndpoint.ChangeAsync(this, () => inventory.WriteOffStockAsync(AccessTo(shopId), productId,
            (request ?? new WriteOffRequest(null, null, null, null)).ToInput(), idempotencyKey, cancellationToken), result => result.Version);

    [HttpPost("stock-count")]
    [ProducesResponseType(typeof(StockCountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> StockCount(Guid shopId, Guid productId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] StockCountRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, [FromHeader(Name = InventoryEndpoint.IdempotencyKeyHeader)] string? idempotencyKey, CancellationToken cancellationToken) =>
        InventoryEndpoint.ChangeAsync(this, () => inventory.CountStockAsync(AccessTo(shopId), productId,
            (request ?? new StockCountRequest(null, null)).ToInput(), ifMatch, idempotencyKey, cancellationToken), result => result.Version);
}
