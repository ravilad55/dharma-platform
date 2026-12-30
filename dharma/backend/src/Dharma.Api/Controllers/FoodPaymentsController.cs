using System.Buffers;
using Dharma.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.Restaurant.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Api.Controllers;

/// <summary>Online payments of food orders (doc 35). Nothing that a client sends here can make an order paid.</summary>
[ApiController]
[Route("api/v1/food")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
public sealed class FoodPaymentsController(IFoodPaymentService payments, IFoodOrderService orders) : ControllerBase
{
    private const int LargestNotification = 64 * 1024;

    /// <summary>Starts to pay an online order, or gives the open payment again: sending it twice never makes two payments. There is no amount to send.</summary>
    [HttpPost("orders/{orderId:guid}/payment")]
    [Authorize(Policy = AuthorizationPolicies.CustomerOnly)]
    [ProducesResponseType(typeof(FoodPaymentStart), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> Start(Guid orderId, CancellationToken cancellationToken) => AnswerAsync(async () =>
    {
        var actor = this.GetAuditActor();
        return await payments.StartAsync(actor.UserId, orderId, actor.CorrelationId, cancellationToken) is { } start ? Ok(start) : NoSuchOrder();
    });

    /// <summary>After the customer comes back from the provider's checkout: the server asks the provider, and the answer is the order as it is then.</summary>
    [HttpPost("orders/{orderId:guid}/payment/check")]
    [Authorize(Policy = AuthorizationPolicies.CustomerOnly)]
    [ProducesResponseType(typeof(FoodOrderView), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public Task<IActionResult> Check(Guid orderId, CancellationToken cancellationToken) => AnswerAsync(async () =>
    {
        var actor = this.GetAuditActor();
        if (!await payments.CheckAsync(actor.UserId, orderId, actor.CorrelationId, cancellationToken)) return NoSuchOrder();
        return await orders.FindAsync(actor.UserId, orderId, cancellationToken) is { } order ? Ok(order) : NoSuchOrder();
    });

    /// <summary>For the payment provider only, which signs what it sends. The answer 204 means that the notification is saved.</summary>
    [HttpPost("payments/webhooks/{provider}")]
    [AllowAnonymous]
    [RequestSizeLimit(LargestNotification)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status413PayloadTooLarge)]
    public Task<IActionResult> Notify(string provider, CancellationToken cancellationToken) => AnswerAsync(async () =>
    {
        // Exactly the bytes that were signed.
        if (await ReadBodyAsync(cancellationToken) is not { } body) return this.Problem("webhook_too_large", StatusCodes.Status413PayloadTooLarge, "Notification is too large");
        await payments.NotifyAsync(provider, body, name => Request.Headers.TryGetValue(name, out var values) ? values.ToString() : null, HttpContext.TraceIdentifier, cancellationToken);
        return NoContent();
    });

    private async Task<ReadOnlyMemory<byte>?> ReadBodyAsync(CancellationToken cancellationToken)
    {
        // Counted here as well, because the length may be unknown and not every server applies the limit.
        while (true)
        {
            var read = await Request.BodyReader.ReadAsync(cancellationToken);
            if (read.Buffer.Length > LargestNotification) return null;
            if (read.IsCompleted) return read.Buffer.ToArray();
            Request.BodyReader.AdvanceTo(read.Buffer.Start, read.Buffer.End);
        }
    }

    private ObjectResult NoSuchOrder() => this.Problem("food_order_not_found", StatusCodes.Status404NotFound, "Food order was not found");

    private async Task<IActionResult> AnswerAsync(Func<Task<IActionResult>> operation)
    {
        try { return await operation(); }
        catch (FoodCartException refusal) { return this.Problem(refusal.Code, refusal.Status, "Payment request could not be completed", refusal.Message); }
    }
}
