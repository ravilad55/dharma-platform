using Dharma.Admin.Api.Authorization;
using Dharma.Restaurant.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Admin.Api.Controllers;

/// <summary>The menu of any outlet, ADMIN only and only to look at (doc 30). Menus belong to the partners.</summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1/admin/food/outlets/{outletId:guid}/menu")]
[FoodBindingErrors]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
public sealed class AdminFoodMenuController(IFoodMenuService menus, TimeProvider clock) : ControllerBase
{
    private FoodCaller Caller => new(this.Actor(), IsAdministrator: true);

    /// <summary>404 <c>menu_not_found</c> if the outlet has none.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(FoodMenuDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Get(Guid outletId, CancellationToken cancellationToken) =>
        this.RunAsync(clock, async () => FoodMenuDto.Of(await menus.GetAsync(Caller, outletId, cancellationToken), $"/api/v1/admin/food/outlets/{outletId:D}/menu"), menu => menu.Version);

    [HttpGet("items/{itemId:guid}/image")]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK, FoodImageKeys.ContentType)]
    public Task<IActionResult> GetImage(Guid outletId, Guid itemId, CancellationToken cancellationToken) =>
        this.FoodImageAsync(clock, () => menus.ReadImageAsync(Caller, outletId, itemId, FoodImageSize.Large, cancellationToken));
}
