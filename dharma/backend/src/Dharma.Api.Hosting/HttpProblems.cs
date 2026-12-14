using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Dharma.Identity.Application;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Api.Hosting;

public static class HttpProblems
{
    /// <summary>A ProblemDetails result with the API's <c>code</c> and <c>traceId</c> extensions.</summary>
    public static ObjectResult Problem(this ControllerBase controller, string code, int status, string title, string? detail = null)
    {
        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = detail,
            Type = $"https://api.dharma.local/problems/{code}",
            Instance = controller.HttpContext.Request.Path
        };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = controller.HttpContext.TraceIdentifier;
        return new ObjectResult(problem) { StatusCode = status, ContentTypes = ["application/problem+json"] };
    }

    /// <summary>The ProblemDetails shape the auth endpoints have always returned, with Retry-After when set.</summary>
    public static ObjectResult AuthProblem(this ControllerBase controller, AuthException exception)
    {
        if (exception.RetryAfter.HasValue)
            controller.Response.Headers.RetryAfter = ((int)Math.Ceiling(exception.RetryAfter.Value.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        return controller.Problem(exception.Code, exception.StatusCode, exception.Message);
    }
}

public static class ClaimsPrincipalExtensions
{
    /// <summary>The authenticated user's id from the token subject, or <see cref="Guid.Empty"/>.</summary>
    public static Guid GetUserId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    /// <summary>The session id from the token's <c>sid</c> claim, or <see cref="Guid.Empty"/>.</summary>
    public static Guid GetSessionId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue("sid"), out var id) ? id : Guid.Empty;
}

public static class AuditActorExtensions
{
    /// <summary>The authenticated caller and this request's correlation id, for audit records.</summary>
    public static Dharma.SharedKernel.Abstractions.AuditActor GetAuditActor(this ControllerBase controller) =>
        new(controller.User.GetUserId(), controller.User.GetSessionId(), controller.HttpContext.TraceIdentifier);
}
