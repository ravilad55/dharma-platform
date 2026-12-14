using Dharma.Api.Hosting;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Admin.Api.Controllers;

/// <summary>Maps catalog administration outcomes to HTTP: ProblemDetails with <c>code</c>, <c>traceId</c> and field <c>errors</c>, and ETags.</summary>
internal static class CatalogProblems
{
    public static ObjectResult CatalogProblem(this ControllerBase controller, CatalogAdminException exception)
    {
        var result = controller.Problem(exception.Code, exception.Status, "Catalog request could not be completed", exception.Message);
        if (exception.Errors is { Count: > 0 } errors && result.Value is ProblemDetails problem)
            problem.Extensions["errors"] = errors;
        return result;
    }

    /// <summary>200 with the item and its version as a strong ETag.</summary>
    public static OkObjectResult OkWithVersion(this ControllerBase controller, object value, string version)
    {
        controller.Response.Headers.ETag = $"\"{version}\"";
        return controller.Ok(value);
    }

    public static AuditActor Actor(this ControllerBase controller) => controller.GetAuditActor();
}
