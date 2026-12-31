using Dharma.Api.Hosting;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// HTTP of the Pandit endpoints: ProblemDetails with <c>code</c>, <c>traceId</c> and field <c>errors</c>, and the version as <c>ETag</c>. The controllers
/// only translate; every rule is decided and audited in the services.
/// </summary>
internal static class PanditEndpoint
{
    public const string ProblemTitle = "Pandit request could not be completed";
    public const string PoojaTitle = "Pooja request could not be completed";

    /// <summary>200 with the answer, or with <paramref name="location"/> 201. No browser or proxy keeps a copy.</summary>
    public static async Task<IActionResult> RunPanditAsync<T>(this ControllerBase controller, Func<Task<T>> action, Func<T, string>? version = null, Func<T, string>? location = null,
        string title = ProblemTitle)
        where T : notnull
    {
        controller.Response.Headers.CacheControl = "no-store";
        try
        {
            var answer = await action();
            if (version is not null) controller.Response.Headers.ETag = $"\"{version(answer)}\"";
            return location is null ? controller.Ok(answer) : controller.Created(location(answer), answer);
        }
        catch (PanditException refusal)
        {
            var result = controller.Problem(refusal.Code, refusal.Status, title, refusal.Message);
            if (refusal.Field is { } field && result.Value is ProblemDetails problem)
                problem.Extensions["errors"] = new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [refusal.Message] };
            return result;
        }
    }

    public static T Require<T>(string? code, Func<T, string> codeOf, string field) where T : struct, Enum => PanditCodes.Find(code, codeOf) ?? throw PanditException.InvalidField(field);
}

/// <summary>A request that cannot be read answers 400 <c>pandit_request_invalid</c>, or the given code, with the fields, instead of ASP.NET's general 400 without a code.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class PanditBindingErrorsAttribute(string code = "pandit_request_invalid", string title = PanditEndpoint.ProblemTitle) : Attribute, IActionFilter, IOrderedFilter
{
    private static readonly string[] WrongFormat = ["This value has the wrong format."];

    /// <summary>Before the framework's own check, which has the order -2000.</summary>
    public int Order => -3000;

    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (context.ModelState.IsValid || context.Controller is not ControllerBase controller) return;
        var result = controller.Problem(code, StatusCodes.Status400BadRequest, title, "Some fields are invalid.");
        ((ProblemDetails)result.Value!).Extensions["errors"] = context.ModelState.Where(entry => entry.Value?.Errors.Count > 0)
            .ToDictionary(entry => string.IsNullOrEmpty(entry.Key) ? "body" : entry.Key, _ => WrongFormat, StringComparer.Ordinal);
        context.Result = result;
    }

    public void OnActionExecuted(ActionExecutedContext context)
    {
    }
}
