using Dharma.Admin.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.PoojaSamagri.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Admin.Api.Controllers;

/// <summary>Central administration of pooja shops. Read-only in this phase.</summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1/admin/shops")]
public sealed class AdminShopsController(IShopAccessService shopAccessService) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<AdminShopDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetShops([FromQuery] int page = 1, [FromQuery] int pageSize = ShopListQuery.DefaultPageSize, CancellationToken cancellationToken = default)
    {
        try
        {
            return Ok(await shopAccessService.ListShopsAsync(ShopListQuery.Create(page, pageSize), cancellationToken));
        }
        catch (ShopQueryException exception) { return this.Problem(exception.Code, exception.Status, "Shop request is invalid", exception.Message); }
    }
}
