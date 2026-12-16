using Dharma.Admin.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.PoojaSamagri.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Central administration of pooja shops, ADMIN only (the AdminOnly policy re-reads the caller's
/// account, session and roles on every request). Shop owners use the <c>api/v1/partner/shops</c>
/// routes instead.
/// <list type="bullet">
/// <item>Reads: list and detail, shops in every state. The detail's version is also its ETag.</item>
/// <item>Writes: create (201, starts inactive), profile update, activate, deactivate and ownership
/// change. Every write except create needs <c>If-Match</c> with the current version: missing → 428
/// <c>precondition_required</c>, stale → 412 <c>version_mismatch</c>. Each answers with the shop
/// (<see cref="AdminShopDetailDto"/>) and its new ETag, and is audited in the same transaction.</item>
/// <item>Errors are ProblemDetails with <c>code</c> and <c>traceId</c>; invalid fields add
/// <c>errors</c> (<c>{ field: [message] }</c>). Checks run in this order: If-Match present (428),
/// request fields (400), shop exists (404), version current (412), owner eligible (409).</item>
/// <item>A write body may be left empty; it is then reported field by field like an empty object.</item>
/// </list>
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1/admin/shops")]
public sealed class AdminShopsController(IShopAccessService shopAccessService, IShopAdministrationService shopAdministration) : ControllerBase
{
    /// <summary>
    /// Shops in every state. Filters: <c>search</c> (part of the name), <c>operatedBy</c>
    /// (dharma|partner), <c>status</c> (all|active|inactive), <c>ownerUserId</c>. Sort: <c>sortBy</c>
    /// (name|createdAt|updatedAt) and <c>sortDirection</c> (asc|desc), then by id. Invalid values → 400
    /// <c>shops_query_invalid</c>.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<AdminShopDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetShops(
        [FromQuery] string? search,
        [FromQuery] string? operatedBy,
        [FromQuery] string? status,
        [FromQuery] string? ownerUserId,
        [FromQuery] string? sortBy,
        [FromQuery] string? sortDirection,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = ShopListQuery.DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var query = ShopListQuery.Create(page, pageSize, search, operatedBy, status, ownerUserId, sortBy, sortDirection);
            return Ok(await shopAccessService.ListShopsAsync(query, cancellationToken));
        }
        catch (ShopQueryException exception) { return this.Problem(exception.Code, exception.Status, "Shop request is invalid", exception.Message); }
    }

    /// <summary>One shop in any state, with its owner summary and product count; its version is also the ETag.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(AdminShopViewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetShop(Guid id, CancellationToken cancellationToken)
    {
        var shop = await shopAccessService.GetShopAsync(id, cancellationToken);
        return shop is null
            ? this.CatalogProblem(new CatalogAdminException("shop_not_found", StatusCodes.Status404NotFound, "The shop was not found."))
            : this.OkWithVersion(shop, shop.Version);
    }

    /// <summary>
    /// Creates a Dharma-operated shop (no owner) or a partner shop (an owner who exists, is active and
    /// holds POOJA_SHOP). Every new shop starts inactive. 201 with <c>Location</c> and <c>ETag</c>;
    /// 400 <c>shop_invalid</c>; 409 <c>owner_not_eligible</c>.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(AdminShopDetailDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> CreateShop(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CreateShopInput? input,
        CancellationToken cancellationToken)
    {
        try
        {
            var created = await shopAdministration.CreateAsync(this.Actor(), input ?? new CreateShopInput(null, null), cancellationToken);
            Response.Headers.ETag = $"\"{created.Version}\"";
            return CreatedAtAction(nameof(GetShop), new { id = created.Id }, created);
        }
        catch (CatalogAdminException exception) { return this.CatalogProblem(exception); }
    }

    /// <summary>
    /// Replaces the shop's profile: name (required), description, contact phone, contact email and city.
    /// An optional field that is omitted, null or blank is cleared. The operating model, owner and status
    /// are changed by their own endpoints. A request that changes nothing returns the shop unchanged.
    /// 400 <c>shop_invalid</c>; 404 <c>shop_not_found</c>; 412; 428.
    /// </summary>
    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(AdminShopDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public Task<IActionResult> UpdateShop(
        Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ShopProfileInput? input,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        CancellationToken cancellationToken) =>
        RunAsync(() => shopAdministration.UpdateAsync(this.Actor(), id, input ?? new ShopProfileInput(null), ifMatch, cancellationToken));

    /// <summary>
    /// Activates the shop; no body. Recorded with the reason <c>admin_activated</c>. A partner shop is
    /// activated only while its owner exists, is active and holds POOJA_SHOP, checked under the role
    /// lock in the same transaction; otherwise 409 <c>owner_not_eligible</c>. An active shop is
    /// returned unchanged. 404; 412; 428.
    /// </summary>
    [HttpPost("{id:guid}/activate")]
    [ProducesResponseType(typeof(AdminShopDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public Task<IActionResult> ActivateShop(Guid id, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        RunAsync(() => shopAdministration.ActivateAsync(this.Actor(), id, ifMatch, cancellationToken));

    /// <summary>
    /// Deactivates (suspends) the shop. Body: <c>reason</c> (required: verification_pending,
    /// policy_violation, quality_issue, owner_request, temporarily_closed or other; case-insensitive)
    /// and an optional <c>explanation</c> (at most 500 characters; no phone numbers, email addresses or
    /// credential-like text), both kept in the audit record. Never depends on the owner. An inactive shop
    /// is returned unchanged.
    /// 400 <c>shop_invalid</c>; 404; 412; 428.
    /// </summary>
    [HttpPost("{id:guid}/deactivate")]
    [ProducesResponseType(typeof(AdminShopDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public Task<IActionResult> DeactivateShop(
        Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ShopDeactivationInput? input,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        CancellationToken cancellationToken) =>
        RunAsync(() => shopAdministration.DeactivateAsync(this.Actor(), id, input ?? new ShopDeactivationInput(null), ifMatch, cancellationToken));

    /// <summary>
    /// Sets who runs the shop: <c>{ "operatedBy": "dharma" }</c> (no owner) or
    /// <c>{ "operatedBy": "partner", "ownerUserId": "…" }</c> (an owner who exists, is active and holds
    /// POOJA_SHOP, checked under the role lock). Covers partner-to-partner transfers and conversions both
    /// ways; products, carts and orders stay with the shop. The same model and owner again changes
    /// nothing. 400 <c>shop_invalid</c>; 404; 409 <c>owner_not_eligible</c>; 412; 428.
    /// </summary>
    [HttpPut("{id:guid}/ownership")]
    [ProducesResponseType(typeof(AdminShopDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public Task<IActionResult> ChangeShopOwnership(
        Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ShopOwnershipInput? input,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        CancellationToken cancellationToken) =>
        RunAsync(() => shopAdministration.ChangeOwnershipAsync(this.Actor(), id, input ?? new ShopOwnershipInput(null), ifMatch, cancellationToken));

    /// <summary>200 with the shop and its new version as the ETag, or the command's ProblemDetails.</summary>
    private async Task<IActionResult> RunAsync(Func<Task<AdminShopDetailDto>> command)
    {
        try
        {
            var shop = await command();
            return this.OkWithVersion(shop, shop.Version);
        }
        catch (CatalogAdminException exception) { return this.CatalogProblem(exception); }
    }
}
