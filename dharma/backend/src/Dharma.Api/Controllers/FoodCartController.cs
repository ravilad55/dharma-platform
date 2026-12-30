using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Dharma.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.Restaurant.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Api.Controllers;

/// <summary>
/// The food cart of the signed-in customer (doc 32). It is not the cart of Pooja Samagri and takes no orders. The customer comes from the token only; there is
/// no way to name another one. Prices, names and totals are always those of the server.
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.CustomerOnly)]
[Route("api/v1/food/cart")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType(typeof(FoodCartView), StatusCodes.Status200OK)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public sealed class FoodCartController(IFoodCartService carts) : ControllerBase
{
    /// <summary>Checked against the menu at this moment. An empty cart is an answer, not an error.</summary>
    [HttpGet]
    public Task<IActionResult> Get(CancellationToken cancellationToken) => AnswerAsync(() => carts.GetAsync(CustomerId(), cancellationToken));

    /// <summary>
    /// Adds a dish. With dishes of another outlet in the cart, or if the cart has expired, the answer is 409 with <c>cart</c>: what would be lost, and the version
    /// to send as <c>replaceVersion</c> once the customer has agreed.
    /// </summary>
    [HttpPost("items")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public Task<IActionResult> Add(AddFoodCartItem request, CancellationToken cancellationToken) => AnswerAsync(() => carts.AddAsync(CustomerId(), request, cancellationToken));

    /// <summary>Sets the number of units of one line.</summary>
    [HttpPut("items/{lineId:guid}")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public Task<IActionResult> SetQuantity(Guid lineId, FoodCartQuantityRequest request, CancellationToken cancellationToken) =>
        AnswerAsync(() => carts.SetQuantityAsync(CustomerId(), lineId, request.Quantity, cancellationToken));

    [HttpDelete("items/{lineId:guid}")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> Remove(Guid lineId, CancellationToken cancellationToken) => AnswerAsync(() => carts.RemoveAsync(CustomerId(), lineId, cancellationToken));

    /// <summary>Empties the cart, also an expired one.</summary>
    [HttpDelete]
    public Task<IActionResult> Clear(CancellationToken cancellationToken) => AnswerAsync(() => carts.ClearAsync(CustomerId(), cancellationToken));

    private async Task<IActionResult> AnswerAsync(Func<Task<FoodCartView>> operation)
    {
        try { return Ok(await operation()); }
        catch (FoodCartException refusal)
        {
            var answer = this.Problem(refusal.Code, refusal.Status, "Food cart request could not be completed", refusal.Message);
            if (refusal.Conflict is { } conflict) ((ProblemDetails)answer.Value!).Extensions["cart"] = conflict;
            return answer;
        }
    }

    private Guid CustomerId() => Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
        ? userId
        : throw new UnauthorizedAccessException("Authentication is required.");
}

public sealed record FoodCartQuantityRequest(int Quantity);
