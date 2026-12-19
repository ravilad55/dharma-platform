using Dharma.Api.Hosting;
using Dharma.Order.Application;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Dharma.Admin.Api.Controllers;

/// <summary>Body of a staff cancellation (doc 28 §20.5).</summary>
public sealed record OrderCancellationRequest(string? Reason, string? Note)
{
    internal OrderCancellationInput ToInput() => new(Reason, Note);
}

/// <summary>HTTP of the order actions: ProblemDetails with <c>code</c>, <c>traceId</c> and field <c>errors</c>, and the order version as <c>ETag</c>.</summary>
internal static class OrderEndpoint
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const string ProblemTitle = "Order request could not be completed";

    public static ObjectResult OrderProblem(this ControllerBase controller, OrderActionException exception)
    {
        var result = controller.Problem(exception.Code, exception.Status, ProblemTitle, exception.Message);
        if (exception.Errors is { Count: > 0 } errors && result.Value is ProblemDetails problem)
            problem.Extensions["errors"] = errors;
        return result;
    }

    public static async Task<IActionResult> ActAsync(ControllerBase controller, Func<Task<OrderActionDto>> action)
    {
        try
        {
            var result = await action();
            return controller.OkWithVersion(result, result.Version);
        }
        catch (OrderActionException exception) { return controller.OrderProblem(exception); }
    }

    public static async Task<IActionResult> GetAsync(ControllerBase controller, Func<Task<StaffOrderDto>> query)
    {
        try
        {
            var order = await query();
            return controller.OkWithVersion(order, order.Version);
        }
        catch (OrderActionException exception) { return controller.OrderProblem(exception); }
    }
}

/// <summary>A body that cannot be read answers <c>400 order_invalid</c> with the API's own messages, instead of ASP.NET's general 400 without a code.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class OrderBindingErrorsAttribute : Attribute, IActionFilter, IOrderedFilter
{
    private static readonly string[] WrongFormat = ["This value has the wrong format."];

    public int Order => -3000;

    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (context.ModelState.IsValid || context.Controller is not ControllerBase controller) return;
        var errors = context.ModelState
            .Where(entry => entry.Value?.Errors.Count > 0)
            .ToDictionary(entry => string.IsNullOrEmpty(entry.Key) ? "body" : entry.Key, _ => WrongFormat, StringComparer.Ordinal);
        context.Result = controller.OrderProblem(new OrderActionException("order_invalid", 400, "Some fields are invalid.", errors: errors));
    }

    public void OnActionExecuted(ActionExecutedContext context)
    {
    }
}
