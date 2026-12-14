using Dharma.Admin.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.PoojaSamagri.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// A shop owner's own shops. The list is filtered by the signed-in owner; a shop id in the route is
/// checked against the signed-in owner.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.PoojaShopOnly)]
[Route("api/v1/partner/shops")]
public sealed class PartnerShopsController(IShopAccessService shopAccessService) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<OwnedShopDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetMyShops(CancellationToken cancellationToken) =>
        Ok(await shopAccessService.ListOwnedShopsAsync(User.GetUserId(), cancellationToken));

    [HttpGet("{shopId:guid}")]
    [ProducesResponseType(typeof(OwnedShopDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetShop(Guid shopId, CancellationToken cancellationToken)
    {
        var shop = await shopAccessService.GetOwnedShopAsync(User.GetUserId(), shopId, cancellationToken);
        return shop is null ? NotFound() : Ok(shop);
    }
}
