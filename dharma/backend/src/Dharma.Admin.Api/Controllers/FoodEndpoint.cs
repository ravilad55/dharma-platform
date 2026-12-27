using Dharma.Api.Hosting;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// HTTP of the food endpoints: ProblemDetails with <c>code</c>, <c>traceId</c> and field <c>errors</c>, and the version as <c>ETag</c>. The controllers
/// only translate; every rule, also who reaches what, is decided and audited in the services.
/// </summary>
internal static class FoodEndpoint
{
    private static readonly Action<ILogger, string, Exception?> LogImageUnavailable =
        LoggerMessage.Define<string>(LogLevel.Error, new EventId(3102, "FoodImageUnavailable"), "The picture of a dish cannot be shown: {Reason}");

    public const string ProblemTitle = "Food request could not be completed";

    public static ObjectResult FoodProblem(this ControllerBase controller, FoodException exception, DateTimeOffset now)
    {
        var result = controller.Problem(exception.Code, exception.Status, ProblemTitle, exception.Message);
        if (result.Value is ProblemDetails problem)
        {
            if (exception.Field is { } field) problem.Extensions["errors"] = new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [exception.Message] };
            // After an outdated pause or resume: what is stored now, so that the caller can decide again without another request.
            if (exception.CurrentPause is { } pause) problem.Extensions["currentPause"] = FoodPauseDto.Of(pause, now);
        }
        return result;
    }

    /// <summary>200 with the answer, or with <paramref name="location"/> 201. No browser or proxy keeps a copy: most answers hold contact data.</summary>
    public static async Task<IActionResult> RunAsync<T>(this ControllerBase controller, TimeProvider clock, Func<Task<T>> action, Func<T, string>? version = null, Func<T, string>? location = null)
        where T : notnull
    {
        controller.Response.Headers.CacheControl = "no-store";
        try
        {
            var answer = await action();
            if (version is not null) controller.Response.Headers.ETag = $"\"{version(answer)}\"";
            return location is null ? controller.Ok(answer) : controller.Created(location(answer), answer);
        }
        catch (FoodException refusal) { return controller.FoodProblem(refusal, clock.GetUtcNow()); }
        catch (FoodRuleException refusal) { return controller.FoodProblem(FoodException.From(refusal), clock.GetUtcNow()); }
    }

    /// <summary>The large picture, or 404 <c>image_not_found</c>, also if it cannot be shown.</summary>
    public static async Task<IActionResult> FoodImageAsync(this ControllerBase controller, TimeProvider clock, Func<Task<byte[]?>> read)
    {
        try
        {
            byte[]? image;
            try { image = await read(); }
            catch (FoodImageUnavailableException broken)
            {
                LogImageUnavailable(controller.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(FoodEndpoint)), broken.Message, broken);
                image = null;
            }
            return image is not null
                ? controller.ImageFile(new MemoryStream(image), FoodImageKeys.ContentType, "private, max-age=300")
                : throw new FoodException("image_not_found", StatusCodes.Status404NotFound, "The dish has no picture.", audited: false);
        }
        catch (FoodException refusal) { return controller.FoodProblem(refusal, clock.GetUtcNow()); }
    }

    public static FoodException BusinessNotFound() => new("business_not_found", StatusCodes.Status404NotFound, "The business was not found.", audited: false);
    public static FoodException OutletNotFound() => new("outlet_not_found", StatusCodes.Status404NotFound, "The outlet was not found.", audited: false);
}

/// <summary>A request that cannot be read answers 400 <c>food_request_invalid</c> with the fields, instead of ASP.NET's general 400 without a code.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class FoodBindingErrorsAttribute : Attribute, IActionFilter, IOrderedFilter
{
    private static readonly string[] WrongFormat = ["This value has the wrong format."];

    /// <summary>Before the framework's own check, which has the order -2000.</summary>
    public int Order => -3000;

    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (context.ModelState.IsValid || context.Controller is not ControllerBase controller) return;
        var result = controller.Problem("food_request_invalid", StatusCodes.Status400BadRequest, FoodEndpoint.ProblemTitle, "Some fields are invalid.");
        ((ProblemDetails)result.Value!).Extensions["errors"] = context.ModelState.Where(entry => entry.Value?.Errors.Count > 0)
            .ToDictionary(entry => string.IsNullOrEmpty(entry.Key) ? "body" : entry.Key, _ => WrongFormat, StringComparer.Ordinal);
        context.Result = result;
    }

    public void OnActionExecuted(ActionExecutedContext context)
    {
    }
}
