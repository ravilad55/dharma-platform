using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Dharma.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.Restaurant.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Api.Controllers;

/// <summary>
/// The quote for the food cart of the signed-in customer (doc 33). It is not the checkout of Pooja Samagri and creates no order. Customers send no amounts:
/// the server checks and prices everything at the moment of the request.
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.CustomerOnly)]
[Route("api/v1/food/checkout")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType(typeof(FoodQuoteView), StatusCodes.Status200OK)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
public sealed class FoodCheckoutController(IFoodCheckoutService checkout) : ControllerBase
{
    /// <summary>
    /// A new quote in place of the last one. If no order is possible now, the answer is still 200, with the status <c>blocked</c>, every reason in
    /// <c>blockers</c>, and no quote id.
    /// </summary>
    [HttpPost("quote")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public Task<IActionResult> Quote(FoodQuoteRequest request, CancellationToken cancellationToken) => AnswerAsync(() => checkout.QuoteAsync(CustomerId(), request, cancellationToken));

    /// <summary>The customer agrees to the changed prices of this quote. Repeating it changes nothing.</summary>
    [HttpPost("quotes/{quoteId:guid}/confirm")]
    public Task<IActionResult> Confirm(Guid quoteId, CancellationToken cancellationToken) => AnswerAsync(() => checkout.ConfirmAsync(CustomerId(), quoteId, cancellationToken));

    private async Task<IActionResult> AnswerAsync(Func<Task<FoodQuoteView>> operation)
    {
        try { return Ok(await operation()); }
        catch (FoodCartException refusal)
        {
            var answer = this.Problem(refusal.Code, refusal.Status, "Food checkout request could not be completed", refusal.Message);
            // As the cart answers: an expired cart can be emptied or replaced.
            if (refusal.Conflict is { } conflict) ((ProblemDetails)answer.Value!).Extensions["cart"] = conflict;
            return answer;
        }
    }

    private Guid CustomerId() => Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
        ? userId
        : throw new UnauthorizedAccessException("Authentication is required.");
}
